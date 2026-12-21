using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class CrossProgramHistoryTests
{
    [Fact]
    public async Task PauseKeepsSessionsAndEndRemovesOnlyUntouchedSessions()
    {
        await using var connection = await OpenAsync();
        await using var context = await CreateContextAsync(connection);
        var (program, logged, untouched) = await SeedPplProgramAsync(context, "owner");

        var service = CreateProgramService(context, "owner");
        await service.PauseProgramAsync(program.Id);
        context.ChangeTracker.Clear();
        var paused = await context.PplPrograms.SingleAsync(p => p.Id == program.Id);
        Assert.Equal("Paused", paused.StatusLabel);
        Assert.Equal(2, await context.PplSessions.CountAsync());

        await service.EndProgramAsync(program.Id);
        context.ChangeTracker.Clear();
        var ended = await context.PplPrograms.SingleAsync(p => p.Id == program.Id);
        Assert.False(ended.IsActive);
        Assert.NotNull(ended.EndedAt);
        Assert.Equal("Ended", ended.StatusLabel);
        Assert.Equal([logged.Id], await context.PplSessions.Select(s => s.Id).ToListAsync());
        Assert.DoesNotContain(untouched.Id, await context.PplSessions.Select(s => s.Id).ToListAsync());

        await service.SetActiveProgramAsync(program.Id);
        context.ChangeTracker.Clear();
        var resumed = await context.PplPrograms.SingleAsync(p => p.Id == program.Id);
        Assert.True(resumed.IsActive);
        Assert.Null(resumed.EndedAt);
    }

    [Fact]
    public async Task OtherUsersCannotPauseOrEndProgram()
    {
        await using var connection = await OpenAsync();
        await using var context = await CreateContextAsync(connection);
        var (program, _, _) = await SeedPplProgramAsync(context, "owner");

        var intruder = CreateProgramService(context, "intruder");
        await intruder.PauseProgramAsync(program.Id);
        await intruder.EndProgramAsync(program.Id);

        context.ChangeTracker.Clear();
        var stored = await context.PplPrograms.SingleAsync(p => p.Id == program.Id);
        Assert.True(stored.IsActive);
        Assert.Null(stored.EndedAt);
        Assert.Equal(2, await context.PplSessions.CountAsync());
    }

    [Fact]
    public async Task PplPreviousSetsFallBackToFiveThreeOneAccessoryWithCloseName()
    {
        await using var connection = await OpenAsync();
        await using var context = await CreateContextAsync(connection);
        await SeedAccessoryLogAsync(context, "owner", "Face Pull", 40, 15, new DateTime(2026, 9, 1));
        await SeedAccessoryLogAsync(context, "intruder", "Face Pulls", 90, 5, new DateTime(2026, 9, 5));
        var (_, _, untouched) = await SeedPplProgramAsync(context, "owner", exerciseName: "Face Pulls", loggedName: "Bench Press");

        var previous = await new PplSessionService(context, new TestCurrentUserService("owner"))
            .GetPreviousSetsAsync(untouched.Id);

        var exerciseId = untouched.Exercises.Single().Id;
        var sets = previous[exerciseId];
        Assert.Equal(3, sets.Count);
        Assert.All(sets.Values, set =>
        {
            Assert.Equal(40, set.Weight);
            Assert.Equal(15, set.Reps);
            Assert.Equal("5/3/1", set.Source);
        });
    }

    [Fact]
    public async Task PushdownHistoryPrefersCurrentProgramBySetAndKeepsHeaviestLoadSeparate()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateContextAsync(connection);
        var (program, lastWeek, open) = await SeedPplProgramAsync(db, "owner",
            exerciseName: "Tricep Pushdown", loggedName: "Cable Triceps Pushdowns", loggedWeight: 55);
        program.Split = TrainingSplit.FullBody;
        var (_, otherSplit, _) = await SeedPplProgramAsync(db, "owner",
            loggedName: "Tricep Pushdown", loggedWeight: 70);
        otherSplit.OccurredOn = open.OccurredOn.AddDays(-2);
        var previousSets = lastWeek.Exercises.Single().Sets;
        previousSets.Single(s => s.SetNumber == 1).ActualReps = 13;
        previousSets.Single(s => s.SetNumber == 2).ActualReps = 11;
        previousSets.Single(s => s.SetNumber == 3).IsCompleted = false;

        // The most recent session was partial. Set 2 should still reference the previous week.
        var partial = new PplSession
        {
            Program = program, DayTemplate = open.DayTemplate, Status = WorkoutStatus.Completed,
            OccurredOn = open.OccurredOn.AddDays(-7),
            Exercises = [new PplSessionExercise
            {
                ExerciseName = "Tricep Push-down",
                Sets = [new PplSessionSet { SetNumber = 1, ActualWeight = 60, ActualReps = 12, IsCompleted = true }]
            }]
        };
        db.PplSessions.Add(partial);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var sessions = new PplSessionService(db, new TestCurrentUserService("owner"));
        var exercise = (await sessions.GetSessionWithDetailsAsync(open.Id))!.Exercises.Single();
        Assert.Equal(70, exercise.EffectiveSuggestedWeight);
        var last = (await sessions.GetPreviousSetsAsync(open.Id))[exercise.Id];
        Assert.Equal(12, last[1].Reps);
        Assert.Equal(60, last[1].Weight);
        Assert.Null(last[1].Source);
        Assert.Equal(11, last[2].Reps);
        Assert.Equal(55, last[2].Weight);
        Assert.Equal("PPL", last[3].Source);
        Assert.Equal(70, last[3].Weight);
        var atWeight = (await sessions.GetSameWeightPreviousSetsAsync(open.Id))[exercise.Id];
        Assert.Equal(13, atWeight.Single(s => s.SetNumber == 1 && s.Weight == 55).Reps);
        Assert.Equal("PPL", atWeight.Single(s => s.SetNumber == 1 && s.Weight == 70).Source);
    }

    [Fact]
    public async Task LibrarySuggestionUsesPplHistoryForOwnerOnly()
    {
        await using var connection = await OpenAsync();
        await using var context = await CreateContextAsync(connection);
        var definition = new ExerciseDefinition { Name = "Chest Supported Row", UserId = "owner" };
        context.ExerciseDefinitions.Add(definition);
        await context.SaveChangesAsync();
        await SeedPplProgramAsync(context, "owner", loggedName: "Chest Supported Row", loggedWeight: 70);

        var suggestion = await new AccessoryService(context, new TestCurrentUserService("owner"))
            .GetSuggestedUsageAsync($"d:{definition.Id}");
        Assert.NotNull(suggestion);
        Assert.Equal(70, suggestion.Weight);
        Assert.Equal(8, suggestion.Reps);
        Assert.Equal(3, suggestion.Sets);
        Assert.Equal("PPL", suggestion.Source);
        Assert.NotNull(suggestion.LastPerformed);

        Assert.Null(await new AccessoryService(context, new TestCurrentUserService("intruder"))
            .GetSuggestedUsageAsync($"d:{definition.Id}"));
    }

    [Fact]
    public async Task HeaviestWeightSurvivesALighterSessionAcrossAccessoriesPplAndFullBody()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateContextAsync(connection);
        var user = new TestCurrentUserService("owner");
        var sessions = new PplSessionService(db, user);
        var programs = CreateProgramService(db, "owner");
        var accessories = new AccessoryService(db, user);
        var date = DateTime.UtcNow.Date;
        await SeedAccessoryLogAsync(db, "owner", "Bench Press", 175, 4, date.AddDays(-10));
        await SeedAccessoryLogAsync(db, "intruder", "Bench Press", 300, 4, date.AddDays(-9));
        var accessory = await db.Accessories.SingleAsync(a => a.UserId == "owner" && a.Name == "Bench Press");

        var full = await programs.CreateProgramAsync("Full Body", 3, split: TrainingSplit.FullBody);
        var days = await programs.GetWeekWorkoutTemplatesAsync(full.Id, 1);
        var first = await programs.StartSessionAsync(full.Id, days[0].Id);
        var bench = first.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press");
        Assert.Equal(175, bench.SuggestedWeight);
        await sessions.UpdateSetAsync(bench.Sets.Last().Id, 185, 5, true);
        await sessions.CompleteSessionAsync(first.Id);

        var ppl = await programs.CreateProgramAsync("PPL", 3);
        var push = await programs.GetOrCreateNextSessionAsync(ppl.Id);
        var lighter = push.Exercises.Single(e => e.ExerciseName == bench.ExerciseName);
        Assert.Equal(185, lighter.SuggestedWeight);
        await sessions.UpdateSetAsync(lighter.Sets.MaxBy(s => s.SetNumber)!.Id, 145, lighter.RepsMax, true);
        await sessions.CompleteSessionAsync(push.Id);
        db.ChangeTracker.Clear();

        var suggestion = await accessories.GetSuggestedUsageAsync(accessory.Id);
        Assert.Equal(185, suggestion!.Weight);
        Assert.Equal("Full Body", suggestion.Source);
        Assert.Equal(5, suggestion.Reps);
        await programs.SetActiveProgramAsync(full.Id);
        var next = await programs.StartSessionAsync(full.Id, days[2].Id);
        Assert.Equal(185, next.Exercises.Single(e => e.ExerciseName == bench.ExerciseName).SuggestedWeight);
    }

    [Fact]
    public async Task OpenWorkoutUsesEarlierBestWithoutChangingTheSnapshotOrEnteredWeights()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateContextAsync(connection);
        var (_, _, open) = await SeedPplProgramAsync(db, "owner", loggedWeight: 130);
        var exercise = open.Exercises.Single();
        exercise.SuggestedWeight = 95;
        await SeedAccessoryLogAsync(db, "owner", "Lat Pulldown", 160, 8, open.OccurredOn.AddDays(1));
        db.ChangeTracker.Clear();

        var sessions = new PplSessionService(db, new TestCurrentUserService("owner"));
        var loaded = (await sessions.GetSessionWithDetailsAsync(open.Id))!.Exercises.Single();
        Assert.Equal(130, loaded.EffectiveSuggestedWeight);
        Assert.Equal(95, loaded.SuggestedWeight);
        var last = loaded.Sets.MaxBy(s => s.SetNumber)!;
        await sessions.UpdateSetAsync(last.Id, 110, last.TargetReps, true, weightEdited: true);
        Assert.Equal(110, last.ActualWeight);
        Assert.Equal(130, PplSessionService.NextWeightAfterTarget(loaded));
    }

    [Fact]
    public async Task AccessoryMatchKeepsTheHeaviestLoadAcrossRepRangesAndLowerSetupValues()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateContextAsync(connection);
        var date = DateTime.UtcNow.Date;
        await SeedAccessoryLogAsync(db, "owner", "Cable Tricep Pushdown", 65, 5, date.AddDays(-5));
        await SeedAccessoryLogAsync(db, "owner", "Cable Tricep Pushdown", 50, 12, date.AddDays(-1));
        await SeedAccessoryLogAsync(db, "owner", "Overhead Tricep Extension", 100, 8, date.AddDays(-1));
        await SeedPplProgramAsync(db, "owner", loggedName: "Tricep Pushdown", loggedWeight: 45);
        await SeedAccessoryLogAsync(db, "owner", "Dumbbell Tricep Pushdown", 90, 8, date.AddDays(-1));

        var programs = CreateProgramService(db, "owner");
        var setup = await programs.CreateProgramWithWeightsAsync("PPL", 5);
        var slot = setup.Program.DayTemplates.SelectMany(d => d.ExerciseSlots)
            .Single(s => s.ExerciseName == "Tricep Pushdown");
        Assert.Equal(65, slot.StartingWeight);
        Assert.Equal(5, setup.StartingWeights[slot.Id].LoggedReps);
        await programs.ConfigureStartingWeightsAsync(setup.Program.Id, new Dictionary<int, double?> { [slot.Id] = 45 });
        var push = await programs.GetOrCreateNextSessionAsync(setup.Program.Id);
        Assert.Equal(65, push.Exercises.Single(e => e.ExerciseName == slot.ExerciseName).SuggestedWeight);
    }

    [Fact]
    public async Task StartingEstimatesIncludeAccessoryLogsWithFuzzyNames()
    {
        await using var connection = await OpenAsync();
        await using var context = await CreateContextAsync(connection);
        await SeedAccessoryLogAsync(context, "owner", "Face Pull", 50, 10, new DateTime(2026, 9, 1));

        var estimates = new EstimatedStrengthService(context, new WeightCalculator());
        var oneRepMax = (await estimates.GetProfileAsync("owner")).GetOneRepMax("Face Pulls");
        Assert.NotNull(oneRepMax);
        Assert.True(oneRepMax > 50);

        Assert.Null((await estimates.GetProfileAsync("intruder")).GetOneRepMax("Face Pulls"));
    }

    private static PplProgramService CreateProgramService(AppDbContext context, string userId)
    {
        var calculator = new WeightCalculator();
        return new PplProgramService(
            context, new TestCurrentUserService(userId), new EstimatedStrengthService(context, calculator), calculator);
    }

    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<AppDbContext> CreateContextAsync(SqliteConnection connection)
    {
        var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.Users.AddRange(
            new ApplicationUser { Id = "owner", UserName = "owner" },
            new ApplicationUser { Id = "intruder", UserName = "intruder" });
        await context.SaveChangesAsync();
        return context;
    }

    private static async Task SeedAccessoryLogAsync(
        AppDbContext context, string userId, string accessoryName, double weight, int reps, DateTime date)
    {
        var cycle = new Cycle { UserId = userId, Name = $"{userId} cycle" };
        var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
        var workout = new Workout { Week = week, MainLiftType = LiftType.BenchPress, OccurredOn = date, Status = WorkoutStatus.Completed };
        workout.WorkoutAccessories.Add(new WorkoutAccessory
        {
            Accessory = new Accessory { Name = accessoryName, UserId = userId },
            Weight = weight,
            Reps = reps,
            Sets = 3,
            IsCompleted = true
        });
        context.Cycles.Add(cycle);
        context.Workouts.Add(workout);
        await context.SaveChangesAsync();
    }

    private static async Task<(PplProgram Program, PplSession Logged, PplSession Untouched)> SeedPplProgramAsync(
        AppDbContext context,
        string userId,
        string exerciseName = "Lat Pulldown",
        string loggedName = "Lat Pulldown",
        double loggedWeight = 100)
    {
        var program = new PplProgram { UserId = userId, Name = "PPL", DaysPerWeek = 3, IsActive = true };
        var day = new PplDayTemplate { Program = program, DayType = PplDayType.Pull, OrderInWeek = 1, Name = "Pull" };
        var loggedSlot = new PplExerciseSlot { OrderInDay = 1, ExerciseName = loggedName };
        var nextSlot = new PplExerciseSlot { OrderInDay = 2, ExerciseName = exerciseName };
        day.ExerciseSlots.Add(loggedSlot);
        day.ExerciseSlots.Add(nextSlot);

        var logged = new PplSession
        {
            Program = program, DayTemplate = day, Status = WorkoutStatus.Completed, OccurredOn = new DateTime(2026, 9, 10)
        };
        var loggedExercise = new PplSessionExercise
        {
            ExerciseSlot = loggedSlot, ExerciseName = loggedName, TargetSets = 3, RepsMin = 8, RepsMax = 12, OrderInSession = 1
        };
        for (var i = 1; i <= 3; i++)
            loggedExercise.Sets.Add(new PplSessionSet
            {
                SetNumber = i, TargetReps = 8, ActualReps = 8, ActualWeight = loggedWeight, IsCompleted = true
            });
        logged.Exercises.Add(loggedExercise);

        var untouched = new PplSession { Program = program, DayTemplate = day, OccurredOn = new DateTime(2026, 9, 20) };
        var untouchedExercise = new PplSessionExercise
        {
            ExerciseSlot = nextSlot, ExerciseName = exerciseName, TargetSets = 3, RepsMin = 8, RepsMax = 12, OrderInSession = 1
        };
        for (var i = 1; i <= 3; i++)
            untouchedExercise.Sets.Add(new PplSessionSet { SetNumber = i, TargetReps = 8 });
        untouched.Exercises.Add(untouchedExercise);

        context.PplPrograms.Add(program);
        context.PplSessions.AddRange(logged, untouched);
        await context.SaveChangesAsync();
        return (program, logged, untouched);
    }

    private sealed class TestCurrentUserService(string userId) : ICurrentUserService
    {
        public Task<string> GetUserIdAsync() => Task.FromResult(userId);
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>(userId);
    }
}
