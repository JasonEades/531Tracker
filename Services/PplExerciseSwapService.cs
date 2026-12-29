using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public enum PplSwapScope
{
    /// <summary>Only this session uses the replacement; the plan and its progression are unchanged.</summary>
    ThisWorkout,

    /// <summary>The plan's exercise slot is replaced, so every future session uses the new exercise.</summary>
    FutureWorkouts
}

public interface IPplExerciseSwapService
{
    /// <summary>Library exercises (catalog + the user's custom) that train the same muscle group, closest movement first.</summary>
    Task<List<ExerciseDefinition>> GetSwapOptionsAsync(int sessionExerciseId);

    Task<PplWeightSuggestion?> SwapAsync(int sessionExerciseId, int exerciseDefinitionId, PplSwapScope scope);

    /// <summary>The user's generic (non-cardio) accessories, likely name matches first, then most recently used.</summary>
    Task<List<PplAccessorySwapOption>> GetAccessorySwapOptionsAsync(int sessionExerciseId);

    /// <summary>Swaps to a generic accessory, starting from its heaviest working weight.</summary>
    Task<PplWeightSuggestion?> SwapToAccessoryAsync(int sessionExerciseId, int accessoryId, PplSwapScope scope);

    /// <summary>Library exercises and generic accessories that can be added to the session (not already in it).</summary>
    Task<PplAddExerciseOptions> GetAddExerciseOptionsAsync(int sessionId);

    /// <summary>
    /// Adds an exercise to this session only (e.g. ab work on leg day); the plan is unchanged. The suggested
    /// weight is the heaviest working weight for that exercise across programs, otherwise an estimate.
    /// </summary>
    Task<PplSessionExercise> AddExerciseAsync(int sessionId, PplAddExerciseRequest request);

    /// <summary>Removes an exercise that was added to this session (plan exercises can't be removed).</summary>
    Task RemoveAddedExerciseAsync(int sessionExerciseId);
}

public enum PplAddExerciseSource { Library, Accessory }

public sealed record PplAddExerciseRequest(PplAddExerciseSource Source, int SourceId, int Sets = 3, int RepsMin = 10, int RepsMax = 15);

public sealed record PplAddExerciseOptions(List<ExerciseDefinition> Exercises, List<PplAccessorySwapOption> Accessories);

public sealed record PplAccessorySwapOption(int AccessoryId, string Name, double? HeaviestWeight, int? Reps, DateTime? LastUsed, bool LikelyMatch)
{
    public string? Equipment { get; init; }
}

