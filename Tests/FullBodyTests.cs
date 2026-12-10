using System.Text;
using FiveThreeOneTracker.Components.Shared;
using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using FiveThreeOneTracker.Services.Export;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class FullBodyTests
{
    [Fact]
    public async Task OnlyFullBodySetupRendersTheDaySlider()
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddDbContextFactory<AppDbContext>(options => options.UseSqlite("Data Source=:memory:"))
            .AddScoped<ICurrentUserService, TestCurrentUserService>()
            .AddScoped<IWeightCalculator, WeightCalculator>()
            .AddScoped<IEstimatedStrengthService, EstimatedStrengthService>()
            .AddScoped<IPplProgramService, PplProgramService>()
            .AddScoped<IAccessoryService, AccessoryService>()
            .AddScoped<IExerciseLibraryService, ExerciseLibraryService>()
            .AddScoped<GymEquipmentService>()
            .AddScoped<NavigationManager, TestNavigationManager>()
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, services.GetRequiredService<ILoggerFactory>());

        var (fullBody, ppl) = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var fullBodyParameters = ParameterView.FromDictionary(new Dictionary<string, object?>
                { [nameof(ProgramSetup.IsFullBody)] = true });
            var fullBodySetup = await renderer.RenderComponentAsync<ProgramSetup>(fullBodyParameters);
            var pplSetup = await renderer.RenderComponentAsync<ProgramSetup>();
            return (fullBodySetup.ToHtmlString(), pplSetup.ToHtmlString());
        });

        Assert.Contains("New Full Body Program", fullBody);
        Assert.Contains("type=\"range\" min=\"2\" max=\"6\" step=\"1\" value=\"3\"", fullBody);
        Assert.DoesNotContain("PPL UL", fullBody);
        Assert.Contains("New PPL Program", ppl);
        Assert.Contains("PPL UL", ppl);
        Assert.DoesNotContain("type=\"range\"", ppl);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task FullBodySchedulesTheSelectedNumberOfWorkoutsAndRepeatsNextWeek(int daysPerWeek)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var user = new TestCurrentUserService();
        var calculator = new WeightCalculator();
        var programs = new PplProgramService(db, user, new EstimatedStrengthService(db, calculator), calculator);
        var sessions = new PplSessionService(db, user);

        var created = await programs.CreateProgramAsync("Garage Full Body", daysPerWeek, split: TrainingSplit.FullBody);
        db.ChangeTracker.Clear();
        var program = (await programs.GetProgramWithDetailsAsync(created.Id))!;
        Assert.Equal("Full Body", program.SplitName);
        Assert.Equal("Full Body", program.SplitAbbreviation);
        Assert.False(program.IsUpperLower);
        Assert.Equal(daysPerWeek, program.DaysPerWeek);
        Assert.Equal(Enumerable.Range(1, daysPerWeek), program.DayTemplates.Select(day => day.OrderInWeek));
        Assert.All(program.DayTemplates, day =>
        {
            Assert.Equal(PplDayType.FullBody, day.DayType);
            Assert.All(day.ExerciseSlots, slot => Assert.NotNull(slot.ExerciseDefinitionId));
        });

        for (var day = 1; day <= daysPerWeek; day++)
        {
            var session = await programs.GetOrCreateNextSessionAsync(program.Id);
            Assert.Equal(day, session.DayTemplate.OrderInWeek);
            await sessions.CompleteSessionAsync(session.Id);
        }

        var nextWeek = await programs.GetWeekPlanAsync(program.Id);
        Assert.Equal(2, nextWeek.WeekNumber);
        Assert.Equal(daysPerWeek, nextWeek.Days.Count);
        Assert.Equal(1, nextWeek.Suggested?.OrderInWeek);
    }

    [Fact]
    public async Task FiveDayFullBodyAndPplUpperLowerKeepTheirOwnWorkoutsAndShareWeightHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var user = new TestCurrentUserService();
        var calculator = new WeightCalculator();
        var programs = new PplProgramService(db, user, new EstimatedStrengthService(db, calculator), calculator);
        var sessions = new PplSessionService(db, user);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => programs.CreateProgramAsync("Too few", 1, split: TrainingSplit.FullBody));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => programs.CreateProgramAsync("Too many", 7, split: TrainingSplit.FullBody));

        var fullBody = await programs.CreateProgramAsync("Garage", 5, split: TrainingSplit.FullBody);
        var session = await programs.GetOrCreateNextSessionAsync(fullBody.Id);
        var bench = session.Exercises.Single(exercise => exercise.ExerciseName == "Barbell Bench Press");
        await sessions.UpdateSetAsync(bench.Sets.First().Id, 135, 8, true);

        var upperLower = await programs.CreateProgramWithWeightsAsync("Garage", 5);
        Assert.Equal("PPL UL", upperLower.Program.SplitAbbreviation);
        Assert.Equal(upperLower.Program.Id, (await programs.GetActiveProgramAsync())?.Id);
        var upperLowerBench = upperLower.Program.DayTemplates.First().ExerciseSlots.Single(slot => slot.ExerciseName == bench.ExerciseName);
        Assert.Equal(135, upperLowerBench.StartingWeight);
        Assert.Equal("Full Body", upperLower.StartingWeights[upperLowerBench.Id].Source);

        await programs.SetActiveProgramAsync(fullBody.Id);
        Assert.Equal(fullBody.Id, (await programs.GetActiveProgramAsync())?.Id);
        Assert.Equal(session.Id, (await programs.GetOrCreateNextSessionAsync(fullBody.Id)).Id);

        var history = new ExerciseHistoryService(db, user, calculator);
        var benchSummary = Assert.Single(await history.GetExerciseSummariesAsync());
        Assert.Equal(["Full Body"], benchSummary.Sources);

        var exporter = new WorkoutExportService(db, user, [new MarkdownWorkoutExporter()], NullLogger<WorkoutExportService>.Instance);
        var export = await exporter.ExportAsync(new WorkoutExportRequest
            { Scope = WorkoutExportScope.PplSession, Id = session.Id, Format = WorkoutExportFormat.Markdown });
        var markdown = Encoding.UTF8.GetString(export.Content);
        Assert.Contains("**Program:** Full Body", markdown);
        Assert.Contains("**Workout Type:** Full Body", markdown);
    }

    private sealed class TestCurrentUserService : ICurrentUserService
    {
        public Task<string> GetUserIdAsync() => Task.FromResult("owner");
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>("owner");
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://example.test/", "https://example.test/full-body/new");
    }
}
