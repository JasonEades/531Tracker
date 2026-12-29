using System.Text;
using FiveThreeOneTracker.Components.Pages;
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

public sealed class PplUpperLowerTests
{
    [Fact]
    public async Task DefaultsUpdateRegularDaysAndUntouchedSessionsButPreserveCustomWeeksAndLogs()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        db.Users.Add(new ApplicationUser { Id = "owner" });
        await db.SaveChangesAsync();
        var user = new TestCurrentUserService("owner");
        var library = new ExerciseLibraryService(db, user);
        var programs = CreateProgramService(db, user);
        var sessions = new PplSessionService(db, user);
        await library.SaveDefaultsAsync(-1, 5, 5, 5, false);
        var program = await programs.CreateProgramAsync("PPL UL", 5);
        var days = await programs.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var bench = days[0].ExerciseSlots.Single(s => s.ExerciseDefinitionId == -1);
        Assert.Equal((5, 5, 5), (bench.TargetSets, bench.RepsMin, bench.RepsMax));
        var drafts = days.Select(day => new PplWorkoutDayDraft(day.Id, day.Name,
            day.ExerciseSlots.Select(slot => new PplWorkoutExerciseDraft(
                slot.Id, slot.ExerciseName, slot.MuscleGroup, slot.TargetSets, slot.RepsMin, slot.RepsMax,
                slot.IsBodyweight, slot.ProgressionIncrement, slot.StartingWeight, slot.CurrentWeight,
                slot.ExerciseDefinitionId)).ToList())).ToList();
        await programs.ConfigureWeekWorkoutsAsync(program.Id, 2, drafts);
        var session = await programs.StartSessionAsync(program.Id, days[0].Id);
        await library.SaveDefaultsAsync(-1, 4, 6, 8, false);
        Assert.Equal(5, bench.TargetSets);
        await library.SaveDefaultsAsync(-1, 3, 8, 12, true);
        db.ChangeTracker.Clear();
        var updated = (await sessions.GetSessionWithDetailsAsync(session.Id))!;
        var press = updated.Exercises.Single(e => e.ExerciseSlot!.ExerciseDefinitionId == -1);
        Assert.Equal((3, 8, 12), (press.TargetSets, press.RepsMin, press.RepsMax));
        Assert.Equal(3, press.Sets.Count);
        Assert.All(press.Sets, set => Assert.Equal(12, set.TargetReps));
        await sessions.StartSessionAsync(session.Id);
        await LogSetAsync(sessions, updated, press.ExerciseName, 135, 10);
        await library.SaveDefaultsAsync(-1, 6, 3, 5, true);
        db.ChangeTracker.Clear();
        var logged = await db.PplSessionExercises.Include(e => e.Sets).SingleAsync(e => e.Id == press.Id);
        Assert.Equal(3, logged.Sets.Count);
        Assert.Contains(logged.Sets, set => set.ActualWeight == 135 && set.ActualReps == 10);
        Assert.Equal(6, (await db.PplExerciseSlots.FindAsync(bench.Id))!.TargetSets);
        var custom = await programs.GetWeekWorkoutTemplatesAsync(program.Id, 2);
        Assert.Equal(5, custom[0].ExerciseSlots.Single(s => s.ExerciseDefinitionId == -1).TargetSets);
    }

    [Theory]
    [InlineData(PplDayType.Pull, "Barbell Row")]
    [InlineData(PplDayType.Upper, "T-Bar Row")]
    public async Task CustomMachineRowsAreAvailableForBackSwaps(PplDayType day, string row)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        db.Users.Add(new ApplicationUser { Id = "owner" });
        await db.SaveChangesAsync();
        var user = new TestCurrentUserService("owner");
        var library = new ExerciseLibraryService(db, user);
        var grips = new List<int>();
        for (var i = 1; i <= 4; i++)
        {
            var grip = await library.CreateCustomExerciseAsync($"Chest Supported Row Machine v{i}",
                MuscleGroup.Back, "", "Chest Supported Row Machine", "", $"Grip {i}");
            grips.Add(grip.Id);
        }

        var programs = CreateProgramService(db, user);
        var program = await programs.CreateProgramAsync("PPL UL", 5);
        var template = program.DayTemplates.Single(d => d.DayType == day);
        var session = await programs.StartSessionAsync(program.Id, template.Id);
        var exercise = session.Exercises.Single(e => e.ExerciseName == row);
        var calculator = new WeightCalculator();
        var swaps = new PplExerciseSwapService(db, user, new EstimatedStrengthService(db, calculator),
            calculator, new AccessoryService(db, user));
        var gym = new GymEquipmentProfile(["Chest supported row machine"]);
        async Task<List<int>> VisibleRows() => (await swaps.GetSwapOptionsAsync(exercise.Id))
            .Where(d => gym.CanPerform(d.Equipment)).Select(d => d.Id).ToList();

        Assert.Equal(grips, await VisibleRows());
        await library.SaveDefaultsAsync(grips[0], 5, 6, 9, false);
        await library.SaveDefaultsAsync(grips[1], 2, 12, 15, false);
        var add = await swaps.GetAddExerciseOptionsAsync(session.Id);
        Assert.Equal(5, add.Exercises.Single(e => e.Id == grips[0]).ExerciseDefaults.Single().Sets);
        var originalSets = exercise.ExerciseSlot!.TargetSets;
        await swaps.SwapAsync(exercise.Id, grips[1], PplSwapScope.ThisWorkout);
        Assert.Equal(2, exercise.Sets.Count);
        Assert.Equal(originalSets, exercise.ExerciseSlot.TargetSets);
        await swaps.SwapAsync(exercise.Id, exercise.ExerciseSlot.ExerciseDefinitionId!.Value, PplSwapScope.ThisWorkout);
        Assert.Equal(originalSets, exercise.Sets.Count);
        Assert.Equal(exercise.ExerciseSlot.RepsMax, exercise.RepsMax);
        await swaps.SwapAsync(exercise.Id, grips[0], PplSwapScope.FutureWorkouts);
        db.ChangeTracker.Clear();
        var swapped = await db.PplSessionExercises.Include(e => e.ExerciseSlot).Include(e => e.Sets)
            .SingleAsync(e => e.Id == exercise.Id);
        Assert.Equal((5, 6, 9), (swapped.ExerciseSlot!.TargetSets, swapped.RepsMin, swapped.RepsMax));
        Assert.Equal([1, 2, 3, 4, 5], swapped.Sets.Select(s => s.SetNumber).Order());
        Assert.All(swapped.Sets, s => Assert.Equal(9, s.TargetReps));
        Assert.Equal(grips.Skip(1), await VisibleRows());
    }

    [Fact]
    public async Task PplUpperLowerRotatesThroughFiveDaysAndSupportsWeeklyCustomizationAndExports()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var programs = CreateProgramService(db, user);
        var sessions = new PplSessionService(db, user);

        var program = await programs.CreateProgramAsync("Garage PPL UL", 5);
        var defaultDays = await programs.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        Assert.Equal(
            [PplDayType.Push, PplDayType.Pull, PplDayType.Legs, PplDayType.Upper, PplDayType.Lower],
            defaultDays.Select(d => d.DayType));
        Assert.Equal([7, 7, 5, 6, 6], defaultDays.Select(d => d.ExerciseSlots.Count));
        var sixDay = await CreateProgramService(db, new TestCurrentUserService("other"))
            .CreateProgramAsync("Six-day PPL", 6);
        Assert.Equal(
            sixDay.DayTemplates.SelectMany(d => d.ExerciseSlots).Select(s => s.ExerciseName).Distinct().Order(),
            defaultDays.SelectMany(d => d.ExerciseSlots).Select(s => s.ExerciseName).Order());
        Assert.All(defaultDays.SelectMany(d => d.ExerciseSlots), slot => Assert.NotNull(slot.ExerciseDefinitionId));
        Assert.Contains(defaultDays[2].ExerciseSlots, slot => slot.ExerciseName == "Back Squat");
        Assert.Contains(defaultDays[4].ExerciseSlots, slot => slot.ExerciseName == "Conventional Deadlift");

        var drafts = defaultDays.Select(day => new PplWorkoutDayDraft(day.Id,
            day.DayType == PplDayType.Upper ? "Garage Upper" : day.Name,
            day.ExerciseSlots.Select(slot => new PplWorkoutExerciseDraft(
                slot.Id, slot.ExerciseName, slot.MuscleGroup, slot.TargetSets, slot.RepsMin, slot.RepsMax,
                slot.IsBodyweight, slot.ProgressionIncrement, slot.StartingWeight, slot.CurrentWeight,
                slot.ExerciseDefinitionId)).ToList())).ToList();
        await programs.ConfigureWeekWorkoutsAsync(program.Id, 1, drafts);

        var plan = await programs.GetWeekPlanAsync(program.Id);
        Assert.Equal(0, await db.PplSessions.CountAsync());
        var upper = await programs.StartSessionAsync(program.Id, plan.Days[3].DayTemplateId);
        Assert.Equal("Garage Upper", upper.DayTemplate.Name);
        Assert.Equal(6, upper.Exercises.Count);
        await sessions.CompleteSessionAsync(upper.Id);
        foreach (var day in plan.Days.Where(day => day.DayType is not (PplDayType.Upper or PplDayType.Lower)))
        {
            var session = await programs.StartSessionAsync(program.Id, day.DayTemplateId);
            await sessions.CompleteSessionAsync(session.Id);
        }
        var lastDay = await programs.GetWeekPlanAsync(program.Id);
        Assert.Equal(1, lastDay.WeekNumber);
        Assert.Equal(PplDayType.Lower, lastDay.Suggested!.DayType);
        var lower = await programs.StartSessionAsync(program.Id, lastDay.Suggested.DayTemplateId);
        await sessions.SkipSessionAsync(lower.Id);

        var nextWeek = await programs.GetWeekPlanAsync(program.Id);
        Assert.Equal(2, nextWeek.WeekNumber);
        Assert.Equal(defaultDays[3].Name, nextWeek.Days[3].Name);
        Assert.All(nextWeek.Days, day => Assert.Equal(PplDayState.Available, day.State));

        var exporter = new WorkoutExportService(db, user, [new MarkdownWorkoutExporter(), new PdfWorkoutExporter()],
            NullLogger<WorkoutExportService>.Instance);
        async Task<string> ExportMarkdownAsync(WorkoutExportScope scope, int id) =>
            Encoding.UTF8.GetString((await exporter.ExportAsync(new WorkoutExportRequest
                { Scope = scope, Id = id, Format = WorkoutExportFormat.Markdown })).Content);

        var workout = await ExportMarkdownAsync(WorkoutExportScope.PplSession, upper.Id);
        Assert.Contains("**Program:** Push/Pull/Legs/Upper/Lower", workout);
        Assert.Contains("**Workout Type:** Upper", workout);
        var week = await ExportMarkdownAsync(WorkoutExportScope.PplWeek, upper.PplWeekId!.Value);
        Assert.Contains("Garage Upper", week);
        Assert.Contains("Lower — Deadlift Focus", week);
        var fullProgram = await ExportMarkdownAsync(WorkoutExportScope.PplProgram, program.Id);
        Assert.Contains("5-day Push/Pull/Legs/Upper/Lower split", fullProgram);
    }

    [Fact]
    public async Task ExistingUpperLowerBackfillsAnUnfinishedCustomizedWeekAndItsOpenWorkout()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var programs = CreateProgramService(db, user);
        var sessions = new PplSessionService(db, user);
        var calculator = new WeightCalculator();
        var swaps = new PplExerciseSwapService(db, user, new EstimatedStrengthService(db, calculator), calculator,
            new AccessoryService(db, user));
        var bar = new Bar { UserId = "owner", Name = "Landmine Bar", Weight = 35 };
        var defaultBar = new Bar { UserId = "owner", Name = "Olympic", Weight = 45, IsDefault = true };
        db.Bars.AddRange(bar, defaultBar);
        await db.SaveChangesAsync();

        var old = await programs.CreateProgramAsync("Six-day PPL", 6);
        var oldDays = await programs.GetWeekWorkoutTemplatesAsync(old.Id, 1);
        var oldPush = await programs.StartSessionAsync(old.Id, oldDays[3].Id);
        var fly = await db.ExerciseDefinitions.SingleAsync(e => e.Name == "Dumbbell Fly");
        await swaps.AddExerciseAsync(oldPush.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, fly.Id));
        await LogSetAsync(sessions, oldPush, "Dumbbell Fly", 25, 10);
        await sessions.CompleteSessionAsync(oldPush.Id);
        var oldPull = await programs.StartSessionAsync(old.Id, oldDays[4].Id);
        await sessions.SetExerciseBarAsync(oldPull.Exercises.Single(e => e.ExerciseName == "T-Bar Row").Id, bar.Id);
        await LogSetAsync(sessions, oldPull, "T-Bar Row", 110, 8);
        await sessions.CompleteSessionAsync(oldPull.Id);

        var program = await programs.CreateProgramAsync("PPL UL", 5);
        var defaults = await programs.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        Assert.Contains(defaults[3].ExerciseSlots, s => s.ExerciseName == "Dumbbell Fly" && s.StartingWeight == 25);
        db.PplExerciseSlots.RemoveRange(defaults.SelectMany(d => d.ExerciseSlots)
            .Where(s => s.ExerciseName is "Cable Fly" or "T-Bar Row" or "Dumbbell Fly").ToList());
        await db.SaveChangesAsync();
        await programs.ConfigureWeekWorkoutsAsync(program.Id, 1, defaults.Select(day => new PplWorkoutDayDraft(day.Id, day.Name,
            day.ExerciseSlots.Select(slot => new PplWorkoutExerciseDraft(slot.Id, slot.ExerciseName, slot.MuscleGroup,
                slot.TargetSets, slot.RepsMin, slot.RepsMax, slot.IsBodyweight, slot.ProgressionIncrement,
                slot.StartingWeight, slot.CurrentWeight, slot.ExerciseDefinitionId)).ToList())).ToList());
        var week = await programs.GetWeekPlanAsync(program.Id);
        var push = await programs.StartSessionAsync(program.Id, week.Days[0].DayTemplateId);
        await sessions.CompleteSessionAsync(push.Id);
        var upper = await programs.StartSessionAsync(program.Id, week.Days[3].DayTemplateId);
        await sessions.StartSessionAsync(upper.Id);
        await LogSetAsync(sessions, upper, "Cable Row", 90, 10);
        await swaps.AddExerciseAsync(upper.Id, new PplAddExerciseRequest(PplAddExerciseSource.Library, fly.Id, 2, 6, 8));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "PplPrograms" SET "NeedsUpperLowerExerciseBackfill" = TRUE WHERE "Id" = {program.Id}
            """);
        db.ChangeTracker.Clear();

        await PplUpperLowerExerciseCarryover.BackfillAsync(db);
        await PplUpperLowerExerciseCarryover.BackfillAsync(db);
        db.ChangeTracker.Clear();

        var finished = (await sessions.GetSessionWithDetailsAsync(push.Id))!;
        Assert.DoesNotContain(finished.Exercises, e => e.ExerciseName == "Cable Fly");
        Assert.DoesNotContain((await programs.GetWeekWorkoutTemplatesAsync(program.Id, 1))[0].ExerciseSlots,
            s => s.ExerciseName == "Cable Fly");
        var open = (await sessions.GetSessionWithDetailsAsync(upper.Id))!;
        var row = Assert.Single(open.Exercises, e => e.ExerciseName == "T-Bar Row");
        Assert.Equal(bar.Id, row.BarId);
        Assert.Equal(110, row.SuggestedWeight);
        Assert.Equal(row.TargetSets, row.Sets.Count);
        var restoredFly = Assert.Single(open.Exercises, e => e.ExerciseName == "Dumbbell Fly");
        Assert.Equal(LoadingType.Dumbbell, (await db.Bars.FindAsync(restoredFly.BarId))?.LoadingType);
        Assert.Equal(3, restoredFly.Sets.Count);
        Assert.Equal(15, restoredFly.RepsMax);
        Assert.Contains(open.Exercises.Single(e => e.ExerciseName == "Cable Row").Sets,
            s => s.IsCompleted && s.ActualWeight == 90 && s.ActualReps == 10);
        Assert.Contains((await programs.GetWeekWorkoutTemplatesAsync(program.Id, 2))[0].ExerciseSlots,
            s => s.ExerciseName == "Cable Fly");
    }

    [Theory]
    [InlineData(PplAddExerciseSource.Library)]
    [InlineData(PplAddExerciseSource.Accessory)]
    public async Task OneOffUpperDayPushdownsUsePushDayWeightAndLeaveDipsBodyweight(PplAddExerciseSource source)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var programs = CreateProgramService(db, user);
        var sessions = new PplSessionService(db, user);
        var calculator = new WeightCalculator();
        var swaps = new PplExerciseSwapService(db, user, new EstimatedStrengthService(db, calculator), calculator,
            new AccessoryService(db, user));

        var program = await programs.CreateProgramAsync("PPL UL", 5);
        var days = await programs.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var push = await programs.StartSessionAsync(program.Id, days.Single(d => d.DayType == PplDayType.Push).Id);
        var pushdownSet = push.Exercises.Single(e => e.ExerciseName == "Tricep Pushdown").Sets.MinBy(s => s.SetNumber)!;
        await sessions.UpdateSetAsync(pushdownSet.Id, 55, 13, true);
        await LogSetAsync(sessions, push, "Tricep Pushdown", 45, 15);
        await sessions.CompleteSessionAsync(push.Id);

        var upper = await programs.StartSessionAsync(program.Id, days.Single(d => d.DayType == PplDayType.Upper).Id);
        var dips = upper.Exercises.Single(e => e.ExerciseName == "Tricep Dips");
        if (source == PplAddExerciseSource.Library)
        {
            var option = (await swaps.GetSwapOptionsAsync(dips.Id)).Single(o => o.Name == "Tricep Pushdown");
            await swaps.SwapAsync(dips.Id, option.Id, PplSwapScope.ThisWorkout);
        }
        else
        {
            var option = (await swaps.GetAccessorySwapOptionsAsync(dips.Id)).Single(o => o.Name == "Tricep Pushdown");
            await swaps.SwapToAccessoryAsync(dips.Id, option.AccessoryId, PplSwapScope.ThisWorkout);
        }
        db.ChangeTracker.Clear();

        var details = (await sessions.GetSessionWithDetailsAsync(upper.Id))!;
        var pushdown = details.Exercises.Single(e => e.ExerciseName == "Tricep Pushdown");
        Assert.Equal(55, pushdown.SuggestedWeight);
        Assert.False(pushdown.EffectiveIsBodyweight);
        Assert.Equal("Tricep Dips", pushdown.ExerciseSlot!.ExerciseName);
        Assert.True(pushdown.ExerciseSlot.IsBodyweight);

        var history = await sessions.GetSetHistoryAsync(upper.Id);
        var previous = history.Previous[pushdown.Id];
        Assert.Equal(13, previous[1].Reps);
        Assert.Equal(55, previous[1].Weight);
        Assert.Equal(15, previous[3].Reps);
        Assert.Equal(45, previous[3].Weight);
        Assert.DoesNotContain(2, previous.Keys);
        Assert.All(previous.Values, set => Assert.Null(set.Source));

        await sessions.UpdateSetAsync(pushdown.Sets.MinBy(s => s.SetNumber)!.Id, 60, 10, true, weightEdited: true);
        Assert.All(pushdown.Sets, set => Assert.Equal(60, set.ActualWeight));
        Assert.Null(pushdown.ExerciseSlot.CurrentWeight);
    }

    [Fact]
    public async Task PplUpperLowerPrefillsOldWorkingWeightsAndPreservesBothSwapScopes()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var calculator = new WeightCalculator();
        var estimatedStrength = new EstimatedStrengthService(db, calculator);
        var programs = new PplProgramService(db, user, estimatedStrength, calculator);
        var sessions = new PplSessionService(db, user);
        var swaps = new PplExerciseSwapService(db, user, estimatedStrength, calculator, new AccessoryService(db, user));

        var fly = await db.ExerciseDefinitions.SingleAsync(d => d.Name == "Dumbbell Fly");
        var row = await db.ExerciseDefinitions.SingleAsync(d => d.Name == "Barbell Row");
        var oldProgram = await programs.CreateProgramAsync("Old PPL", 3);
        var oldPush = await programs.GetOrCreateNextSessionAsync(oldProgram.Id);
        await LogSetAsync(sessions, oldPush, "Overhead Press", 97.5, 10);
        var oldIncline = oldPush.Exercises.Single(e => e.ExerciseName == "Incline DB Press");
        await swaps.SwapAsync(oldIncline.Id, fly.Id, PplSwapScope.ThisWorkout);
        await LogSetAsync(sessions, oldPush, "Dumbbell Fly", 37.5, 8);
        await sessions.CompleteSessionAsync(oldPush.Id);

        var oldPull = await programs.GetOrCreateNextSessionAsync(oldProgram.Id);
        await LogSetAsync(sessions, oldPull, "Barbell Row", 115, 8);
        var oldCable = oldPull.Exercises.Single(e => e.ExerciseName == "Cable Row");
        await sessions.UpdateSetAsync(oldCable.Sets.MaxBy(s => s.SetNumber)!.Id, 85, null, false);
        await sessions.CompleteSessionAsync(oldPull.Id);
        await programs.EndProgramAsync(oldProgram.Id);

        var otherUser = new TestCurrentUserService("other");
        var otherPrograms = CreateProgramService(db, otherUser);
        var otherProgram = await otherPrograms.CreateProgramAsync("Other PPL", 3);
        var otherPush = await otherPrograms.GetOrCreateNextSessionAsync(otherProgram.Id);
        await LogSetAsync(new PplSessionService(db, otherUser), otherPush, "Overhead Press", 250, 8);
        db.ChangeTracker.Clear();

        var setup = await programs.CreateProgramWithWeightsAsync("Garage PPL UL", 5);
        var upperDay = setup.Program.DayTemplates.Single(d => d.DayType == PplDayType.Upper);
        var press = upperDay.ExerciseSlots.Single(s => s.ExerciseName == "Overhead Press");
        Assert.Equal(97.5, press.StartingWeight);
        Assert.Equal(10, setup.StartingWeights[press.Id].LoggedReps);
        var cableSlot = upperDay.ExerciseSlots.Single(s => s.ExerciseName == "Cable Row");
        Assert.Equal(85, cableSlot.StartingWeight);
        Assert.Null(setup.StartingWeights[cableSlot.Id].LoggedReps);

        var upper = await programs.StartSessionAsync(setup.Program.Id, upperDay.Id);
        Assert.Equal(97.5, upper.Exercises.Single(e => e.ExerciseName == "Overhead Press").SuggestedWeight);
        Assert.Null(upper.Exercises.Single(e => e.ExerciseName == "Tricep Dips").SuggestedWeight);

        var cable = upper.Exercises.Single(e => e.ExerciseName == "Cable Row");
        var incline = upper.Exercises.Single(e => e.ExerciseName == "Incline Barbell Bench");
        Assert.Contains(await swaps.GetSwapOptionsAsync(cable.Id), option => option.Id == row.Id);
        Assert.Equal(115, (await swaps.SwapAsync(cable.Id, row.Id, PplSwapScope.ThisWorkout))?.Weight);
        Assert.Equal(37.5, (await swaps.SwapAsync(incline.Id, fly.Id, PplSwapScope.FutureWorkouts))?.Weight);
        await sessions.CompleteSessionAsync(upper.Id);

        var week = await programs.GetWeekPlanAsync(setup.Program.Id);
        foreach (var day in week.Days.Where(day => day.State == PplDayState.Available))
        {
            var session = await programs.StartSessionAsync(setup.Program.Id, day.DayTemplateId);
            await sessions.CompleteSessionAsync(session.Id);
        }
        db.ChangeTracker.Clear();

        var nextUpper = await programs.StartSessionAsync(setup.Program.Id, upperDay.Id);
        Assert.Equal(85, nextUpper.Exercises.Single(e => e.ExerciseName == "Cable Row").SuggestedWeight);
        Assert.Equal(37.5, nextUpper.Exercises.Single(e => e.ExerciseName == "Dumbbell Fly").SuggestedWeight);
    }

    [Fact]
    public async Task SwitchingFromActivePplPreservesWorkingWeightsAndDashboardHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var programs = CreateProgramService(db, user);
        var sessions = new PplSessionService(db, user);
        var dashboard = new DashboardAnalyticsService(db, user, new WeightCalculator());
        var today = DateTime.UtcNow.Date;

        var oldProgram = await programs.CreateProgramAsync("Six-day PPL", 6);
        var oldDays = await programs.GetWeekWorkoutTemplatesAsync(oldProgram.Id, 1);
        var olderPress = await programs.StartSessionAsync(oldProgram.Id, oldDays[0].Id);
        await sessions.UpdateSessionDateAsync(olderPress.Id, today.AddDays(-20));
        await LogSetAsync(sessions, olderPress, "Overhead Press", 125, 8);
        await sessions.CompleteSessionAsync(olderPress.Id);

        var lastPress = await programs.StartSessionAsync(oldProgram.Id, oldDays[3].Id);
        await sessions.UpdateSessionDateAsync(lastPress.Id, today.AddDays(-10));
        await LogSetAsync(sessions, lastPress, "Overhead Press", 105, 8);
        await sessions.CompleteSessionAsync(lastPress.Id);

        var lastPull = await programs.StartSessionAsync(oldProgram.Id, oldDays[1].Id);
        await sessions.UpdateSessionDateAsync(lastPull.Id, today);
        await LogSetAsync(sessions, lastPull, "Conventional Deadlift", 225, 5);
        await sessions.CompleteSessionAsync(lastPull.Id);
        var beforeSwitch = await dashboard.GetDashboardAsync();

        var setup = await programs.CreateProgramWithWeightsAsync("Five-day PPL UL", 5);
        var weights = setup.Program.DayTemplates.SelectMany(day => day.ExerciseSlots)
            .ToDictionary(slot => slot.Id, slot => slot.StartingWeight);
        await programs.ConfigureStartingWeightsAsync(setup.Program.Id, weights);
        db.ChangeTracker.Clear();

        var active = await programs.GetActiveProgramAsync();
        Assert.NotNull(active);
        Assert.Equal(setup.Program.Id, active.Id);
        Assert.Equal("PPL UL", active.SplitAbbreviation);
        Assert.Equal("Paused", (await db.PplPrograms.AsNoTracking().SingleAsync(p => p.Id == oldProgram.Id)).StatusLabel);

        var plan = await programs.GetWeekPlanAsync(active.Id);
        Assert.Equal(1, plan.WeekNumber);
        Assert.Equal(5, plan.Days.Count);
        var upper = await programs.StartSessionAsync(active.Id, plan.Days.Single(d => d.DayType == PplDayType.Upper).DayTemplateId);
        Assert.Equal(125, upper.Exercises.Single(e => e.ExerciseName == "Overhead Press").SuggestedWeight);
        await sessions.UpdateSessionDateAsync(upper.Id, today);
        await LogSetAsync(sessions, upper, "Overhead Press", 110, 8);
        await sessions.CompleteSessionAsync(upper.Id);

        var lower = await programs.StartSessionAsync(active.Id, plan.Days.Single(d => d.DayType == PplDayType.Lower).DayTemplateId);
        Assert.Equal(225, lower.Exercises.Single(e => e.ExerciseName == "Conventional Deadlift").SuggestedWeight);
        await sessions.UpdateSessionDateAsync(lower.Id, today);
        await LogSetAsync(sessions, lower, "Conventional Deadlift", 235, 5);
        await sessions.CompleteSessionAsync(lower.Id);

        var afterSwitch = await dashboard.GetDashboardAsync();
        const double newVolume = 110 * 8 + 235 * 5;
        Assert.Equal(beforeSwitch.YearToDate.TotalSessions + 2, afterSwitch.YearToDate.TotalSessions);
        Assert.Equal(beforeSwitch.YearToDate.CompletedSets + 2, afterSwitch.YearToDate.CompletedSets);
        Assert.Equal(beforeSwitch.YearToDate.StrengthVolume + newVolume, afterSwitch.YearToDate.StrengthVolume);
        Assert.Equal(beforeSwitch.MonthlyTraining[today.Month - 1].Sessions + 2, afterSwitch.MonthlyTraining[today.Month - 1].Sessions);
        Assert.Equal(beforeSwitch.MonthlyTraining[today.Month - 1].StrengthVolume + newVolume, afterSwitch.MonthlyTraining[today.Month - 1].StrengthVolume);

        Assert.Contains(afterSwitch.RecentRecords, record => record.ExerciseName == "Overhead Press" && record.Weight == 110);
        Assert.Contains(afterSwitch.StrengthProgress, row => row.ExerciseName == "Conventional Deadlift" && row.Current == 275);
        Assert.Contains(afterSwitch.PersonalRecords, record => record.ExerciseName == "Conventional Deadlift"
            && record.RecordType == "Heaviest weight" && record.Weight == 235);

        var pressProgress = Assert.Single(afterSwitch.CompoundProgress, lift => lift.LiftType == LiftType.OverheadPress);
        Assert.Equal([160d, 135d, 140d], pressProgress.History.Select(point => point.Value));
        var completedDays = (await programs.GetWeekPlanAsync(active.Id)).Days.Where(day => day.State == PplDayState.Completed);
        Assert.Equal([PplDayType.Upper, PplDayType.Lower], completedDays.Select(day => day.DayType));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task RegularPplAndPplUpperLowerCanResumeSessionsAfterSwitchingBackAndForth(int daysPerWeek)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var programs = CreateProgramService(db, user);
        var sessions = new PplSessionService(db, user);

        var regular = await programs.CreateProgramAsync("Regular PPL", daysPerWeek);
        var regularSession = await programs.GetOrCreateNextSessionAsync(regular.Id);
        await sessions.StartSessionAsync(regularSession.Id);
        await LogSetAsync(sessions, regularSession, "Barbell Bench Press", 165, 6);

        var upperLower = await programs.CreateProgramAsync("PPL UL", 5);
        Assert.False(regular.IsActive);
        var upperLowerSession = await programs.GetOrCreateNextSessionAsync(upperLower.Id);
        Assert.Equal(165, upperLowerSession.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press").SuggestedWeight);
        await sessions.StartSessionAsync(upperLowerSession.Id);
        await LogSetAsync(sessions, upperLowerSession, "Barbell Bench Press", 170, 6);

        await programs.SetActiveProgramAsync(regular.Id);
        await programs.SetActiveProgramAsync(regular.Id);
        Assert.Equal(regular.Id, (await programs.GetActiveProgramAsync())?.Id);
        Assert.False(upperLower.IsActive);
        var resumedRegular = await programs.GetOrCreateNextSessionAsync(regular.Id);
        Assert.Equal(regularSession.Id, resumedRegular.Id);
        Assert.Equal(165, resumedRegular.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press")
            .Sets.Single(set => set.IsCompleted).ActualWeight);

        await programs.SetActiveProgramAsync(upperLower.Id);
        Assert.False(regular.IsActive);
        Assert.Equal(upperLower.Id, (await programs.GetActiveProgramAsync())?.Id);
        var resumedUpperLower = await programs.GetOrCreateNextSessionAsync(upperLower.Id);
        Assert.Equal(upperLowerSession.Id, resumedUpperLower.Id);
        Assert.Equal(170, resumedUpperLower.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press")
            .Sets.Single(set => set.IsCompleted).ActualWeight);
        Assert.Equal(2, await db.PplSessions.CountAsync());
    }

    [Fact]
    public async Task FiveThreeOneAndPplUpperLowerKeepBothWorkoutsAvailableWhenSwitching()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDatabaseAsync(connection);
        var user = new TestCurrentUserService("owner");
        var calculator = new WeightCalculator();
        var strength = new EstimatedStrengthService(db, calculator);
        var cycles = new CycleService(db, new LiftService(db, user), new BbbMappingService(), calculator, user, strength);
        var workouts = new WorkoutService(db, user);
        var programs = new PplProgramService(db, user, strength, calculator);
        var sessions = new PplSessionService(db, user);

        var bench = new Lift { UserId = "owner", Name = "Bench Press", LiftType = LiftType.BenchPress, TrainingMax = 200 };
        db.Lifts.Add(bench);
        await db.SaveChangesAsync();
        var cycle = await cycles.CreateCycleAsync();
        var firstBench = (await cycles.GetCurrentCycleAsync())!.Weeks.OrderBy(w => w.WeekNumber).First().Workouts.Single();
        var completedSet = (await workouts.GetWorkoutWithDetailsAsync(firstBench.Id))!.Sets.First();
        await workouts.UpdateSetAsync(completedSet.Id, 170, 5, true);
        await workouts.CompleteWorkoutAsync(firstBench.Id);

        var cycleBeforeSwitch = await cycles.GetCurrentCycleAsync();
        var nextBench = cycleBeforeSwitch!.Weeks.Single(w => w.WeekNumber == WeekNumber.Week2).Workouts.Single();
        await workouts.StartWorkoutAsync(nextBench.Id);
        var inProgressSet = (await workouts.GetWorkoutWithDetailsAsync(nextBench.Id))!.Sets.First();
        await workouts.UpdateSetAsync(inProgressSet.Id, 145, 3, true);

        var upperLower = await programs.CreateProgramAsync("Five-day plan", 5);
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ICycleService>(cycles)
            .AddSingleton<IPplProgramService>(programs)
            .AddSingleton<NavigationManager, TestNavigationManager>()
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        Task<string> RenderWorkoutEntryAsync() => renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<WorkoutRedirect>()).ToHtmlString());

        var beforePplStart = await RenderWorkoutEntryAsync();
        Assert.Contains($"href=\"/workout/{nextBench.Id}\"", beforePplStart);
        Assert.Contains($"href=\"/ppl/{upperLower.Id}\"", beforePplStart);
        Assert.Contains("PPL UL", beforePplStart);
        Assert.Equal(0, await db.PplSessions.CountAsync());

        var pplWorkout = await programs.GetOrCreateNextSessionAsync(upperLower.Id);
        Assert.Equal(170, pplWorkout.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press").SuggestedWeight);
        await sessions.StartSessionAsync(pplWorkout.Id);
        await LogSetAsync(sessions, pplWorkout, "Barbell Bench Press", 160, 8);

        var withBothWorkoutsInProgress = await RenderWorkoutEntryAsync();
        Assert.Contains($"href=\"/workout/{nextBench.Id}\"", withBothWorkoutsInProgress);
        Assert.Contains($"href=\"/ppl/session/{pplWorkout.Id}\"", withBothWorkoutsInProgress);

        Assert.Equal(cycle.Id, (await cycles.GetCurrentCycleAsync())?.Id);
        var returnedWorkout = await workouts.GetWorkoutWithDetailsAsync(nextBench.Id);
        Assert.NotNull(returnedWorkout);
        Assert.Equal(WorkoutStatus.InProgress, returnedWorkout.Status);
        Assert.Equal(145, returnedWorkout.Sets.Single(set => set.Id == inProgressSet.Id).ActualWeight);
        Assert.Equal(200, bench.TrainingMax);
        Assert.Equal(pplWorkout.Id, (await programs.GetOrCreateNextSessionAsync(upperLower.Id)).Id);
    }

    private static async Task LogSetAsync(PplSessionService sessions, PplSession session, string name, double weight, int reps)
    {
        var exercise = session.Exercises.Single(e => e.ExerciseName == name);
        var set = exercise.Sets.MaxBy(s => s.SetNumber)!;
        await sessions.UpdateSetAsync(set.Id, weight, reps, true);
    }

    private static async Task<AppDbContext> CreateDatabaseAsync(SqliteConnection connection)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static PplProgramService CreateProgramService(AppDbContext db, ICurrentUserService user)
    {
        var calculator = new WeightCalculator();
        return new PplProgramService(db, user, new EstimatedStrengthService(db, calculator), calculator);
    }

    private sealed class TestCurrentUserService(string userId) : ICurrentUserService
    {
        public Task<string> GetUserIdAsync() => Task.FromResult(userId);
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>(userId);
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://example.test/", "https://example.test/workout");
    }
}