public class PplExerciseSwapService(
    AppDbContext db,
    ICurrentUserService userContext,
    IEstimatedStrengthService estimatedStrength,
    IWeightCalculator weightCalculator,
    IAccessoryService accessoryService) : IPplExerciseSwapService
{
    public async Task<List<ExerciseDefinition>> GetSwapOptionsAsync(int sessionExerciseId)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await db.PplSessionExercises
            .Include(e => e.ExerciseSlot).ThenInclude(s => s!.ExerciseDefinition)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId && e.Session.Program.UserId == userId);
        if (exercise?.ExerciseSlot is null) return [];

        var muscle = exercise.ExerciseSlot.MuscleGroup;
        var movement = exercise.ExerciseSlot.ExerciseDefinition?.MovementType;
        var options = await db.ExerciseDefinitions.AsNoTracking()
            .Where(d => d.PrimaryMuscle == muscle && (d.UserId == null || d.UserId == userId))
            .ToListAsync();

        return options
            .Where(d => !string.Equals(d.Name, exercise.ExerciseName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => movement is not null && string.Equals(d.MovementType, movement, StringComparison.OrdinalIgnoreCase))
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<PplWeightSuggestion?> SwapAsync(int sessionExerciseId, int exerciseDefinitionId, PplSwapScope scope)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await LoadSwappableExerciseAsync(sessionExerciseId, userId);

        var definition = await db.ExerciseDefinitions.AsNoTracking()
            .Include(d => d.ExerciseDefaults.Where(t => t.UserId == userId))
            .FirstOrDefaultAsync(d => d.Id == exerciseDefinitionId && (d.UserId == null || d.UserId == userId))
            ?? throw new InvalidOperationException("The selected exercise is unavailable.");

        var target = definition.ExerciseDefaults.SingleOrDefault();
        var isBodyweight = IsBodyweight(definition);
        var history = isBodyweight ? null : await GetHeaviestWeightAsync(exercise, userId, definition.Name);
        var seededWeight = history?.Weight;
        if (!isBodyweight && seededWeight is null)
        {
            var profile = await estimatedStrength.GetProfileAsync(userId);
            var oneRepMax = profile.GetOneRepMax(definition.Name);
            seededWeight = oneRepMax is > 0
                ? weightCalculator.RoundToNearest5(oneRepMax.Value / (1 + (target?.RepsMax ?? exercise.ExerciseSlot!.RepsMax) / 30.0))
                : null;
        }

        var barId = isBodyweight ? null : await PreviousBarAsync(userId, exercise.Session, definition.Name);
        ApplySwap(exercise, definition.Name, definition.Id, definition.PrimaryMuscle, isBodyweight, seededWeight, barId, scope, target);
        await db.SaveChangesAsync();
        return history;
    }

    public async Task<List<PplAccessorySwapOption>> GetAccessorySwapOptionsAsync(int sessionExerciseId)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await db.PplSessionExercises.AsNoTracking()
            .Include(e => e.Session)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId && e.Session.Program.UserId == userId);
        if (exercise is null) return [];

        var history = await WorkingWeightHistory.LoadAsync(db, userId, exercise.Session);
        return (await accessoryService.GetAllAccessoriesAsync())
            .Where(a => a.Category != AccessoryCategory.Cardio
                && !string.Equals(a.ExerciseDefinition?.Name ?? a.Name, exercise.ExerciseName, StringComparison.OrdinalIgnoreCase))
            .Select(a =>
            {
                var name = a.ExerciseDefinition?.Name ?? a.Name;
                var best = history.FindHeaviest(name);
                var likely = ExerciseNameMatcher.Score(exercise.ExerciseName, name) >= ExerciseNameMatcher.SuggestThreshold;
                return new PplAccessorySwapOption(a.Id, name, best?.Weight, best?.LoggedReps, best?.OccurredOn, likely)
                {
                    Equipment = a.ExerciseDefinition?.Equipment
                };
            })
            .OrderByDescending(o => o.LikelyMatch)
            .ThenByDescending(o => o.LastUsed.HasValue)
            .ThenByDescending(o => o.LastUsed)
            .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<PplWeightSuggestion?> SwapToAccessoryAsync(int sessionExerciseId, int accessoryId, PplSwapScope scope)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await LoadSwappableExerciseAsync(sessionExerciseId, userId);

        var accessory = await accessoryService.GetAccessoryAsync(accessoryId);
        if (accessory is null || !accessory.IsActive || accessory.Category == AccessoryCategory.Cardio)
            throw new InvalidOperationException("The selected accessory is unavailable.");

        var definition = accessory.ExerciseDefinition;
        var target = definition is null ? null : await db.ExerciseDefaults.FindAsync(userId, definition.Id);
        var name = definition?.Name ?? accessory.Name.Trim();
        var isBodyweight = IsBodyweight(definition);
        var history = isBodyweight ? null : await GetHeaviestWeightAsync(exercise, userId, name);
        var barId = isBodyweight ? null : await PreviousBarAsync(userId, exercise.Session, name);
        ApplySwap(exercise, name, definition?.Id, definition?.PrimaryMuscle ?? exercise.ExerciseSlot!.MuscleGroup,
            isBodyweight, history?.Weight, barId, scope, target);
        await db.SaveChangesAsync();
        return history;
    }

    private async Task<PplWeightSuggestion?> GetHeaviestWeightAsync(
        PplSessionExercise exercise, string userId, string name)
    {
        var history = await WorkingWeightHistory.LoadAsync(db, userId, exercise.Session);
        return history.FindHeaviest(name);
    }

    public async Task<PplAddExerciseOptions> GetAddExerciseOptionsAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var existing = await db.PplSessionExercises.AsNoTracking()
            .Where(e => e.PplSessionId == sessionId && e.Session.Program.UserId == userId)
            .Select(e => e.ExerciseName)
            .ToListAsync();
        var session = await db.PplSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is null)
            return new PplAddExerciseOptions([], []);

        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exercises = (await db.ExerciseDefinitions.AsNoTracking()
                .Include(d => d.ExerciseDefaults.Where(t => t.UserId == userId))
                .Where(d => d.UserId == null || d.UserId == userId)
                .ToListAsync())
            .Where(d => !taken.Contains(d.Name))
            .OrderBy(d => d.PrimaryMuscle)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var libraryNames = exercises.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Accessories that are library exercises are already listed above.
        var history = await WorkingWeightHistory.LoadAsync(db, userId, session);
        var accessories = (await accessoryService.GetAllAccessoriesAsync())
            .Where(a => a.Category != AccessoryCategory.Cardio && a.ExerciseDefinitionId is null
                && !taken.Contains(a.Name) && !libraryNames.Contains(a.Name))
            .Select(a =>
            {
                var best = history.FindHeaviest(a.Name);
                return new PplAccessorySwapOption(a.Id, a.Name, best?.Weight, best?.LoggedReps, best?.OccurredOn, false);
            })
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new PplAddExerciseOptions(exercises, accessories);
    }

    public async Task<PplSessionExercise> AddExerciseAsync(int sessionId, PplAddExerciseRequest request)
    {
        if (request.Sets is < 1 or > 20)
            throw new InvalidOperationException("Sets must be between 1 and 20.");
        if (request.RepsMin < 1 || request.RepsMax > PplSessionService.MaxReps || request.RepsMin > request.RepsMax)
            throw new InvalidOperationException($"Reps must be between 1 and {PplSessionService.MaxReps}, with the minimum no higher than the maximum.");

        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions
            .Include(s => s.Exercises)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId)
            ?? throw new InvalidOperationException("Session was not found.");
        if (session.Status == WorkoutStatus.Completed)
            throw new InvalidOperationException("Reopen the session before adding exercises.");

        string name;
        MuscleGroup? muscle;
        bool isBodyweight;
        ExerciseDefinition? definition;
        if (request.Source == PplAddExerciseSource.Library)
        {
            definition = await db.ExerciseDefinitions.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == request.SourceId && (d.UserId == null || d.UserId == userId))
                ?? throw new InvalidOperationException("The selected exercise is unavailable.");
            name = definition.Name;
        }
        else
        {
            var accessory = await accessoryService.GetAccessoryAsync(request.SourceId);
            if (accessory is null || !accessory.IsActive || accessory.Category == AccessoryCategory.Cardio)
                throw new InvalidOperationException("The selected accessory is unavailable.");
            definition = accessory.ExerciseDefinition;
            name = definition?.Name ?? accessory.Name.Trim();
        }
        muscle = definition?.PrimaryMuscle;
        isBodyweight = IsBodyweight(definition);

        if (session.Exercises.Any(e => string.Equals(e.ExerciseName, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"{name} is already in this session.");

        double? weight = null;
        if (!isBodyweight)
        {
            weight = (await WorkingWeightHistory.LoadAsync(db, userId, session)).FindHeaviest(name)?.Weight;
            if (weight is null && definition is not null && request.Source == PplAddExerciseSource.Library)
            {
                var profile = await estimatedStrength.GetProfileAsync(userId);
                var oneRepMax = profile.GetOneRepMax(definition.Name);
                weight = oneRepMax is > 0
                    ? weightCalculator.RoundToNearest5(oneRepMax.Value / (1 + request.RepsMax / 30.0))
                    : null;
            }
        }

        var exercise = new PplSessionExercise
        {
            PplSessionId = session.Id,
            ExerciseName = name,
            AddedMuscleGroup = muscle,
            AddedIsBodyweight = isBodyweight,
            SuggestedWeight = weight,
            BarId = isBodyweight ? null : await PreviousBarAsync(userId, session, name),
            OrderInSession = session.Exercises.Count == 0 ? 1 : session.Exercises.Max(e => e.OrderInSession) + 1
        };
        exercise.SetTargets(request.Sets, request.RepsMin, request.RepsMax);
        session.Exercises.Add(exercise);
        await db.SaveChangesAsync();
        return exercise;
    }

    public async Task RemoveAddedExerciseAsync(int sessionExerciseId)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await db.PplSessionExercises
            .Include(e => e.Session)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId && e.Session.Program.UserId == userId)
            ?? throw new InvalidOperationException("Exercise was not found.");
        if (exercise.PplExerciseSlotId is not null)
            throw new InvalidOperationException("Plan exercises can't be removed from a session.");
        if (exercise.Session.Status == WorkoutStatus.Completed)
            throw new InvalidOperationException("Reopen the session before removing exercises.");

        db.PplSessionExercises.Remove(exercise);
        await db.SaveChangesAsync();
    }

    private static bool IsBodyweight(ExerciseDefinition? definition) =>
        string.Equals(definition?.Equipment.Trim(), "Bodyweight", StringComparison.OrdinalIgnoreCase);

    private async Task<PplSessionExercise> LoadSwappableExerciseAsync(int sessionExerciseId, string userId)
    {
        var exercise = await db.PplSessionExercises
            .Include(e => e.Session)
            .Include(e => e.Sets)
            .Include(e => e.ExerciseSlot)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId && e.Session.Program.UserId == userId)
            ?? throw new InvalidOperationException("Exercise was not found.");
        if (exercise.ExerciseSlot is null)
            throw new InvalidOperationException("Exercises added to a session can't be swapped; remove it and add another instead.");
        if (exercise.Session.Status == WorkoutStatus.Completed)
            throw new InvalidOperationException("Reopen the session before swapping exercises.");
        if (exercise.Sets.Any(s => s.IsCompleted))
            throw new InvalidOperationException("Exercises with completed sets can't be swapped.");
        return exercise;
    }

    private async Task<int?> PreviousBarAsync(string userId, PplSession session, string name) =>
        (await PplSessionService.FindPreviousBarsAsync(db, userId, session, [name])).GetValueOrDefault(name);

    private static void ApplySwap(PplSessionExercise exercise, string name, int? definitionId, MuscleGroup muscle,
        bool isBodyweight, double? weight, int? barId, PplSwapScope scope, ExerciseDefault? target)
    {
        var slot = exercise.ExerciseSlot!;
        if (target is not null)
            target.ApplyTo(exercise);
        else if (exercise.IsOneOffSwap)
            exercise.SetTargets(slot.TargetSets, slot.RepsMin, slot.RepsMax);

        if (scope == PplSwapScope.FutureWorkouts)
        {
            target?.ApplyTo(slot);
            slot.ExerciseName = name;
            slot.ExerciseDefinitionId = definitionId;
            slot.MuscleGroup = muscle;
            slot.IsBodyweight = isBodyweight;
            slot.StartingWeight = weight;
            slot.CurrentWeight = weight;
            slot.BarId = barId;
            if (isBodyweight) slot.ProgressionIncrement = 0;
            else if (slot.ProgressionIncrement <= 0) slot.ProgressionIncrement = 2.5;
        }

        exercise.ExerciseName = name;
        exercise.AddedIsBodyweight = isBodyweight;
        exercise.PreviousHeaviestWeight = null;
        exercise.PreviousProgressionSet = null;
        exercise.SuggestedWeight = weight;
        exercise.BarId = barId;
        foreach (var set in exercise.Sets)
        {
            set.ActualWeight = null;
            set.ActualReps = null;
        }
    }
}
