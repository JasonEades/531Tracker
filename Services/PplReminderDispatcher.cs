using System.Net;
using System.Text.Json;
using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Lib.Net.Http.WebPush;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed class PplReminderDispatcher(IDbContextFactory<AppDbContext> dbFactory,
    WorkoutPushService push, IHttpClientFactory httpClientFactory, TimeProvider clock, ILogger<PplReminderDispatcher> logger)
{
    public const string PushClientName = "WorkoutPush";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task SendDueAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var activeReminders = db.PplWorkoutReminders.Where(reminder => reminder.Day != null
            && reminder.DayTemplate.Program.IsActive
            && db.WorkoutPushDevices.Any(device => device.UserId == reminder.DayTemplate.Program.UserId && device.User.IsEnabled));
        var reminders = await activeReminders.AsNoTracking()
            .Include(reminder => reminder.DayTemplate).ThenInclude(day => day.Program)
            .ToListAsync(cancellationToken);
        using var httpClient = httpClientFactory.CreateClient(PushClientName);
        var client = new PushServiceClient(httpClient) { AutoRetryAfter = false };

        foreach (var reminder in reminders)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var local = reminder.LocalTime(now);
            if (!reminder.IsDue(now, local)) continue;

            var userId = reminder.DayTemplate.Program.UserId;
            var devices = await db.WorkoutPushDevices.AsNoTracking()
                .Where(device => device.UserId == userId && device.User.IsEnabled).ToListAsync(cancellationToken);
            if (devices.Count == 0) continue;

            using var authentication = await push.GetAuthenticationAsync(cancellationToken);
            var date = DateOnly.FromDateTime(local);
            reminder.StartOccurrence(date);
            var sentCount = reminder.SentCount + 1;
            // Claim each send before making the external request, so a restart or two workers cannot send it twice.
            var newVersion = Guid.NewGuid();
            var claimed = await activeReminders.Where(row => row.DayTemplateId == reminder.DayTemplateId && row.Version == reminder.Version)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(row => row.ReminderDate, date)
                    .SetProperty(row => row.OccurrenceId, reminder.OccurrenceId)
                    .SetProperty(row => row.LastSentUtc, now)
                    .SetProperty(row => row.SentCount, sentCount)
                    .SetProperty(row => row.Dismissed, false)
                    .SetProperty(row => row.KeepReminding, reminder.KeepReminding)
                    .SetProperty(row => row.Version, newVersion), cancellationToken);
            if (claimed == 0) continue;

            var payload = JsonSerializer.Serialize(new
            {
                title = "Workout reminder",
                body = $"{reminder.DayTemplate.Name} is scheduled for today.",
                programId = reminder.DayTemplate.PplProgramId,
                occurrenceId = reminder.OccurrenceId,
                canKeepReminding = sentCount < PplWorkoutReminder.MaxCount && !reminder.KeepReminding
            }, JsonOptions);
            var message = new PushMessage(payload)
            {
                TimeToLive = Math.Min(900, (int)(TimeSpan.FromDays(1) - local.TimeOfDay).TotalSeconds)
            };

            foreach (var device in devices)
            {
                if (!WorkoutPushService.IsSupportedEndpoint(device.Endpoint)) continue;

                var subscription = new PushSubscription
                {
                    Endpoint = device.Endpoint,
                    Keys = new Dictionary<string, string> { ["p256dh"] = device.PublicKey, ["auth"] = device.AuthSecret }
                };
                try
                {
                    await client.RequestPushMessageDeliveryAsync(subscription, message, authentication, cancellationToken);
                }
                catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
                {
                    await db.WorkoutPushDevices.Where(row => row.Id == device.Id && row.UserId == device.UserId
                        && row.PublicKey == device.PublicKey && row.AuthSecret == device.AuthSecret)
                        .ExecuteDeleteAsync(cancellationToken);
                }
                catch (PushServiceClientException ex)
                {
                    logger.LogWarning("Workout push for device {DeviceId} was rejected with HTTP {Status}.", device.Id, (int)ex.StatusCode);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("Workout push for device {DeviceId} failed ({ErrorType}).", device.Id, ex.GetType().Name);
                }
            }
        }
    }
}

public sealed class PplReminderHostedService(IServiceScopeFactory scopeFactory, ILogger<PplReminderHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PplReminderDispatcher>().SendDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Workout reminder dispatch failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
