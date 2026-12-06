using System.Net;
using System.Security.Cryptography;
using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class PplWorkoutReminderTests
{
    [Fact]
    public async Task ScheduledPushUsesLocalTimeAndEnforcesDefaultCapKeepAndDismiss()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning)).Options;
        var factory = new TestDbFactory(options);
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        var owner = new TestUser("owner");
        db.Users.Add(new ApplicationUser { Id = "owner" });
        var pushDay = new PplDayTemplate { DayType = PplDayType.Push, Name = "Push", OrderInWeek = 1 };
        var pullDay = new PplDayTemplate { DayType = PplDayType.Pull, Name = "Pull", OrderInWeek = 2 };
        var program = new PplProgram { UserId = "owner", Name = "PPL UL", IsActive = true, DayTemplates = [pushDay, pullDay] };
        db.PplPrograms.Add(program);
        await db.SaveChangesAsync();

        var clock = new TestClock(new DateTimeOffset(2026, 7, 6, 11, 59, 0, TimeSpan.Zero));
        var schedule = new PplReminderService(factory, owner, clock);
        var protection = new EphemeralDataProtectionProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Seo:BaseUrl"] = "https://app.example" }).Build();
        var push = new WorkoutPushService(factory, owner, protection, config);
        using var transport = new TestPushTransport();
        var dispatcher = new PplReminderDispatcher(factory, push, transport, clock, NullLogger<PplReminderDispatcher>.Instance);

        PplReminderEdit[] edits =
        [
            new(pushDay.Id, DayOfWeek.Monday, new TimeOnly(8, 0)),
            new(pullDay.Id, null, new TimeOnly(8, 0))
        ];
        var outsider = new PplReminderService(factory, new TestUser("outsider"), clock);
        Assert.Null(await outsider.GetAsync(program.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => outsider.SaveAsync(program.Id, "America/New_York", edits));
        await schedule.SaveAsync(program.Id, "America/New_York", edits);
        Assert.False(await outsider.ChangeTodayAsync(pushDay.Id, keepReminding: false));
        Assert.Null((await schedule.GetAsync(program.Id))!.Days[1].Day);
        Assert.Equal(await push.GetPublicKeyAsync(), await push.GetPublicKeyAsync());

        using var recipientKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var recipientPoint = recipientKey.ExportParameters(false).Q;
        var registration = new WorkoutPushRegistration("https://fcm.googleapis.com/fcm/send/test",
            WebEncoders.Base64UrlEncode([0x04, ..recipientPoint.X!, ..recipientPoint.Y!]),
            WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => push.EnableAsync(registration with
            { Endpoint = "https://fcm.googleapis.com.example/fcm/send/test" }));
        await push.EnableAsync(registration);
        await push.EnableAsync(registration);
        Assert.True(await push.IsEnabledAsync(registration.Endpoint));

        Task SendAsync() => dispatcher.SendDueAsync(CancellationToken.None);
        await SendAsync();
        Assert.Empty(transport.Headers);
        clock.Now = clock.Now.AddMinutes(1);
        await SendAsync();
        await SendAsync();
        Assert.Single(transport.Headers);
        var occurrence = (await db.PplWorkoutReminders.AsNoTracking().SingleAsync(row => row.DayTemplateId == pushDay.Id)).OccurrenceId!.Value;

        for (var hour = 0; hour < 3; hour++)
        {
            clock.Now = clock.Now.AddHours(1);
            await SendAsync();
        }
        Assert.Equal(3, transport.Headers.Count);
        Assert.True(await schedule.ChangeFromPushAsync(occurrence, keepReminding: true, CancellationToken.None));
        await SendAsync();
        clock.Now = clock.Now.AddHours(1);
        await SendAsync();
        clock.Now = clock.Now.AddHours(1);
        await SendAsync();
        Assert.Equal(5, transport.Headers.Count);
        Assert.All(transport.Headers, headers => Assert.Equal(("aes128gcm", "vapid", "900"), headers));

        clock.Now = clock.Now.AddDays(7).AddHours(-5);
        Assert.False(await schedule.ChangeFromPushAsync(occurrence, keepReminding: false, CancellationToken.None));
        await SendAsync();
        Assert.Equal(6, transport.Headers.Count);
        var today = (await schedule.GetAsync(program.Id))!.Days[0];
        Assert.Equal(1, today.SentCount);
        Assert.False(today.KeepReminding);
        Assert.True(await schedule.ChangeTodayAsync(pushDay.Id, keepReminding: false));
        await schedule.SaveAsync(program.Id, "America/New_York", edits);
        clock.Now = clock.Now.AddHours(1);
        await SendAsync();
        Assert.Equal(6, transport.Headers.Count);

        clock.Now = clock.Now.AddDays(7).AddHours(-1);
        await db.PplPrograms.Where(row => row.Id == program.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsActive, false));
        await SendAsync();
        Assert.Equal(6, transport.Headers.Count);
        await db.PplPrograms.Where(row => row.Id == program.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsActive, true));
        transport.ResponseStatus = HttpStatusCode.Gone;
        await SendAsync();
        Assert.Equal(7, transport.Headers.Count);
        Assert.False(await push.IsEnabledAsync(registration.Endpoint));
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class TestUser(string id) : ICurrentUserService
    {
        public Task<string> GetUserIdAsync() => Task.FromResult(id);
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>(id);
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestPushTransport : HttpMessageHandler, IHttpClientFactory
    {
        public List<(string Encoding, string? Scheme, string Ttl)> Headers { get; } = [];
        public HttpStatusCode ResponseStatus { get; set; } = HttpStatusCode.Created;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Headers.Add((request.Content!.Headers.ContentEncoding.Single(), request.Headers.Authorization?.Scheme,
                request.Headers.GetValues("TTL").Single()));
            return Task.FromResult(new HttpResponseMessage(ResponseStatus));
        }
    }
}
