using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class PplWeightCarryForwardTests
{
    [Theory]
    [InlineData(120, false, 120)]
    [InlineData(120, true, 125)]
    [InlineData(85, false, 100)]
    [InlineData(85, true, 100)]
    [InlineData(0, false, 100)]
    public async Task SameExerciseOnAnotherDayUsesHeaviestWorkingSet(double finalWeight, bool hitTarget, double expectedWeight)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var calculator = new WeightCalculator();
        var user = new TestCurrentUserService();
        var programs = new PplProgramService(db, user, new EstimatedStrengthService(db, calculator), calculator);
        var sessions = new PplSessionService(db, user);
        var program = await programs.CreateProgramAsync("Six-day PPL", 6);
        var days = await programs.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var pushA = days.Single(d => d.DayType == PplDayType.Push && d.Variant == PplVariant.A);
        var pushB = days.Single(d => d.DayType == PplDayType.Push && d.Variant == PplVariant.B);
        var staleSlot = pushB.ExerciseSlots.Single(s => s.ExerciseName == "Overhead Press");
        await programs.ConfigureStartingWeightsAsync(program.Id, new Dictionary<int, double?> { [staleSlot.Id] = 95 });

        var first = await programs.StartSessionAsync(program.Id, pushA.Id);
        var exercise = first.Exercises.Single(e => e.ExerciseName == "Overhead Press");
        var sets = exercise.Sets.OrderBy(s => s.SetNumber).ToList();
        await sessions.UpdateSetAsync(sets[0].Id, 100, sets[0].TargetReps, true);
        var final = sets[^1];
        await sessions.UpdateSetAsync(final.Id, finalWeight, hitTarget ? final.TargetReps : final.TargetReps - 1, true);
        var extra = (await sessions.AddSetAsync(exercise.Id))!;
        await sessions.UpdateSetAsync(extra.Id, 250, extra.TargetReps, true);
        if (hitTarget)
            Assert.Equal(expectedWeight, PplSessionService.NextWeightAfterTarget(exercise));
        await sessions.CompleteSessionAsync(first.Id);
        db.ChangeTracker.Clear();

        var overview = (await programs.GetProgramOverviewAsync(program.Id))!;
        var previewSlot = overview.CurrentSchedule.Days.SelectMany(d => d.ExerciseSlots).Single(s => s.Id == staleSlot.Id);
        Assert.Equal(Math.Max(100, finalWeight), previewSlot.CurrentWeight);

        var next = await programs.StartSessionAsync(program.Id, pushB.Id);
        var nextExercise = next.Exercises.Single(e => e.ExerciseName == "Overhead Press");
        Assert.Equal(expectedWeight, nextExercise.SuggestedWeight);
        var progression = await sessions.GetPreviousProgressionSetsAsync(next.Id);
        if (hitTarget && finalWeight >= 100)
            Assert.Equal(finalWeight, progression[nextExercise.Id].Weight);
        else
            Assert.False(progression.ContainsKey(nextExercise.Id));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task SetupAndSwapReuseLoggedPplWeightAtDifferentRepTargets(int daysPerWeek)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var calculator = new WeightCalculator();
        var user = new TestCurrentUserService();
        var strength = new EstimatedStrengthService(db, calculator);
        var programs = new PplProgramService(db, user, strength, calculator);
        var sessions = new PplSessionService(db, user);
        var swaps = new PplExerciseSwapService(db, user, strength, calculator, new AccessoryService(db, user));
        var oldProgram = await programs.CreateProgramAsync("Old PPL", 3);
        var oldSession = await programs.GetOrCreateNextSessionAsync(oldProgram.Id);
        var firstBench = oldSession.Exercises.Single(e => e.ExerciseName == "Barbell Bench Press");
        await sessions.UpdateSetAsync(firstBench.Sets.OrderBy(s => s.SetNumber).Last().Id, 180, 3, true);
        await sessions.CompleteSessionAsync(oldSession.Id);

        var setup = await programs.CreateProgramWithWeightsAsync("New PPL", daysPerWeek);
        var benchSlot = setup.Program.DayTemplates.SelectMany(d => d.ExerciseSlots)
            .Single(s => s.ExerciseName == "Barbell Bench Press");
        Assert.Equal(180, benchSlot.StartingWeight);

        var newSession = await programs.GetOrCreateNextSessionAsync(setup.Program.Id);
        var bench = newSession.Exercises.Single(e => e.ExerciseName == benchSlot.ExerciseName);
        Assert.Equal(180, bench.SuggestedWeight);
        var fly = await db.ExerciseDefinitions.SingleAsync(d => d.Name == "Dumbbell Fly");
        await swaps.SwapAsync(bench.Id, fly.Id, PplSwapScope.ThisWorkout);
        var loggedWeight = await swaps.SwapAsync(bench.Id, benchSlot.ExerciseDefinitionId!.Value, PplSwapScope.ThisWorkout);
        Assert.NotNull(loggedWeight);
        Assert.Equal(3, loggedWeight.LoggedReps);
        Assert.Equal(180, bench.SuggestedWeight);
    }

    private sealed class TestCurrentUserService : ICurrentUserService
    {
        public Task<string> GetUserIdAsync() => Task.FromResult("owner");
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>("owner");
    }
}
