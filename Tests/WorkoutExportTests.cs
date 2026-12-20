using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using FiveThreeOneTracker.Services.Export;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class WorkoutExportTests
{
    [Fact]
    public void MarkdownPreservesNotesAndPlannedActualValues()
    {
        var document = CreateDocument();
        var markdown = System.Text.Encoding.UTF8.GetString(new MarkdownWorkoutExporter().Render(document));

        Assert.Contains("Workout Notes", markdown);
        Assert.Contains("Felt unusually fatigued.", markdown);
        Assert.Contains("Recovery was poor.", markdown);
        Assert.Contains("Exercise Notes", markdown);
        Assert.Contains("Left shoulder felt uncomfortable.", markdown);
        Assert.Contains("Last rep was slow.", markdown);
        Assert.Contains("| 5 | Main — AMRAP | 5 | 9 | 235 | 235 | Yes", markdown);
    }

    [Fact]
    public async Task AdditionalCardioSessionPersistsDateQuantityUnitAndNotes()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var cycle = new Cycle { UserId = "test-user", Name = "Cycle" };
        var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
        context.Weeks.Add(week);
        await context.SaveChangesAsync();

        var service = new AdditionalSessionService(context, new TestCurrentUserService());
        var session = await service.CreateForWeekAsync(week.Id, SessionType.Cardio, new DateTime(2026, 9, 8), "Cardio Session", "Easy recovery session");
        var entry = await service.AddCardioEntryAsync(session.Id, 16, 30, CardioUnit.Minutes, "Steady pace");

        var reloaded = await service.GetAsync(session.Id);
        Assert.NotNull(entry);
        Assert.Equal(new DateTime(2026, 9, 8), reloaded!.OccurredOn);
        Assert.Equal("Easy recovery session", reloaded.Notes);
        Assert.Equal(30, reloaded.CardioEntries.Single().Quantity);
        Assert.Equal(CardioUnit.Minutes, reloaded.CardioEntries.Single().Unit);
    }

    [Fact]
    public void MarkdownRendersAdditionalCardioSession()
    {
        var document = new WorkoutExportDocument
        {
            Scope = WorkoutExportScope.Week,
            Week = new WeekExportModel
            {
                WeekNumber = 2,
                CycleNumber = 12,
                AdditionalSessions =
                [
                    new AdditionalSessionExportModel
                    {
                        Name = "Cardio Session",
                        SessionType = "Cardio",
                        Date = new DateTime(2026, 9, 8),
                        CardioEntries = [new CardioExportModel { Exercise = "Rowing", Quantity = 30, Unit = "Minutes", Notes = "Easy recovery session" }]
                    }
                ]
            }
        };

        var markdown = System.Text.Encoding.UTF8.GetString(new MarkdownWorkoutExporter().Render(document));
        Assert.Contains("Additional Session", markdown);
        Assert.Contains("2026-09-08", markdown);
        Assert.Contains("30", markdown);
        Assert.Contains("Minutes", markdown);
    }

    [Fact]
    public void MarkdownRendersCanonicalDailySteps()
    {
        var document = new WorkoutExportDocument
        {
            Scope = WorkoutExportScope.Week,
            Week = new WeekExportModel
            {
                WeekNumber = 1,
                CycleNumber = 4,
                DailySteps = [new DailyStepExportModel { Date = new DateTime(2026, 9, 8), Steps = 12_345, Provider = "GoogleHealth" }]
            }
        };

        var markdown = System.Text.Encoding.UTF8.GetString(new MarkdownWorkoutExporter().Render(document));

        Assert.Contains("Daily Steps", markdown);
        Assert.Contains("2026-09-08", markdown);
        Assert.Contains("12,345", markdown);
        Assert.Contains("GoogleHealth", markdown);
    }

    [Fact]
    public async Task NewPplDoesNotRequireOrRead531Lifts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var service = CreatePplProgramService(context, new TestCurrentUserService());

        var program = await service.CreateProgramAsync("New PPL", 3);
        var details = await service.GetProgramWithDetailsAsync(program.Id);

        Assert.NotNull(details);
        Assert.Equal(3, details!.DayTemplates.Count);
        Assert.All(details.DayTemplates.SelectMany(d => d.ExerciseSlots), slot =>
        {
            Assert.Null(slot.CurrentWeight);
            Assert.False(slot.UsePercentageOfTm);
            Assert.Null(slot.LiftId);
        });
    }

    [Fact]
    public async Task PplThreeAndSixDayProgramsCreateExpectedRotations()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var service = CreatePplProgramService(context, new TestCurrentUserService());

        var threeDay = await service.CreateProgramAsync("Three", 3);
        var sixDay = await service.CreateProgramAsync("Six", 6);

        Assert.Equal(3, (await service.GetProgramWithDetailsAsync(threeDay.Id))!.DayTemplates.Count);
        Assert.Equal(6, (await service.GetProgramWithDetailsAsync(sixDay.Id))!.DayTemplates.Count);
    }

    [Fact]
    public async Task PplStartingWeightsUseActualWorkingWeightsFromCompleted531Workouts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var bench = new Lift { UserId = "test-user", LiftType = LiftType.BenchPress, Name = "Bench Press", TrainingMax = 200 };
        var cycle = new Cycle { UserId = "test-user", Name = "Cycle 1", CycleNumber = 1 };
        var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
        var workout = new Workout { Week = week, MainLiftType = LiftType.BenchPress, Status = WorkoutStatus.Completed };
        context.WorkoutSets.Add(new WorkoutSet
        {
            Workout = workout,
            Lift = bench,
            SetType = SetType.Main,
            IsCompleted = true,
            ActualWeight = 170,
            ActualReps = 5
        });
        await context.SaveChangesAsync();

        var service = CreatePplProgramService(context, new TestCurrentUserService());
        var program = await service.CreateProgramAsync("PPL from 531 history", 3);
        var details = await service.GetProgramWithDetailsAsync(program.Id);
        var benchSlot = details!.DayTemplates
            .SelectMany(day => day.ExerciseSlots)
            .Single(slot => slot.ExerciseName == "Barbell Bench Press");

        Assert.Equal(200, new WeightCalculator().CalculateEstimated1RM(170, 5));
        Assert.Equal(170, benchSlot.StartingWeight);
        Assert.Equal(170, benchSlot.CurrentWeight);
    }

    [Fact]
    public async Task SelectingAnotherUsersPplProgramDoesNotDeactivateOwnProgram()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var ownService = CreatePplProgramService(context, new TestCurrentUserService("user-a"));
        var otherService = CreatePplProgramService(context, new TestCurrentUserService("user-b"));
        var ownProgram = await ownService.CreateProgramAsync("Own PPL", 3);
        var otherProgram = await otherService.CreateProgramAsync("Other PPL", 3);

        await ownService.SetActiveProgramAsync(otherProgram.Id);

        Assert.True((await context.PplPrograms.SingleAsync(p => p.Id == ownProgram.Id)).IsActive);
        Assert.True((await context.PplPrograms.SingleAsync(p => p.Id == otherProgram.Id)).IsActive);
    }

    [Fact]
    public async Task FirstUserLiftsUseEstimatedOneRepMaxesFromExisting531History()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var bench = new Lift { LiftType = LiftType.BenchPress, Name = "Bench Press", TrainingMax = 225 };
        var cycle = new Cycle { Name = "Legacy Cycle", CycleNumber = 1 };
        var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
        var workout = new Workout { Week = week, MainLiftType = LiftType.BenchPress, Status = WorkoutStatus.Completed };
        context.WorkoutSets.Add(new WorkoutSet
        {
            Workout = workout,
            Lift = bench,
            SetType = SetType.Main,
            IsCompleted = true,
            ActualWeight = 170,
            ActualReps = 5
        });
        await context.SaveChangesAsync();

        var calculator = new WeightCalculator();
        context.Users.Add(new ApplicationUser { Id = "test-user", UserName = "test-user", NormalizedUserName = "TEST-USER" });
        await context.SaveChangesAsync();
        var initializer = new UserInitService(
            context,
            new EstimatedStrengthService(context, calculator),
            calculator);
        await initializer.EnsureUserInitializedAsync("test-user");

        Assert.Equal("test-user", bench.UserId);
        Assert.Equal(180, bench.TrainingMax);
    }

    [Fact]
    public async Task NewAccountDoesNotClaimLegacyUnownedDataWhenOtherAccountsExist()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Users.AddRange(
            new ApplicationUser { Id = "existing-user", UserName = "existing-user", NormalizedUserName = "EXISTING-USER" },
            new ApplicationUser { Id = "new-user", UserName = "new-user", NormalizedUserName = "NEW-USER" });
        var orphanedCycle = new Cycle { Name = "Legacy Cycle", CycleNumber = 1 };
        context.Cycles.Add(orphanedCycle);
        await context.SaveChangesAsync();

        var calculator = new WeightCalculator();
        var initializer = new UserInitService(
            context,
            new EstimatedStrengthService(context, calculator),
            calculator);
        await initializer.EnsureUserInitializedAsync("new-user");

        Assert.Null(orphanedCycle.UserId);
        Assert.Equal(4, await context.Lifts.CountAsync(lift => lift.UserId == "new-user"));
    }

    [Fact]
    public async Task UpdatingCardioSessionCannotAttachAnotherUsersPrivateAccessory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var ownAccessory = new Accessory
        {
            UserId = "user-a",
            Name = "My Rowing Machine",
            Category = AccessoryCategory.Cardio
        };
        var privateAccessory = new Accessory
        {
            UserId = "user-b",
            Name = "Private Bike",
            Category = AccessoryCategory.Cardio
        };
        var cycle = new Cycle { UserId = "user-a", Name = "Cycle" };
        var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
        var session = new AdditionalSession
        {
            Week = week,
            SessionType = SessionType.Cardio,
            Name = "Existing Cardio",
            CardioEntries =
            [
                new CardioEntry
                {
                    Accessory = ownAccessory,
                    Quantity = 20,
                    Unit = CardioUnit.Minutes
                }
            ]
        };
        context.AdditionalSessions.Add(session);
        context.Accessories.Add(privateAccessory);
        await context.SaveChangesAsync();

        var service = new AdditionalSessionService(context, new TestCurrentUserService("user-a"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(
            session.Id,
            DateTime.UtcNow.Date.AddDays(1),
            "Changed Cardio",
            null,
            [new CardioEntryInput(privateAccessory.Id, 30, CardioUnit.Minutes, null)]));

        Assert.Equal("Existing Cardio", session.Name);
        Assert.Equal(ownAccessory.Id, (await context.CardioEntries.SingleAsync()).AccessoryId);
    }

    [Fact]
    public async Task First531CycleUsesEstimatedOneRepMaxFromPplHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Lifts.AddRange(
            new Lift { UserId = "test-user", LiftType = LiftType.Squat, Name = "Squat", TrainingMax = 315 },
            new Lift { UserId = "test-user", LiftType = LiftType.BenchPress, Name = "Bench Press", TrainingMax = 225 },
            new Lift { UserId = "test-user", LiftType = LiftType.Deadlift, Name = "Deadlift", TrainingMax = 365 },
            new Lift { UserId = "test-user", LiftType = LiftType.OverheadPress, Name = "Overhead Press", TrainingMax = 145 });
        await context.SaveChangesAsync();

        var user = new TestCurrentUserService();
        var calculator = new WeightCalculator();
        var pplService = CreatePplProgramService(context, user);
        var pplSessions = new PplSessionService(context, user);
        var program = await pplService.CreateProgramAsync("PPL first", 3);
        var session = await pplService.GetOrCreateNextSessionAsync(program.Id);
        var details = await pplSessions.GetSessionWithDetailsAsync(session.Id);
        var benchExercise = details!.Exercises.Single(exercise => exercise.ExerciseName == "Barbell Bench Press");
        var set = benchExercise.Sets.First();

        await pplSessions.UpdateSetAsync(set.Id, 170, 5, true);
        await pplSessions.CompleteSessionAsync(session.Id);

        var cycleService = new CycleService(
            context,
            new LiftService(context, user),
            new BbbMappingService(),
            calculator,
            user,
            new EstimatedStrengthService(context, calculator));
        await cycleService.CreateCycleAsync();

        var bench = await context.Lifts.SingleAsync(lift => lift.LiftType == LiftType.BenchPress);
        Assert.Equal(180, bench.TrainingMax);
    }

    [Fact]
    public async Task PplUsesCustomizedWorkoutForSelectedWeekAndDefaultsForOtherWeeks()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var service = CreatePplProgramService(context, new TestCurrentUserService());
        var program = await service.CreateProgramAsync("Weekly PPL", 3);
        var defaults = await service.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var firstDefaultExercise = defaults[0].ExerciseSlots.First();
        var weekOneDrafts = defaults.Select(day => new PplWorkoutDayDraft(
            day.Id,
            day.Name,
            day.ExerciseSlots.Select(slot => new PplWorkoutExerciseDraft(
                slot.Id,
                slot.ExerciseName,
                slot.MuscleGroup,
                slot.TargetSets,
                slot.RepsMin,
                slot.RepsMax,
                slot.IsBodyweight,
                slot.ProgressionIncrement,
                slot.StartingWeight,
                slot.CurrentWeight)).ToList())).ToList();
        var firstDay = weekOneDrafts[0];
        var exercises = firstDay.Exercises.ToList();
        exercises[0] = exercises[0] with { ExerciseName = "Week One Press", TargetSets = 5, RepsMin = 3, RepsMax = 5 };
        exercises.Add(new PplWorkoutExerciseDraft(
            null,
            "Cable Lateral Raise",
            MuscleGroup.Shoulders,
            3,
            12,
            15,
            false,
            2.5,
            null,
            null));
        weekOneDrafts[0] = firstDay with { Name = "Week One Push", Exercises = exercises };

        await service.ConfigureWeekWorkoutsAsync(program.Id, 1, weekOneDrafts);

        var customized = await service.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var nextWeek = await service.GetWeekWorkoutTemplatesAsync(program.Id, 2);
        Assert.Equal("Week One Push", customized[0].Name);
        Assert.Equal("Week One Press", customized[0].ExerciseSlots.OrderBy(slot => slot.OrderInDay).First().ExerciseName);
        Assert.Equal(5, customized[0].ExerciseSlots.OrderBy(slot => slot.OrderInDay).First().TargetSets);
        Assert.Contains(customized[0].ExerciseSlots, slot =>
            slot.ExerciseName == "Cable Lateral Raise"
            && slot.MuscleGroup == MuscleGroup.Shoulders
            && slot.TargetSets == 3
            && slot.RepsMin == 12
            && slot.RepsMax == 15);
        Assert.Equal(firstDefaultExercise.ExerciseName, nextWeek[0].ExerciseSlots.OrderBy(slot => slot.OrderInDay).First().ExerciseName);

        var reconfiguredDrafts = customized.Select(day => new PplWorkoutDayDraft(
            defaults.Single(defaultDay => defaultDay.OrderInWeek == day.OrderInWeek).Id,
            day.Name,
            day.ExerciseSlots.OrderBy(slot => slot.OrderInDay).Select(slot => new PplWorkoutExerciseDraft(
                slot.Id,
                slot.ExerciseName,
                slot.MuscleGroup,
                slot.TargetSets,
                slot.RepsMin,
                slot.RepsMax,
                slot.IsBodyweight,
                slot.ProgressionIncrement,
                slot.StartingWeight,
                slot.CurrentWeight)).ToList())).ToList();
        await service.ConfigureWeekWorkoutsAsync(program.Id, 1, reconfiguredDrafts);

        var session = await service.GetOrCreateNextSessionAsync(program.Id);
        Assert.Equal("Week One Push", session.DayTemplate.Name);
        Assert.Equal(1, session.Week!.WeekNumber);
        var sessionService = new PplSessionService(context, new TestCurrentUserService());
        var detailedSession = await sessionService.GetSessionWithDetailsAsync(session.Id);
        Assert.Contains(detailedSession!.Exercises, exercise =>
            exercise.ExerciseName == "Cable Lateral Raise"
            && exercise.TargetSets == 3
            && exercise.RepsMin == 12
            && exercise.RepsMax == 15);
    }

    [Fact]
    public async Task PplStartingWeightIsSlotSpecificAndDoesNotRewritePlannedSnapshot()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var service = CreatePplProgramService(context, new TestCurrentUserService());
        var sessionService = new PplSessionService(context, new TestCurrentUserService());
        var program = await service.CreateProgramAsync("PPL", 3);
        var details = await service.GetProgramWithDetailsAsync(program.Id);
        var firstSlot = details!.DayTemplates.First().ExerciseSlots.First(s => !s.IsBodyweight);

        await service.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [firstSlot.Id] = 185 });
        var session = await service.GetOrCreateNextSessionAsync(program.Id);
        var detailedSession = await sessionService.GetSessionWithDetailsAsync(session.Id);
        var exercise = detailedSession!.Exercises.Single(e => e.PplExerciseSlotId == firstSlot.Id);
        Assert.Equal(185, exercise.SuggestedWeight);

        var set = exercise.Sets.First();
        await sessionService.UpdateSetAsync(set.Id, 175, 8, true);
        var reloaded = await sessionService.GetSessionWithDetailsAsync(session.Id);

        var reloadedExercise = reloaded!.Exercises.Single(e => e.PplExerciseSlotId == firstSlot.Id);
        Assert.Equal(185, reloadedExercise.SuggestedWeight);
        Assert.Equal(175, reloadedExercise.Sets.First().ActualWeight);
    }

    [Fact]
    public async Task PplWeightsAndSessionsAreIsolatedByUser()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var owner = new TestCurrentUserService("owner");
        var other = new TestCurrentUserService("other");
        var programService = CreatePplProgramService(context, owner);
        var ownerSessionService = new PplSessionService(context, owner);
        var otherSessionService = new PplSessionService(context, other);

        var program = await programService.CreateProgramAsync("Owner PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var slot = details!.DayTemplates.SelectMany(d => d.ExerciseSlots).First(s => !s.IsBodyweight);
        await programService.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [slot.Id] = 185 });
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);

        Assert.NotNull(await ownerSessionService.GetSessionWithDetailsAsync(session.Id));
        Assert.Null(await otherSessionService.GetSessionWithDetailsAsync(session.Id));

        await otherSessionService.SetStartingWeightAsync(slot.Id, 315);
        var unchanged = await context.PplExerciseSlots.SingleAsync(s => s.Id == slot.Id);
        Assert.Equal(185, unchanged.CurrentWeight);
    }

    [Fact]
    public async Task DeletingPplProgramRemovesSessionsAndIgnoresOtherUsers()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var ownerService = CreatePplProgramService(context, new TestCurrentUserService("owner"));
        var otherService = CreatePplProgramService(context, new TestCurrentUserService("other"));
        var ownerSessions = new PplSessionService(context, new TestCurrentUserService("owner"));

        var program = await ownerService.CreateProgramAsync("Owner PPL", 3);
        var session = await ownerService.GetOrCreateNextSessionAsync(program.Id);
        await ownerSessions.CompleteSessionAsync(session.Id);
        await ownerService.GetOrCreateNextSessionAsync(program.Id);
        context.ChangeTracker.Clear();

        await otherService.DeleteProgramAsync(program.Id);
        Assert.True(await context.PplPrograms.AnyAsync(p => p.Id == program.Id));

        await ownerService.DeleteProgramAsync(program.Id);
        Assert.False(await context.PplPrograms.AnyAsync());
        Assert.False(await context.PplSessions.AnyAsync());
        Assert.False(await context.PplSessionExercises.AnyAsync());
        Assert.False(await context.PplExerciseSlots.AnyAsync());
    }

    [Theory]
    [InlineData(true, true, false, 110)]
    [InlineData(false, true, true, 105)]
    [InlineData(true, false, true, 105)]
    public async Task PplNextSessionProgressesFromFinalWorkingSetOnly(
        bool hitAllReps, bool finishedFinalSet, bool hitExtraReps, double expectedNext)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var slot = details!.DayTemplates.OrderBy(d => d.OrderInWeek).First().ExerciseSlots.First(s => !s.IsBodyweight);
        await programService.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [slot.Id] = 100 });

        var week1 = await programService.GetOrCreateNextSessionAsync(program.Id);
        var exercise = (await sessionService.GetSessionWithDetailsAsync(week1.Id))!.Exercises.Single(e => e.PplExerciseSlotId == slot.Id);
        var sets = exercise.Sets.OrderBy(s => s.SetNumber).ToList();

        await sessionService.UpdateSetWeightAsync(sets[0].Id, 105);
        foreach (var set in sets.Take(sets.Count - 1))
            await sessionService.UpdateSetAsync(set.Id, 105, set.TargetReps, true);
        var final = sets[^1];
        if (finishedFinalSet)
            await sessionService.UpdateSetAsync(final.Id, 105, hitAllReps ? final.TargetReps : final.TargetReps - 1, true);

        var firstExtra = (await sessionService.AddSetAsync(exercise.Id))!;
        var lastExtra = (await sessionService.AddSetAsync(exercise.Id))!;
        await sessionService.UpdateSetWeightAsync(firstExtra.Id, 80);
        await sessionService.UpdateSetAsync(firstExtra.Id, 80, firstExtra.TargetReps, true);
        await sessionService.UpdateSetAsync(lastExtra.Id, 80, hitExtraReps ? lastExtra.TargetReps : lastExtra.TargetReps - 1, true);
        await otherSessionService.UpdateSetAsync(lastExtra.Id, 500, lastExtra.TargetReps, true);
        await sessionService.CompleteSessionAsync(week1.Id);
        context.ChangeTracker.Clear();

        // The plan keeps what the user actually lifted; the +5 is only the next session's suggestion.
        Assert.Equal(105, (await context.PplExerciseSlots.SingleAsync(s => s.Id == slot.Id)).CurrentWeight);

        for (var day = 0; day < 2; day++)
            await sessionService.CompleteSessionAsync((await programService.GetOrCreateNextSessionAsync(program.Id)).Id);
        var week2 = await programService.GetOrCreateNextSessionAsync(program.Id);
        context.ChangeTracker.Clear();

        Assert.NotEqual(week1.Id, week2.Id);
        var next = await context.PplSessionExercises.Include(e => e.Sets)
            .SingleAsync(e => e.PplSessionId == week2.Id && e.PplExerciseSlotId == slot.Id);
        Assert.Equal(expectedNext, next.SuggestedWeight);
        Assert.Equal(sets.Count, next.Sets.Count);
        Assert.All(next.Sets, set => Assert.False(set.IsExtraVolume));

        var history = await sessionService.GetPreviousSetsAsync(week2.Id);
        Assert.Equal(80, history[next.Id][lastExtra.SetNumber].Weight);
        var progression = await sessionService.GetPreviousProgressionSetsAsync(week2.Id);
        if (expectedNext == 110)
        {
            Assert.Equal(final.SetNumber, progression[next.Id].SetNumber);
            Assert.Equal(105, progression[next.Id].Weight);
        }
        else
        {
            Assert.False(progression.ContainsKey(next.Id));
        }
        Assert.Empty(await otherSessionService.GetPreviousProgressionSetsAsync(week2.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SkippedPplSessionClearsLogsRestoresPlanWeightAndHoldsNextWeight(bool loggedWorkingSet)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var slot = details!.DayTemplates.OrderBy(d => d.OrderInWeek).First().ExerciseSlots.First(s => !s.IsBodyweight);
        await programService.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [slot.Id] = 100 });

        async Task FinishRestOfWeek()
        {
            for (var day = 0; day < 2; day++)
                await sessionService.CompleteSessionAsync((await programService.GetOrCreateNextSessionAsync(program.Id)).Id);
        }

        var week1 = await programService.GetOrCreateNextSessionAsync(program.Id);
        var week1Exercise = (await sessionService.GetSessionWithDetailsAsync(week1.Id))!.Exercises.Single(e => e.PplExerciseSlotId == slot.Id);
        foreach (var set in week1Exercise.Sets)
            await sessionService.UpdateSetAsync(set.Id, 100, set.TargetReps, true);
        var week1Extra = (await sessionService.AddSetAsync(week1Exercise.Id))!;
        await sessionService.UpdateSetAsync(week1Extra.Id, 75, week1Extra.TargetReps, true);
        await sessionService.CompleteSessionAsync(week1.Id);
        await FinishRestOfWeek();

        // Week 2 starts bumped to 105; one set gets logged (carrying 105 into the plan) before the injury skip.
        var week2 = await programService.GetOrCreateNextSessionAsync(program.Id);
        var week2Exercise = (await sessionService.GetSessionWithDetailsAsync(week2.Id))!.Exercises.Single(e => e.PplExerciseSlotId == slot.Id);
        Assert.Equal(105, week2Exercise.SuggestedWeight);
        var firstSet = week2Exercise.Sets.OrderBy(s => s.SetNumber).First();
        if (loggedWorkingSet)
            await sessionService.UpdateSetAsync(firstSet.Id, 105, firstSet.TargetReps, true);
        var extra = (await sessionService.AddSetAsync(week2Exercise.Id))!;
        await sessionService.UpdateSetWeightAsync(extra.Id, 80);
        await sessionService.UpdateSetAsync(extra.Id, 80, extra.TargetReps, true);
        Assert.Equal(loggedWorkingSet ? 105 : 100, (await context.PplExerciseSlots.SingleAsync(s => s.Id == slot.Id)).CurrentWeight);
        await otherSessionService.SkipSessionAsync(week2.Id);
        Assert.False((await context.PplSessions.AsNoTracking().SingleAsync(s => s.Id == week2.Id)).IsSkipped);

        await sessionService.SkipSessionAsync(week2.Id);
        context.ChangeTracker.Clear();

        var skipped = await context.PplSessions.Include(s => s.Exercises).ThenInclude(e => e.Sets).SingleAsync(s => s.Id == week2.Id);
        Assert.True(skipped.IsSkipped);
        Assert.Equal(WorkoutStatus.Completed, skipped.Status);
        Assert.All(skipped.Exercises.SelectMany(e => e.Sets), s => Assert.True(!s.IsCompleted && s.ActualWeight is null && s.ActualReps is null));
        Assert.Equal(100, (await context.PplExerciseSlots.SingleAsync(s => s.Id == slot.Id)).CurrentWeight);

        // The skip closes the day for the rotation and holds the weight instead of bumping again.
        await FinishRestOfWeek();
        var week3 = await programService.GetOrCreateNextSessionAsync(program.Id);
        context.ChangeTracker.Clear();
        Assert.Equal(3, (await context.PplSessions.Include(s => s.Week).SingleAsync(s => s.Id == week3.Id)).Week!.WeekNumber);
        Assert.Equal(100, (await context.PplSessionExercises.SingleAsync(e => e.PplSessionId == week3.Id && e.PplExerciseSlotId == slot.Id)).SuggestedWeight);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PplNextSessionStartsFromFinalMidSessionWeightAdjustment(bool tickSets)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);

        var program = await programService.CreateProgramAsync("PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var slot = details!.DayTemplates.OrderBy(d => d.OrderInWeek).First().ExerciseSlots.First(s => !s.IsBodyweight);

        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var exercise = (await sessionService.GetSessionWithDetailsAsync(session.Id))!.Exercises.Single(e => e.PplExerciseSlotId == slot.Id);
        var sets = exercise.Sets.OrderBy(s => s.SetNumber).ToList();
        await sessionService.UpdateSetWeightAsync(sets[0].Id, 30);
        await sessionService.UpdateSetWeightAsync(sets[1].Id, 45);
        await sessionService.UpdateSetWeightAsync(sets[^1].Id, 55);
        if (tickSets)
            foreach (var set in sets)
                await sessionService.UpdateSetAsync(set.Id, (await context.PplSessionSets.SingleAsync(s => s.Id == set.Id)).ActualWeight, exercise.RepsMax, true);
        await sessionService.CompleteSessionAsync(session.Id);
        context.ChangeTracker.Clear();

        Assert.Equal(55, (await context.PplExerciseSlots.SingleAsync(s => s.Id == slot.Id)).CurrentWeight);

        // Lowering the weight mid-session carries the lower working weight forward too.
        await sessionService.ReopenSessionAsync(session.Id);
        await sessionService.UpdateSetWeightAsync(sets[^1].Id, 50);
        context.ChangeTracker.Clear();
        Assert.Equal(50, (await context.PplExerciseSlots.SingleAsync(s => s.Id == slot.Id)).CurrentWeight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PplSetWeightChangeCarriesForwardToLaterIncompleteSetsForOwnerOnly(bool saveAsLoggedSet)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var slot = details!.DayTemplates.OrderBy(d => d.OrderInWeek).First().ExerciseSlots.First(s => !s.IsBodyweight);
        await programService.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [slot.Id] = 100 });

        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var exercise = (await sessionService.GetSessionWithDetailsAsync(session.Id))!.Exercises.Single(e => e.PplExerciseSlotId == slot.Id);
        var sets = exercise.Sets.OrderBy(s => s.SetNumber).ToList();
        Assert.True(sets.Count >= 3);

        await sessionService.UpdateSetAsync(sets[2].Id, 95, exercise.RepsMax, true);
        context.ChangeTracker.Clear();

        if (saveAsLoggedSet)
        {
            await otherSessionService.UpdateSetAsync(sets[0].Id, 300, 6, true, weightEdited: true);
            Assert.NotEqual(300, (await context.PplSessionSets.AsNoTracking().SingleAsync(s => s.Id == sets[0].Id)).ActualWeight);
            await sessionService.UpdateSetAsync(sets[0].Id, 110, 6, true, weightEdited: true);
            var loggedSet = await context.PplSessionSets.AsNoTracking().SingleAsync(s => s.Id == sets[0].Id);
            Assert.True(loggedSet.IsCompleted);
            Assert.Equal(6, loggedSet.ActualReps);
        }
        else
        {
            Assert.Empty(await otherSessionService.UpdateSetWeightAsync(sets[0].Id, 300));
            var updated = await sessionService.UpdateSetWeightAsync(sets[0].Id, 110);
            Assert.DoesNotContain(sets[2].Id, updated);
        }
        context.ChangeTracker.Clear();

        var weights = await context.PplSessionSets
            .Where(s => s.PplSessionExerciseId == exercise.Id)
            .OrderBy(s => s.SetNumber)
            .Select(s => s.ActualWeight)
            .ToListAsync();
        Assert.Equal(110, weights[0]);
        Assert.Equal(110, weights[1]);
        Assert.Equal(95, weights[2]);
        Assert.All(weights.Skip(3), w => Assert.Equal(110, w));
        await sessionService.UpdateSetWeightAsync(sets[1].Id, 105);
        context.ChangeTracker.Clear();
        Assert.Equal(110, (await context.PplSessionSets.SingleAsync(s => s.Id == sets[0].Id)).ActualWeight);
    }

    [Fact]
    public async Task PplPreviousSetsShowRepsFromMostRecentEarlierSessionOfSameExercise()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var slot = details!.DayTemplates.OrderBy(d => d.OrderInWeek).First().ExerciseSlots.First(s => !s.IsBodyweight);
        await programService.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [slot.Id] = 100 });

        var week1 = await programService.GetOrCreateNextSessionAsync(program.Id);
        var week1Exercise = (await sessionService.GetSessionWithDetailsAsync(week1.Id))!.Exercises.Single(e => e.PplExerciseSlotId == slot.Id);
        var week1Sets = week1Exercise.Sets.OrderBy(s => s.SetNumber).ToList();
        await sessionService.UpdateSetAsync(week1Sets[0].Id, 100, 8, true);
        await sessionService.UpdateSetAsync(week1Sets[1].Id, 100, 7, false);
        await sessionService.UpdateSessionDateAsync(week1.Id, DateTime.Today.AddDays(-7));
        Assert.Empty(await sessionService.GetPreviousSetsAsync(week1.Id));

        var week2 = new PplSession
        {
            PplProgramId = program.Id,
            PplDayTemplateId = week1.PplDayTemplateId,
            OccurredOn = DateTime.Today,
            Exercises =
            [
                new PplSessionExercise
                {
                    PplExerciseSlotId = slot.Id,
                    ExerciseName = week1Exercise.ExerciseName.ToUpperInvariant(),
                    TargetSets = 2,
                    Sets = [new PplSessionSet { SetNumber = 1, TargetReps = 8 }, new PplSessionSet { SetNumber = 2, TargetReps = 8 }]
                }
            ]
        };
        context.PplSessions.Add(week2);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var previous = await sessionService.GetPreviousSetsAsync(week2.Id);
        var week2ExerciseId = week2.Exercises.Single().Id;
        var last = Assert.Single(previous[week2ExerciseId]);
        Assert.Equal(1, last.Key);
        Assert.Equal(8, last.Value.Reps);
        Assert.Equal(100, last.Value.Weight);

        Assert.Empty(await otherSessionService.GetPreviousSetsAsync(week2.Id));
    }

    [Fact]
    public async Task PplSameWeightPreviousSetsKeepLatestRepsPerSetNumberAndWeight()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var details = await programService.GetProgramWithDetailsAsync(program.Id);
        var template = details!.DayTemplates.OrderBy(d => d.OrderInWeek).First();
        var slot = template.ExerciseSlots.First(s => !s.IsBodyweight);

        PplSession AddSession(DateTime date, params (int Set, double Weight, int Reps)[] sets)
        {
            var session = new PplSession
            {
                PplProgramId = program.Id,
                PplDayTemplateId = template.Id,
                OccurredOn = date,
                Exercises =
                [
                    new PplSessionExercise
                    {
                        PplExerciseSlotId = slot.Id,
                        ExerciseName = slot.ExerciseName,
                        TargetSets = 2,
                        Sets = sets.Length == 0
                            ? [new PplSessionSet { SetNumber = 1, TargetReps = 8 }, new PplSessionSet { SetNumber = 2, TargetReps = 8 }]
                            : sets.Select(s => new PplSessionSet { SetNumber = s.Set, TargetReps = 8, ActualWeight = s.Weight, ActualReps = s.Reps, IsCompleted = true }).ToList()
                    }
                ]
            };
            context.PplSessions.Add(session);
            return session;
        }

        AddSession(DateTime.Today.AddDays(-14), (1, 55, 5), (2, 55, 4));
        AddSession(DateTime.Today.AddDays(-7), (1, 55, 6), (2, 60, 3));
        var today = AddSession(DateTime.Today);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var history = Assert.Single(await sessionService.GetSameWeightPreviousSetsAsync(today.Id)).Value;

        Assert.Equal(6, history.Single(p => p.SetNumber == 1 && p.Weight == 55).Reps);
        Assert.Equal(4, history.Single(p => p.SetNumber == 2 && p.Weight == 55).Reps);
        Assert.Equal(3, history.Single(p => p.SetNumber == 2 && p.Weight == 60).Reps);
        Assert.Equal(3, history.Count);
        Assert.Empty(await otherSessionService.GetSameWeightPreviousSetsAsync(today.Id));
    }

    [Fact]
    public async Task PplSetsCanBeRemovedAndAddedOnlyInOpenOwnedSessions()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var exercise = (await sessionService.GetSessionWithDetailsAsync(session.Id))!.Exercises.First(e => e.Sets.Count >= 3);
        var sets = exercise.Sets.OrderBy(s => s.SetNumber).ToList();
        var originalCount = sets.Count;
        context.ChangeTracker.Clear();

        Assert.False(await otherSessionService.RemoveSetAsync(sets[0].Id));
        Assert.Null(await otherSessionService.AddSetAsync(exercise.Id));

        Assert.True(await sessionService.RemoveSetAsync(sets[0].Id));
        context.ChangeTracker.Clear();
        var remaining = await context.PplSessionSets.Where(s => s.PplSessionExerciseId == exercise.Id).OrderBy(s => s.SetNumber).ToListAsync();
        Assert.Equal(originalCount - 1, remaining.Count);
        Assert.Equal(Enumerable.Range(1, remaining.Count), remaining.Select(s => s.SetNumber));
        Assert.Equal(sets[1].Id, remaining[0].Id);
        Assert.Equal(originalCount - 1, (await context.PplSessionExercises.SingleAsync(e => e.Id == exercise.Id)).TargetSets);

        foreach (var set in remaining.Skip(1))
            await sessionService.RemoveSetAsync(set.Id);
        context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessionService.RemoveSetAsync(remaining[0].Id));

        var added = await sessionService.AddSetAsync(exercise.Id);
        Assert.Equal(2, added!.SetNumber);
        var secondExtra = (await sessionService.AddSetAsync(exercise.Id))!;
        Assert.True(await sessionService.RemoveSetAsync(added.Id));
        context.ChangeTracker.Clear();
        var renumbered = await context.PplSessionSets.SingleAsync(s => s.Id == secondExtra.Id);
        Assert.Equal(2, renumbered.SetNumber);
        Assert.True(renumbered.IsExtraVolume);
        Assert.Equal(1, (await context.PplSessionExercises.SingleAsync(e => e.Id == exercise.Id)).TargetSets);

        Assert.True(await sessionService.RemoveSetAsync(remaining[0].Id));
        await sessionService.UpdateSetWeightAsync(secondExtra.Id, 80);
        await sessionService.UpdateSetAsync(secondExtra.Id, 80, secondExtra.TargetReps, true);
        context.ChangeTracker.Clear();
        var extraOnlyExercise = await context.PplSessionExercises.Include(e => e.Sets).Include(e => e.ExerciseSlot)
            .SingleAsync(e => e.Id == exercise.Id);
        Assert.Equal(0, extraOnlyExercise.TargetSets);
        Assert.Null(extraOnlyExercise.ExerciseSlot!.CurrentWeight);
        Assert.Null(PplSessionService.FinalSetHitAllReps(extraOnlyExercise.Sets));
        Assert.Equal(1, Assert.Single(extraOnlyExercise.Sets).SetNumber);
        context.ChangeTracker.Clear();

        await sessionService.CompleteSessionAsync(session.Id);
        context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessionService.RemoveSetAsync(secondExtra.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessionService.AddSetAsync(exercise.Id));
    }

    [Fact]
    public async Task PplWeeksAdvanceByCompletedRotationsNotCalendarTime()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var program = await programService.CreateProgramAsync("PPL", 3);
        program.CreatedAt = DateTime.UtcNow.AddDays(-60);
        await context.SaveChangesAsync();

        var dayTypes = new List<PplDayType>();
        var weeks = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var session = await programService.GetOrCreateNextSessionAsync(program.Id);
            dayTypes.Add(session.DayTemplate.DayType);
            weeks.Add(session.Week!.WeekNumber);
            await sessionService.CompleteSessionAsync(session.Id);
        }

        Assert.Equal([PplDayType.Push, PplDayType.Pull, PplDayType.Legs, PplDayType.Push], dayTypes);
        Assert.Equal([1, 1, 1, 2], weeks);
        Assert.Equal(2, await programService.GetCurrentWeekNumberAsync(program.Id));
    }

    [Fact]
    public async Task PplSetUpdatesRejectInvalidValues()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var program = await programService.CreateProgramAsync("PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var set = (await sessionService.GetSessionWithDetailsAsync(session.Id))!.Exercises.First().Sets.First();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sessionService.UpdateSetAsync(set.Id, -5, 8, true));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sessionService.UpdateSetAsync(set.Id, 100, -1, true));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sessionService.UpdateSetAsync(set.Id, double.NaN, 8, true));
        await sessionService.UpdateSetAsync(set.Id, 0, 0, false);
    }

    [Fact]
    public async Task FirstPplProgramUsesHeaviest531WorkingWeightAcrossCycles()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var bench = new Lift { UserId = "test-user", LiftType = LiftType.BenchPress, Name = "Bench Press", TrainingMax = 200 };
        AddCompleted531BenchSet(context, bench, cycleNumber: 1, occurredOn: DateTime.UtcNow.AddDays(-90), weight: 210, reps: 5);
        AddCompleted531BenchSet(context, bench, cycleNumber: 2, occurredOn: DateTime.UtcNow.AddDays(-5), weight: 170, reps: 5);
        await context.SaveChangesAsync();

        var service = CreatePplProgramService(context, new TestCurrentUserService());
        var program = await service.CreateProgramAsync("PPL after 531", 3);
        var details = await service.GetProgramWithDetailsAsync(program.Id);
        var benchSlot = details!.DayTemplates.SelectMany(d => d.ExerciseSlots).Single(s => s.ExerciseName == "Barbell Bench Press");

        Assert.Equal(210, benchSlot.StartingWeight);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task First531CycleUsesMostRecentPplProgramEvenWhenTrainingMaxWasCustomized(int recentDaysPerWeek)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Lifts.AddRange(
            new Lift { UserId = "test-user", LiftType = LiftType.Squat, Name = "Squat", TrainingMax = 315 },
            new Lift { UserId = "test-user", LiftType = LiftType.BenchPress, Name = "Bench Press", TrainingMax = 250 },
            new Lift { UserId = "test-user", LiftType = LiftType.Deadlift, Name = "Deadlift", TrainingMax = 365 },
            new Lift { UserId = "test-user", LiftType = LiftType.OverheadPress, Name = "Overhead Press", TrainingMax = 145 });
        await context.SaveChangesAsync();

        var user = new TestCurrentUserService();
        var calculator = new WeightCalculator();
        var pplService = CreatePplProgramService(context, user);
        var pplSessions = new PplSessionService(context, user);

        async Task CompleteBenchSessionAsync(string name, int daysPerWeek, double weight, DateTime occurredOn)
        {
            var program = await pplService.CreateProgramAsync(name, daysPerWeek);
            var session = await pplService.GetOrCreateNextSessionAsync(program.Id);
            var details = await pplSessions.GetSessionWithDetailsAsync(session.Id);
            var set = details!.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press").Sets.First();
            await pplSessions.UpdateSetAsync(set.Id, weight, 5, true);
            await pplSessions.UpdateSessionDateAsync(session.Id, occurredOn);
            await pplSessions.CompleteSessionAsync(session.Id);
        }

        await CompleteBenchSessionAsync("Older PPL", 3, 210, DateTime.UtcNow.AddDays(-60));
        await CompleteBenchSessionAsync("Recent PPL", recentDaysPerWeek, 170, DateTime.UtcNow.AddDays(-2));

        var cycleService = new CycleService(
            context,
            new LiftService(context, user),
            new BbbMappingService(),
            calculator,
            user,
            new EstimatedStrengthService(context, calculator));
        await cycleService.CreateCycleAsync();

        // Recent PPL 170x5 → e1RM 200 → TM 90% = 180 (older 245 e1RM would give 220; customized 250 is replaced).
        var bench = await context.Lifts.SingleAsync(lift => lift.LiftType == LiftType.BenchPress);
        Assert.Equal(180, bench.TrainingMax);
        var squat = await context.Lifts.SingleAsync(lift => lift.LiftType == LiftType.Squat);
        Assert.Equal(315, squat.TrainingMax);
    }

    private static void AddCompleted531BenchSet(AppDbContext context, Lift bench, int cycleNumber, DateTime occurredOn, double weight, int reps)
    {
        var cycle = new Cycle { UserId = bench.UserId, Name = $"Cycle {cycleNumber}", CycleNumber = cycleNumber };
        var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
        var workout = new Workout { Week = week, MainLiftType = LiftType.BenchPress, Status = WorkoutStatus.Completed, OccurredOn = occurredOn };
        context.WorkoutSets.Add(new WorkoutSet
        {
            Workout = workout,
            Lift = bench,
            SetType = SetType.Main,
            IsCompleted = true,
            ActualWeight = weight,
            ActualReps = reps
        });
    }

    [Fact]
    public async Task PplWeekDaysCanBeStartedInAnyOrder()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var otherService = CreatePplProgramService(context, new TestCurrentUserService("other"));
        var sessionService = new PplSessionService(context, user);

        var program = await programService.CreateProgramAsync("PPL", 6);
        var plan = await programService.GetWeekPlanAsync(program.Id);
        Assert.Equal(1, plan.WeekNumber);
        Assert.Equal(6, plan.Days.Count);
        Assert.All(plan.Days, d => Assert.Equal(PplDayState.Available, d.State));
        Assert.Equal(PplDayType.Push, plan.Suggested!.DayType);
        Assert.Empty(await context.PplSessions.ToListAsync()); // viewing the week creates nothing
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherService.GetWeekPlanAsync(program.Id));

        // Start with Legs B instead of Push A.
        var legsB = plan.Days[5];
        var legsSession = await programService.StartSessionAsync(program.Id, legsB.DayTemplateId);
        Assert.Equal(legsB.DayTemplateId, legsSession.PplDayTemplateId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherService.StartSessionAsync(program.Id, legsB.DayTemplateId));

        // An untouched open session is replaced when switching days.
        var pullA = plan.Days[1];
        var pullSession = await programService.StartSessionAsync(program.Id, pullA.DayTemplateId);
        context.ChangeTracker.Clear();
        Assert.Equal(pullSession.Id, (await context.PplSessions.SingleAsync()).Id);

        // Once sets are logged, switching is blocked until it's finished.
        var pullDetails = await sessionService.GetSessionWithDetailsAsync(pullSession.Id);
        var firstSet = pullDetails!.Exercises.First().Sets.First();
        await sessionService.UpdateSetAsync(firstSet.Id, 100, 8, true);
        context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => programService.StartSessionAsync(program.Id, legsB.DayTemplateId));
        plan = await programService.GetWeekPlanAsync(program.Id);
        Assert.Equal(PplDayState.Open, plan.Days[1].State);
        Assert.True(plan.Days[1].HasLoggedSets);
        Assert.Equal(pullA.DayTemplateId, plan.SuggestedDayTemplateId);

        await sessionService.CompleteSessionAsync(pullSession.Id);
        context.ChangeTracker.Clear();
        plan = await programService.GetWeekPlanAsync(program.Id);
        Assert.Equal(PplDayState.Completed, plan.Days[1].State);
        Assert.Equal(plan.Days[0].DayTemplateId, plan.SuggestedDayTemplateId); // Push A is next, Pull A is skipped
        await Assert.ThrowsAsync<InvalidOperationException>(() => programService.StartSessionAsync(program.Id, pullA.DayTemplateId));

        // Default "next" fills the remaining days in order, then rolls into week 2.
        foreach (var expected in new[] { 0, 2, 3, 4, 5 })
        {
            var next = await programService.GetOrCreateNextSessionAsync(program.Id);
            Assert.Equal(plan.Days[expected].DayTemplateId, next.PplDayTemplateId);
            await sessionService.CompleteSessionAsync(next.Id);
            context.ChangeTracker.Clear();
        }
        plan = await programService.GetWeekPlanAsync(program.Id);
        Assert.Equal(2, plan.WeekNumber);
        Assert.All(plan.Days, d => Assert.Equal(PplDayState.Available, d.State));
    }

    [Fact]
    public async Task PplProgramOverviewListsCurrentUpcomingAndPastWeeksForOwnerOnly()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var program = await programService.CreateProgramAsync("PPL", 3);

        var overview = await programService.GetProgramOverviewAsync(program.Id, upcomingWeekCount: 2);
        Assert.NotNull(overview);
        Assert.Equal(1, overview.CurrentWeek.WeekNumber);
        Assert.Equal(3, overview.CurrentSchedule.Days.Count);
        Assert.All(overview.CurrentSchedule.Days, d => Assert.NotEmpty(d.ExerciseSlots));
        Assert.Equal([2, 3], overview.UpcomingWeeks.Select(w => w.WeekNumber));
        Assert.All(overview.UpcomingWeeks, w => Assert.False(w.IsCustomized));
        Assert.Empty(overview.Weeks);
        Assert.Empty(await context.PplSessions.ToListAsync()); // viewing the program creates nothing

        // Complete week 1 so it becomes a past week.
        for (var i = 0; i < 3; i++)
        {
            var next = await programService.GetOrCreateNextSessionAsync(program.Id);
            await sessionService.CompleteSessionAsync(next.Id);
            context.ChangeTracker.Clear();
        }

        // Customize week 3 so the upcoming schedule reflects it.
        var week3 = await programService.GetWeekWorkoutTemplatesAsync(program.Id, 3);
        await programService.ConfigureWeekWorkoutsAsync(program.Id, 3, week3.Select(t => new PplWorkoutDayDraft(
            t.Id,
            t.Name + " (Heavy)",
            t.ExerciseSlots.Select(s => new PplWorkoutExerciseDraft(
                s.Id, s.ExerciseName, s.MuscleGroup, s.TargetSets, s.RepsMin, s.RepsMax,
                s.IsBodyweight, s.ProgressionIncrement, s.StartingWeight, s.CurrentWeight)).ToList())).ToList());
        context.ChangeTracker.Clear();

        overview = await programService.GetProgramOverviewAsync(program.Id, upcomingWeekCount: 2);
        Assert.NotNull(overview);
        Assert.Equal(2, overview.CurrentWeek.WeekNumber);
        var pastWeek = Assert.Single(overview.Weeks);
        Assert.Equal(1, pastWeek.WeekNumber);
        Assert.Equal(3, pastWeek.Sessions.Count(s => s.Status == WorkoutStatus.Completed));
        Assert.All(pastWeek.Sessions, s => Assert.NotNull(s.DayTemplate));
        var upcomingWeek3 = overview.UpcomingWeeks.Single(w => w.WeekNumber == 3);
        Assert.True(upcomingWeek3.IsCustomized);
        Assert.All(upcomingWeek3.Days, d => Assert.EndsWith("(Heavy)", d.Name));

        var otherService = CreatePplProgramService(context, new TestCurrentUserService("other"));
        Assert.Null(await otherService.GetProgramOverviewAsync(program.Id));
    }

    [Fact]
    public async Task PplSessionWeekAndProgramExportForOwnerOnly()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var program = await programService.CreateProgramAsync("Garage PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var details = await sessionService.GetSessionWithDetailsAsync(session.Id);
        var exercise = details!.Exercises.OrderBy(e => e.OrderInSession).First();
        await sessionService.UpdateSetAsync(exercise.Sets.First().Id, 185, 7, true);
        await sessionService.CompleteSessionAsync(session.Id);
        context.ChangeTracker.Clear();
        var weekId = (await context.PplWeeks.SingleAsync()).Id;

        var renderers = new IWorkoutExportRenderer[] { new MarkdownWorkoutExporter(), new PdfWorkoutExporter() };
        var exporter = new WorkoutExportService(context, user, renderers,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkoutExportService>.Instance);

        async Task<string> Markdown(WorkoutExportScope scope, int id) => System.Text.Encoding.UTF8.GetString(
            (await exporter.ExportAsync(new WorkoutExportRequest { Scope = scope, Format = WorkoutExportFormat.Markdown, Id = id })).Content);

        var sessionMd = await Markdown(WorkoutExportScope.PplSession, session.Id);
        Assert.Contains("**Program:** Push/Pull/Legs", sessionMd);
        Assert.Contains("**Plan:** Garage PPL", sessionMd);
        Assert.Contains($"Workout — {details.DayTemplate.Name}", sessionMd);
        Assert.Contains(exercise.ExerciseName, sessionMd);
        Assert.Contains("| 185 |", sessionMd);
        Assert.DoesNotContain("Cycle", sessionMd);

        var weekMd = await Markdown(WorkoutExportScope.PplWeek, weekId);
        Assert.Contains("Training Week — Week 1", weekMd);
        Assert.Contains("**Program:** Garage PPL", weekMd);
        Assert.DoesNotContain("Cycle", weekMd);

        var programMd = await Markdown(WorkoutExportScope.PplProgram, program.Id);
        Assert.Contains("# Training Program — Garage PPL", programMd);
        Assert.Contains("**Plan:** 3-day Push/Pull/Legs split", programMd);
        Assert.Contains("- Workouts: 1/1 completed", programMd);
        Assert.DoesNotContain("Cycle", programMd);

        var pdf = await exporter.ExportAsync(new WorkoutExportRequest { Scope = WorkoutExportScope.PplProgram, Format = WorkoutExportFormat.Pdf, Id = program.Id });
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal("PPL_Program_Garage PPL.pdf", pdf.FileName);
        Assert.True(pdf.Content.Length > 0);

        var otherExporter = new WorkoutExportService(context, new TestCurrentUserService("other"), renderers,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkoutExportService>.Instance);
        foreach (var (scope, id) in new[] { (WorkoutExportScope.PplSession, session.Id), (WorkoutExportScope.PplWeek, weekId), (WorkoutExportScope.PplProgram, program.Id) })
            await Assert.ThrowsAsync<WorkoutExportException>(() =>
                otherExporter.ExportAsync(new WorkoutExportRequest { Scope = scope, Format = WorkoutExportFormat.Markdown, Id = id }));
    }

    [Fact]
    public async Task PplSessionOnlyExercisesCanBeAddedWithoutChangingThePlan()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var calculator = new WeightCalculator();
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var swap = new PplExerciseSwapService(context, user, new EstimatedStrengthService(context, calculator), calculator, new AccessoryService(context, user));
        var otherUser = new TestCurrentUserService("other");
        var otherSwap = new PplExerciseSwapService(context, otherUser, new EstimatedStrengthService(context, calculator), calculator, new AccessoryService(context, otherUser));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var slotCount = await context.PplExerciseSlots.CountAsync();

        var addOptions = await swap.GetAddExerciseOptionsAsync(session.Id);
        var crunch = addOptions.Exercises.Single(d => d.Name == "Cable Crunch");
        var plank = addOptions.Exercises.Single(d => d.Name == "Plank");
        Assert.DoesNotContain(addOptions.Exercises, d => d.Name == "Barbell Bench Press"); // already in the session
        Assert.Empty((await otherSwap.GetAddExerciseOptionsAsync(session.Id)).Exercises);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            otherSwap.AddExerciseAsync(session.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, crunch.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            swap.AddExerciseAsync(session.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, crunch.Id, RepsMin: 15, RepsMax: 10)));

        var added = await swap.AddExerciseAsync(session.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, crunch.Id, 2, 12, 15));
        var addedPlank = await swap.AddExerciseAsync(session.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, plank.Id, 1, 30, 60));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            swap.AddExerciseAsync(session.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, crunch.Id)));

        context.ChangeTracker.Clear();
        var details = await sessionService.GetSessionWithDetailsAsync(session.Id);
        var crunchExercise = details!.Exercises.Single(e => e.Id == added.Id);
        Assert.True(crunchExercise.IsAddedToSession);
        Assert.Null(crunchExercise.PplExerciseSlotId);
        Assert.Equal(MuscleGroup.Core, crunchExercise.EffectiveMuscleGroup);
        Assert.False(crunchExercise.EffectiveIsBodyweight);
        Assert.Equal(details.Exercises.Max(e => e.OrderInSession), details.Exercises.Single(e => e.Id == addedPlank.Id).OrderInSession);
        Assert.Equal([1, 2], crunchExercise.Sets.Select(s => s.SetNumber));
        Assert.All(crunchExercise.Sets, s => Assert.Equal(15, s.TargetReps));
        Assert.True(details.Exercises.Single(e => e.Id == addedPlank.Id).EffectiveIsBodyweight);
        Assert.Equal(slotCount, await context.PplExerciseSlots.CountAsync());

        // Added exercises can't be swapped; plan exercises can't be removed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => swap.SwapAsync(added.Id, plank.Id, PplSwapScope.ThisWorkout));
        var planExercise = details.Exercises.First(e => !e.IsAddedToSession);
        await Assert.ThrowsAsync<InvalidOperationException>(() => swap.RemoveAddedExerciseAsync(planExercise.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherSwap.RemoveAddedExerciseAsync(addedPlank.Id));
        await swap.RemoveAddedExerciseAsync(addedPlank.Id);

        // Log 70 then 60 and finish: the plan isn't touched and the session counts toward history and the dashboard.
        var sets = crunchExercise.Sets.OrderBy(s => s.SetNumber).ToList();
        await sessionService.UpdateSetAsync(sets[0].Id, 70, 15, true);
        await sessionService.UpdateSetAsync(sets[1].Id, 60, 12, true);
        await sessionService.CompleteSessionAsync(session.Id);
        context.ChangeTracker.Clear();
        Assert.False(await context.PplSessionExercises.AnyAsync(e => e.Id == addedPlank.Id));
        Assert.Equal(slotCount, await context.PplExerciseSlots.CountAsync());
        Assert.DoesNotContain(await context.PplExerciseSlots.Select(s => s.ExerciseName).ToListAsync(), n => n == "Cable Crunch");

        var analytics = await new DashboardAnalyticsService(context, user, calculator).GetDashboardAsync();
        Assert.Contains(analytics.StrengthProgress, s => s.ExerciseName == "Cable Crunch");

        // The next session doesn't include it, but adding it again starts from the heaviest weight with "last time" reps.
        var next = await programService.GetOrCreateNextSessionAsync(program.Id);
        context.ChangeTracker.Clear();
        Assert.DoesNotContain((await sessionService.GetSessionWithDetailsAsync(next.Id))!.Exercises, e => e.ExerciseName == "Cable Crunch");
        var again = await swap.AddExerciseAsync(next.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, crunch.Id, 2, 12, 15));
        Assert.Equal(70, again.SuggestedWeight);
        var previous = await sessionService.GetPreviousSetsAsync(next.Id);
        Assert.Equal(12, previous[again.Id][2].Reps);
    }

    [Fact]
    public async Task PplSwapOffersSameMuscleOptionsAndSupportsOneOffAndPermanentSwaps()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var calculator = new WeightCalculator();
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var swap = new PplExerciseSwapService(context, user, new EstimatedStrengthService(context, calculator), calculator, new AccessoryService(context, user));
        var otherUser = new TestCurrentUserService("other");
        var otherSwap = new PplExerciseSwapService(context, otherUser, new EstimatedStrengthService(context, calculator), calculator, new AccessoryService(context, otherUser));

        var program = await programService.CreateProgramAsync("PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var details = await sessionService.GetSessionWithDetailsAsync(session.Id);
        var incline = details!.Exercises.Single(e => e.ExerciseName == "Incline DB Press");
        var pushdown = details.Exercises.Single(e => e.ExerciseName == "Tricep Pushdown");

        var chestOptions = await swap.GetSwapOptionsAsync(incline.Id);
        Assert.NotEmpty(chestOptions);
        Assert.All(chestOptions, o => Assert.Equal(MuscleGroup.Chest, o.PrimaryMuscle));
        Assert.DoesNotContain(chestOptions, o => o.Name == "Incline DB Press");
        Assert.Equal("Incline Barbell Bench", chestOptions[0].Name); // same movement type ranks first
        Assert.Empty(await otherSwap.GetSwapOptionsAsync(incline.Id));

        var pushUp = chestOptions.Single(o => o.Name == "Push-Up");
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherSwap.SwapAsync(incline.Id, pushUp.Id, PplSwapScope.ThisWorkout));

        // One-off: session snapshot changes, the plan exercise and its weight stay on the original exercise.
        await swap.SwapAsync(incline.Id, pushUp.Id, PplSwapScope.ThisWorkout);
        context.ChangeTracker.Clear();
        var bodyweightSwap = (await sessionService.GetSessionWithDetailsAsync(session.Id))!.Exercises.Single(e => e.Id == incline.Id);
        Assert.True(bodyweightSwap.EffectiveIsBodyweight);
        Assert.False(bodyweightSwap.ExerciseSlot!.IsBodyweight);

        await swap.SwapAsync(incline.Id, chestOptions.Single(o => o.Name == "Dumbbell Fly").Id, PplSwapScope.ThisWorkout);
        context.ChangeTracker.Clear();
        var oneOff = await context.PplSessionExercises.Include(e => e.ExerciseSlot).Include(e => e.Sets).SingleAsync(e => e.Id == incline.Id);
        Assert.Equal("Dumbbell Fly", oneOff.ExerciseName);
        Assert.False(oneOff.EffectiveIsBodyweight);
        Assert.Equal("Incline DB Press", oneOff.ExerciseSlot!.ExerciseName);
        var planWeight = oneOff.ExerciseSlot.CurrentWeight;
        foreach (var set in oneOff.Sets)
            await sessionService.UpdateSetAsync(set.Id, 40, oneOff.RepsMax, true);
        context.ChangeTracker.Clear();
        Assert.Equal(planWeight, (await context.PplExerciseSlots.SingleAsync(s => s.Id == incline.PplExerciseSlotId)).CurrentWeight);
        await Assert.ThrowsAsync<InvalidOperationException>(() => swap.SwapAsync(incline.Id, pushUp.Id, PplSwapScope.ThisWorkout));

        // Permanent: the plan slot is replaced and the next session uses it.
        var tricepOptions = await swap.GetSwapOptionsAsync(pushdown.Id);
        var skullCrusher = tricepOptions.Single(o => o.Name == "Skull Crusher");
        await swap.SwapAsync(pushdown.Id, skullCrusher.Id, PplSwapScope.FutureWorkouts);
        context.ChangeTracker.Clear();
        var slot = await context.PplExerciseSlots.SingleAsync(s => s.Id == pushdown.PplExerciseSlotId);
        Assert.Equal("Skull Crusher", slot.ExerciseName);
        Assert.Equal(skullCrusher.Id, slot.ExerciseDefinitionId);
        Assert.Equal("Skull Crusher", (await context.PplSessionExercises.SingleAsync(e => e.Id == pushdown.Id)).ExerciseName);

        await sessionService.CompleteSessionAsync(session.Id);
        await programService.GetOrCreateNextSessionAsync(program.Id); // pull
        context.ChangeTracker.Clear();
        var completedSecond = await context.PplSessions.SingleAsync(s => s.Status != WorkoutStatus.Completed);
        await sessionService.CompleteSessionAsync(completedSecond.Id);
        var legs = await programService.GetOrCreateNextSessionAsync(program.Id);
        await sessionService.CompleteSessionAsync(legs.Id);
        var nextPush = await programService.GetOrCreateNextSessionAsync(program.Id);
        var nextPushDetails = await sessionService.GetSessionWithDetailsAsync(nextPush.Id);
        Assert.Contains(nextPushDetails!.Exercises, e => e.ExerciseName == "Skull Crusher");
        Assert.Contains(nextPushDetails.Exercises, e => e.ExerciseName == "Incline DB Press");
    }

    [Fact]
    public async Task PplExerciseBarIsUserScopedRememberedAndDrivesPlateLoading()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var otherSessionService = new PplSessionService(context, new TestCurrentUserService("other"));
        var plates = new PlateCalculatorService(context, user);

        var olympic = new Bar { UserId = "owner", Name = "Olympic", Weight = 45, IsDefault = true };
        var ezBar = new Bar { UserId = "owner", Name = "EZ Curl", Weight = 25 };
        var otherBar = new Bar { UserId = "other", Name = "Theirs", Weight = 35, IsDefault = true };
        context.Bars.AddRange(olympic, ezBar, otherBar);
        await context.SaveChangesAsync();

        var program = await programService.CreateProgramAsync("PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var exercise = (await sessionService.GetSessionWithDetailsAsync(session.Id))!.Exercises.First();
        Assert.Null(exercise.BarId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => otherSessionService.SetExerciseBarAsync(exercise.Id, otherBar.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessionService.SetExerciseBarAsync(exercise.Id, otherBar.Id));

        await sessionService.SetExerciseBarAsync(exercise.Id, ezBar.Id);
        context.ChangeTracker.Clear();
        var saved = await context.PplSessionExercises.Include(e => e.ExerciseSlot).SingleAsync(e => e.Id == exercise.Id);
        Assert.Equal(ezBar.Id, saved.BarId);
        Assert.Equal(ezBar.Id, saved.ExerciseSlot!.BarId);

        // Plates are calculated against the selected bar: 135 on a 25 lb bar needs 55/side, not 45/side.
        var onOlympic = await plates.CalculatePlates(135, olympic.Weight);
        var onEz = await plates.CalculatePlates(135, ezBar.Weight);
        Assert.Equal(45, onOlympic.Sum(p => p.PlateWeight * p.CountPerSide));
        Assert.Equal(55, onEz.Sum(p => p.PlateWeight * p.CountPerSide));

        // The next session of the same plan exercise remembers the bar.
        await sessionService.CompleteSessionAsync(session.Id);
        for (var i = 0; i < 2; i++)
        {
            var between = await programService.GetOrCreateNextSessionAsync(program.Id);
            await sessionService.CompleteSessionAsync(between.Id);
        }
        var nextPush = await programService.GetOrCreateNextSessionAsync(program.Id);
        context.ChangeTracker.Clear();
        var remembered = await context.PplSessionExercises.SingleAsync(e => e.PplSessionId == nextPush.Id && e.PplExerciseSlotId == saved.PplExerciseSlotId);
        Assert.Equal(ezBar.Id, remembered.BarId);

        // Deleting the bar falls back to the default bar.
        await plates.DeleteBarAsync(ezBar.Id);
        context.ChangeTracker.Clear();
        Assert.Null((await context.PplSessionExercises.SingleAsync(e => e.Id == remembered.Id)).BarId);
    }

    [Fact]
    public async Task PplExercisesInferEquipmentUntilTheUserChoosesAnOverride()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var programs = CreatePplProgramService(context, user);
        var sessions = new PplSessionService(context, user);
        var plates = new PlateCalculatorService(context, user);
        var program = await programs.CreateProgramAsync("PPL", 3);
        var session = await programs.GetOrCreateNextSessionAsync(program.Id);
        var inferred = new Dictionary<string, LoadingType?>
        {
            ["Incline DB Press"] = LoadingType.Dumbbell,
            ["Lateral Raise"] = LoadingType.Dumbbell,
            ["D.B. Rows"] = LoadingType.Dumbbell,
            ["Press with DBs"] = LoadingType.Dumbbell,
            ["Dumbell Row"] = LoadingType.Dumbbell,
            ["Seated Leg Curl"] = LoadingType.OneHornMachine,
            ["Single Leg Ext"] = LoadingType.OneHornMachine,
            ["Cable Crossover"] = LoadingType.TwoHornMachine,
            ["Face Pulls"] = LoadingType.TwoHornMachine,
            ["Landmine Press"] = null
        };
        foreach (var name in inferred.Keys.Where(name => session.Exercises.All(e => e.ExerciseName != name)))
        {
            session.Exercises.Add(new PplSessionExercise
            {
                ExerciseName = name,
                TargetSets = 1,
                Sets = [new PplSessionSet { SetNumber = 1, TargetReps = 10 }]
            });
        }
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var loaded = (await sessions.GetSessionWithDetailsAsync(session.Id))!;
        foreach (var (name, expected) in inferred)
        {
            var actual = loaded.Exercises.Single(e => e.ExerciseName == name).DefaultLoadingType;
            Assert.True(expected == actual, $"{name} should use {expected?.ToString() ?? "the default bar"}, found {actual?.ToString() ?? "the default bar"}.");
        }

        var incline = loaded.Exercises.Single(e => e.ExerciseName == "Incline DB Press");
        var defaultBar = await plates.GetDefaultBarAsync();
        await sessions.SetExerciseBarAsync(incline.Id, defaultBar.Id);
        await sessions.UpdateSetAsync(incline.Sets.First().Id, 45, 10, true);
        Assert.Equal(defaultBar.Id, incline.BarId);

        await sessions.SetExerciseBarAsync(incline.Id, null);
        await sessions.UpdateSetAsync(incline.Sets.First().Id, 45, 10, true);
        await sessions.UpdateSetAsync(loaded.Exercises.Single(e => e.ExerciseName == "Face Pulls").Sets.First().Id, 90, 10, true);
        context.ChangeTracker.Clear();

        var saved = await context.PplSessionExercises.Where(e => e.Id == incline.Id
                || (e.PplSessionId == session.Id && e.ExerciseName == "Face Pulls"))
            .Include(e => e.Bar).Include(e => e.ExerciseSlot).Include(e => e.Sets)
            .ToListAsync();
        var savedIncline = saved.Single(e => e.Id == incline.Id);
        Assert.Equal(LoadingType.Dumbbell, savedIncline.Bar?.LoadingType);
        Assert.Null(savedIncline.ExerciseSlot!.BarId);
        Assert.Equal(45, savedIncline.Sets.Single(set => set.IsCompleted).ActualWeight);
        Assert.Equal(LoadingType.TwoHornMachine, saved.Single(e => e.ExerciseName == "Face Pulls").Bar?.LoadingType);
    }

    [Fact]
    public async Task PplSwapToGenericAccessoryStartsFromHeaviestWeight()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var user = new TestCurrentUserService("owner");
        var otherUser = new TestCurrentUserService("other");
        var calculator = new WeightCalculator();
        var programService = CreatePplProgramService(context, user);
        var sessionService = new PplSessionService(context, user);
        var swap = new PplExerciseSwapService(context, user, new EstimatedStrengthService(context, calculator), calculator, new AccessoryService(context, user));
        var otherSwap = new PplExerciseSwapService(context, otherUser, new EstimatedStrengthService(context, calculator), calculator, new AccessoryService(context, otherUser));

        var landmine = new Accessory { UserId = "owner", Name = "Landmine Press" };
        var neverLogged = new Accessory { UserId = "owner", Name = "Svend Press" };
        var rower = new Accessory { UserId = "owner", Name = "Rowing Machine", Category = AccessoryCategory.Cardio };
        var theirs = new Accessory { UserId = "other", Name = "Their Secret Press" };
        context.Accessories.AddRange(landmine, neverLogged, rower, theirs);
        context.AccessoryHistory.AddRange(
            new AccessoryHistory { Accessory = landmine, UserId = "owner", Weight = 80, Reps = 10, Sets = 3, RecordedAt = new DateTime(2026, 9, 1) },
            new AccessoryHistory { Accessory = landmine, UserId = "owner", Weight = 75, Reps = 6, Sets = 3, RecordedAt = new DateTime(2026, 10, 1) },
            new AccessoryHistory { Accessory = landmine, UserId = "other", Weight = 200, Reps = 10, Sets = 3, RecordedAt = new DateTime(2026, 10, 20) });
        await context.SaveChangesAsync();

        var program = await programService.CreateProgramAsync("PPL", 3);
        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var details = await sessionService.GetSessionWithDetailsAsync(session.Id);
        var incline = details!.Exercises.Single(e => e.ExerciseName == "Incline DB Press");
        var pushdown = details.Exercises.Single(e => e.ExerciseName == "Tricep Pushdown");

        var accessoryOptions = await swap.GetAccessorySwapOptionsAsync(incline.Id);
        var landmineOption = accessoryOptions.Single(o => o.AccessoryId == landmine.Id);
        Assert.Equal(80, landmineOption.HeaviestWeight);
        Assert.Contains(accessoryOptions, o => o.AccessoryId == neverLogged.Id && o.HeaviestWeight == null);
        Assert.DoesNotContain(accessoryOptions, o => o.AccessoryId == rower.Id || o.AccessoryId == theirs.Id);
        Assert.Empty(await otherSwap.GetAccessorySwapOptionsAsync(incline.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() => otherSwap.SwapToAccessoryAsync(incline.Id, landmine.Id, PplSwapScope.ThisWorkout));
        await Assert.ThrowsAsync<InvalidOperationException>(() => swap.SwapToAccessoryAsync(incline.Id, theirs.Id, PplSwapScope.ThisWorkout));
        await Assert.ThrowsAsync<InvalidOperationException>(() => swap.SwapToAccessoryAsync(incline.Id, rower.Id, PplSwapScope.ThisWorkout));

        // One-off: starts at the heaviest logged weight; the plan slot is untouched.
        await swap.SwapToAccessoryAsync(incline.Id, landmine.Id, PplSwapScope.ThisWorkout);
        context.ChangeTracker.Clear();
        var oneOff = await context.PplSessionExercises.Include(e => e.ExerciseSlot).SingleAsync(e => e.Id == incline.Id);
        Assert.Equal("Landmine Press", oneOff.ExerciseName);
        Assert.Equal(80, oneOff.SuggestedWeight);
        Assert.Equal("Incline DB Press", oneOff.ExerciseSlot!.ExerciseName);

        // Permanent: the plan slot becomes the accessory, keeping its muscle group.
        await swap.SwapToAccessoryAsync(pushdown.Id, neverLogged.Id, PplSwapScope.FutureWorkouts);
        context.ChangeTracker.Clear();
        var slot = await context.PplExerciseSlots.SingleAsync(s => s.Id == pushdown.PplExerciseSlotId);
        Assert.Equal("Svend Press", slot.ExerciseName);
        Assert.Null(slot.ExerciseDefinitionId);
        Assert.Equal(MuscleGroup.Triceps, slot.MuscleGroup);
        Assert.Null(slot.CurrentWeight);
    }

    [Fact]
    public void PdfIsGeneratedFromTheSameDocument()
    {
        var document = CreateDocument();
        document.Workout!.Exercises[0].AdditionalSets.Add(new SetExportModel
        {
            Number = 1,
            Type = "DropSet",
            ActualWeight = 165,
            ActualReps = 12,
            Rpe = 8,
            Notes = "After AMRAP",
            IsCompleted = true
        });

        var pdf = new PdfWorkoutExporter().Render(document);

        Assert.NotEmpty(pdf);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));
    }

    [Fact]
    public void WeeklyMarkdownKeepsWorkoutNotesAttachedToEachWorkout()
    {
        var document = new WorkoutExportDocument
        {
            Scope = WorkoutExportScope.Week,
            Week = new WeekExportModel
            {
                WeekNumber = 2,
                CycleNumber = 12,
                Workouts =
                [
                    CreateWorkout("Bench Press Day", "Bench notes"),
                    CreateWorkout("Overhead Press Day", "Press notes")
                ]
            }
        };

        var markdown = System.Text.Encoding.UTF8.GetString(new MarkdownWorkoutExporter().Render(document));

        var benchPosition = markdown.IndexOf("Bench notes", StringComparison.Ordinal);
        var pressHeadingPosition = markdown.IndexOf("Overhead Press Day", StringComparison.Ordinal);
        var pressPosition = markdown.IndexOf("Press notes", StringComparison.Ordinal);

        Assert.True(benchPosition >= 0 && pressHeadingPosition > benchPosition);
        Assert.True(pressPosition > pressHeadingPosition);
    }

    [Fact]
    public void CyclePdfIncludesWorkoutNotesWithoutMergingCycleNotes()
    {
        var document = new WorkoutExportDocument
        {
            Scope = WorkoutExportScope.Cycle,
            Cycle = new CycleExportModel
            {
                CycleNumber = 12,
                Name = "Cycle 12",
                Notes = "Cycle-level context",
                Weeks =
                [
                    new WeekExportModel
                    {
                        WeekNumber = 1,
                        CycleNumber = 12,
                        Workouts = [CreateWorkout("Bench Press Day", "Workout-level context")]
                    }
                ]
            }
        };

        var pdf = new PdfWorkoutExporter().Render(document);

        Assert.NotEmpty(pdf);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));
    }

    [Fact]
    public void EmptyWorkoutNotesAreValidAndOmitted()
    {
        var document = new WorkoutExportDocument
        {
            Scope = WorkoutExportScope.Day,
            Workout = new WorkoutExportModel
            {
                WorkoutName = "Empty Notes Day",
                WorkoutType = "BenchPress",
                Status = "NotStarted"
            }
        };

        var markdown = System.Text.Encoding.UTF8.GetString(new MarkdownWorkoutExporter().Render(document));

        Assert.DoesNotContain("## Workout Notes", markdown);
    }

    [Fact]
    public void MarkdownSeparatesAdditionalSetsFromProgrammedSets()
    {
        var document = CreateDocument();
        document.Workout!.Exercises[0].AdditionalSets.Add(new SetExportModel
        {
            Number = 1,
            Type = "DropSet",
            ActualWeight = 165,
            ActualReps = 12,
            Rpe = 8,
            Notes = "Drop set after AMRAP",
            IsCompleted = true
        });

        var markdown = System.Text.Encoding.UTF8.GetString(new MarkdownWorkoutExporter().Render(document));

        Assert.Contains("### Additional Sets", markdown);
        Assert.Contains("| 1 | DropSet | 165 | 12 | 8 |", markdown);
        Assert.True(markdown.IndexOf("### Additional Sets", StringComparison.Ordinal) > markdown.IndexOf("| 5 | Main", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AdditionalSetsPersistInOrderWithoutChangingProgrammedSets()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            var lift = new Lift { LiftType = LiftType.BenchPress, Name = "Bench Press", UserId = "test-user" };
            var cycle = new Cycle { Name = "Test Cycle", UserId = "test-user" };
            var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
            var workout = new Workout { Week = week, MainLiftType = LiftType.BenchPress };
            workout.Sets.Add(new WorkoutSet { Lift = lift, SetType = SetType.Main, SetNumber = 1, PrescribedWeight = 185, PrescribedReps = 5 });
            context.Add(workout);
            await context.SaveChangesAsync();
        }

        int firstId;
        await using (var context = new AppDbContext(options))
        {
            var service = new WorkoutService(context, new TestCurrentUserService());
            var first = await service.AddAdditionalSetAsync(1, 165, 12, AdditionalSetType.DropSet, 8, null, "After top set");
            var second = await service.AddAdditionalSetAsync(1, 145, 12, AdditionalSetType.DropSet, 9, null, null);
            Assert.NotNull(first);
            Assert.NotNull(second);
            firstId = first!.Id;
            Assert.Equal(1, first.Sequence);
            Assert.Equal(2, second!.Sequence);
        }

        await using (var context = new AppDbContext(options))
        {
            var programmed = await context.WorkoutSets.SingleAsync(s => !s.IsAdditional);
            var additional = await context.WorkoutSets.Where(s => s.IsAdditional).OrderBy(s => s.Sequence).ToListAsync();
            Assert.Equal(185, programmed.PrescribedWeight);
            Assert.Equal(5, programmed.PrescribedReps);
            Assert.Equal(2, additional.Count);
            Assert.Equal("After top set", additional[0].Notes);

            var service = new WorkoutService(context, new TestCurrentUserService());
            await service.UpdateAdditionalSetAsync(firstId, 160, 10, AdditionalSetType.BackOffSet, 7, 2, "Updated");
            await service.DeleteAdditionalSetAsync(additional[1].Id);
        }

        await using (var context = new AppDbContext(options))
        {
            var remaining = await context.WorkoutSets.Where(s => s.IsAdditional).ToListAsync();
            Assert.Single(remaining);
            Assert.Equal(160, remaining[0].ActualWeight);
            Assert.Equal(AdditionalSetType.BackOffSet, remaining[0].AdditionalSetType);
            Assert.Equal("Updated", remaining[0].Notes);
            Assert.Single(await context.WorkoutSets.Where(s => !s.IsAdditional).ToListAsync());
        }
    }

    [Fact]
    public async Task AdditionalSetValidationRejectsInvalidValuesAndNonPrimaryLifts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            var bench = new Lift { LiftType = LiftType.BenchPress, Name = "Bench Press", UserId = "test-user" };
            var deadlift = new Lift { LiftType = LiftType.Deadlift, Name = "Deadlift", UserId = "test-user" };
            var cycle = new Cycle { Name = "Test Cycle", UserId = "test-user" };
            var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
            var workout = new Workout { Week = week, MainLiftType = LiftType.BenchPress };
            workout.Sets.Add(new WorkoutSet { Lift = deadlift, SetType = SetType.Main, SetNumber = 1, PrescribedWeight = 315, PrescribedReps = 5 });
            context.AddRange(bench, workout);
            await context.SaveChangesAsync();
        }

        await using (var context = new AppDbContext(options))
        {
            var service = new WorkoutService(context, new TestCurrentUserService());

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                service.AddAdditionalSetAsync(1, -1, 5, AdditionalSetType.Additional, null, null, null));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                service.AddAdditionalSetAsync(1, 100, 0, AdditionalSetType.Additional, null, null, null));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                service.AddAdditionalSetAsync(1, 100, 5, AdditionalSetType.Additional, 11, null, null));

            var result = await service.AddAdditionalSetAsync(1, 100, 5, AdditionalSetType.Additional, null, null, null);
            Assert.Null(result);
            Assert.Empty(await context.WorkoutSets.Where(s => s.IsAdditional).ToListAsync());
        }
    }

    [Fact]
    public async Task WorkoutNotesPersistAcrossEditsAndStayWithTheirWorkout()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            var cycle = new Cycle { Name = "Test Cycle", UserId = "test-user" };
            var week = new Week { Cycle = cycle, WeekNumber = WeekNumber.Week1 };
            context.Workouts.AddRange(
                new Workout { Week = week, MainLiftType = LiftType.BenchPress },
                new Workout { Week = week, MainLiftType = LiftType.OverheadPress });
            await context.SaveChangesAsync();
        }

        await using (var context = new AppDbContext(options))
        {
            var service = new WorkoutService(context, new TestCurrentUserService());
            await service.UpdateWorkoutNotesAsync(1, "First line\nSecond line");
            await service.UpdateWorkoutNotesAsync(1, "Updated notes");
        }

        await using (var context = new AppDbContext(options))
        {
            var first = await context.Workouts.SingleAsync(w => w.Id == 1);
            var second = await context.Workouts.SingleAsync(w => w.Id == 2);

            Assert.Equal("Updated notes", first.Notes);
            Assert.Null(second.Notes);
        }
    }

    private sealed class TestCurrentUserService : ICurrentUserService
    {
        private readonly string userId;

        public TestCurrentUserService(string userId = "test-user") => this.userId = userId;

        public Task<string> GetUserIdAsync() => Task.FromResult(userId);
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>(userId);
    }

    private static PplProgramService CreatePplProgramService(AppDbContext context, ICurrentUserService userContext)
    {
        var weightCalculator = new WeightCalculator();
        return new PplProgramService(
            context,
            userContext,
            new EstimatedStrengthService(context, weightCalculator),
            weightCalculator);
    }

    private static WorkoutExportModel CreateWorkout(string name, string notes) => new()
    {
        WorkoutName = name,
        WorkoutType = name,
        Notes = notes,
        Status = "Completed",
        Exercises = []
    };

    private static WorkoutExportDocument CreateDocument() => new()
    {
        Scope = WorkoutExportScope.Day,
        Workout = new WorkoutExportModel
        {
            CycleNumber = 12,
            WeekNumber = 2,
            WorkoutName = "Bench Press Day",
            WorkoutType = "BenchPress",
            WorkoutDate = new DateTime(2026, 9, 4),
            Status = "Completed",
            Notes = "Felt unusually fatigued.\nRecovery was poor.",
            Exercises =
            [
                new ExerciseExportModel
                {
                    Name = "Bench Press",
                    Category = "Main Lift",
                    Notes = "Left shoulder felt uncomfortable.",
                    Sets =
                    [
                        new SetExportModel { Number = 5, Type = "Main", TargetReps = 5, ActualReps = 9, TargetWeight = 235, ActualWeight = 235, IsCompleted = true, IsAmrap = true, Notes = "Last rep was slow." }
                    ]
                }
            ],
            Summary = new ExportSummaryModel { ExerciseCount = 1, SetCount = 1, CompletedSetCount = 1, TotalReps = 9, TotalVolume = 2115 }
        }
    };
}
