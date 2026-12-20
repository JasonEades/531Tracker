using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed record PplWeightSuggestion(double Weight, int? LoggedReps, DateTime OccurredOn, string Source);

/// <summary>Heaviest working weights across programs. Recency only breaks ties.</summary>
internal sealed class WorkingWeightHistory
{
    private sealed record LoggedSet(string Name, double Weight, int? Reps, DateTime Date, string Source, int SessionId)
    {
        public int Sets { get; init; } = 1;
        public string? Notes { get; init; }
    }

    private readonly List<LoggedSet> best;
    private readonly Dictionary<string, string> aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LoggedSet> byExercise = new(StringComparer.Ordinal);

    private WorkingWeightHistory(IEnumerable<LoggedSet> sets, IEnumerable<(string Name, string Equipment)> definitions)
    {
        // Only merge an equipment prefix when the catalog confirms it belongs to the movement.
        // For example, "Cable Tricep Pushdown" and "Tricep Pushdown" share the same cable load.
        foreach (var (name, equipment) in definitions)
            aliases.TryAdd(MovementKey($"{equipment} {name}"), MovementKey(name));

        best = sets.Where(s => PplSessionService.IsValidWeight(s.Weight))
            .GroupBy(s => (s.Name, s.Source, s.SessionId, s.Date, s.Weight))
            .Select(g => g.MaxBy(s => s.Reps)! with { Sets = g.Sum(s => s.Sets) })
            .OrderByDescending(s => s.Weight).ThenByDescending(s => s.Date).ThenByDescending(s => s.SessionId)
            .DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var set in best)
            byExercise.TryAdd(Key(set.Name), set);
    }

    public static Task<WorkingWeightHistory> LoadAsync(AppDbContext db, string userId, PplSession session) =>
        LoadAsync(db, userId, session.OccurredOn, session.Id);

    public static async Task<WorkingWeightHistory> LoadAsync(AppDbContext db, string userId,
        DateTime? through = null, int? beforeSessionId = null)
    {
        var day = (through ?? DateTime.UtcNow).Date;
        var end = day.AddDays(1);
        // A finished workout with no checked sets can still contain manually entered weights.
        var sets = await db.PplSessionSets.AsNoTracking()
            .Where(s => !s.IsExtraVolume && s.ActualWeight >= 0 && s.ActualReps != 0
                && (s.IsCompleted || (s.SessionExercise.Session.Status == WorkoutStatus.Completed
                    && !s.SessionExercise.Sets.Any(other => !other.IsExtraVolume && other.IsCompleted && other.ActualWeight != null)))
                && !s.SessionExercise.Session.IsSkipped && s.SessionExercise.Session.Program.UserId == userId
                && s.SessionExercise.Session.OccurredOn < end
                && (beforeSessionId == null || s.SessionExercise.Session.OccurredOn < day || s.SessionExercise.PplSessionId < beforeSessionId))
            .Select(s => new LoggedSet(s.SessionExercise.ExerciseName, s.ActualWeight!.Value, s.ActualReps,
                s.SessionExercise.Session.OccurredOn, s.SessionExercise.Session.Program.Split == TrainingSplit.FullBody
                    ? PplProgram.FullBodyName : "PPL", s.SessionExercise.PplSessionId))
            .ToListAsync();

        sets.AddRange(await db.WorkoutSets.AsNoTracking()
            .Where(s => s.Workout.Week.Cycle.UserId == userId && !s.Workout.IsSkipped && s.Workout.OccurredOn < end
                && s.IsCompleted && s.SetType != SetType.Warmup && s.ActualWeight > 0 && s.ActualReps > 0)
            .Select(s => new LoggedSet(s.Lift.Name, s.ActualWeight!.Value, s.ActualReps, s.Workout.OccurredOn, "5/3/1", s.WorkoutId))
            .ToListAsync());

        sets.AddRange(await db.AdditionalStrengthSets.AsNoTracking()
            .Where(s => s.Weight > 0 && s.Reps > 0 && s.Exercise.Session.OccurredOn < end
                && (s.Exercise.Session.Week!.Cycle.UserId == userId || s.Exercise.Session.Cycle!.UserId == userId
                    || s.Exercise.Session.PplWeek!.Program.UserId == userId))
            .Select(s => new LoggedSet(s.Exercise.ExerciseName, s.Weight!.Value, s.Reps,
                s.Exercise.Session.OccurredOn, "Additional", s.Exercise.AdditionalSessionId))
            .ToListAsync());

        var accessories = await LoadAccessoriesAsync(db, userId, end);
        sets.AddRange(accessories.Select(a => new LoggedSet(a.Name, a.Weight, a.Reps, a.LastUsed, "Accessory", a.AccessoryId)
            { Sets = a.Sets, Notes = a.Notes }));
        var definitions = await db.ExerciseDefinitions.AsNoTracking()
            .Where(d => (d.UserId == null || d.UserId == userId)
                && (d.Equipment == "Cable" || d.Equipment == "Barbell" || d.Equipment == "Dumbbell" || d.Equipment == "Machine"))
            .OrderByDescending(d => d.UserId != null)
            .Select(d => new { d.Name, d.Equipment })
            .ToListAsync();
        return new WorkingWeightHistory(sets, definitions.Select(d => (d.Name, d.Equipment)));
    }

    internal static async Task<List<AccessoryWeightOption>> LoadAccessoriesAsync(
        AppDbContext db, string userId, DateTime end)
    {
        var workoutRows = await db.WorkoutAccessories.AsNoTracking()
            .Where(w => w.Weight > 0 && w.Weight <= PplSessionService.MaxWeight && w.Reps > 0
                && w.IsCompleted && !w.Workout.IsSkipped && w.Workout.OccurredOn < end
                && w.Workout.Week.Cycle.UserId == userId
                && (w.Accessory.UserId == null || w.Accessory.UserId == userId)
                && w.Accessory.Category != AccessoryCategory.Cardio)
            .Select(w => new { w.AccessoryId, w.Accessory.ExerciseDefinitionId, Name = w.Accessory.ExerciseDefinition != null ? w.Accessory.ExerciseDefinition.Name : w.Accessory.Name, w.Weight, w.Reps, w.Sets, w.Notes, Date = w.Workout.OccurredOn, w.Id })
            .ToListAsync();

        // Older versions wrote a history row even for planned accessories. When a workout
        // entry exists, use its completion status, workout date and notes instead of the copy.
        var historyRows = await db.AccessoryHistory.AsNoTracking()
            .Where(h => h.Weight > 0 && h.Weight <= PplSessionService.MaxWeight && h.Reps > 0 && h.UserId == userId && h.RecordedAt < end
                && !db.WorkoutAccessories.Any(w => w.Workout.Week.Cycle.UserId == userId
                    && w.AccessoryId == h.AccessoryId && w.Weight == h.Weight && w.Reps == h.Reps)
                && (h.Accessory.UserId == null || h.Accessory.UserId == userId)
                && h.Accessory.Category != AccessoryCategory.Cardio)
            .Select(h => new { h.AccessoryId, h.Accessory.ExerciseDefinitionId, Name = h.Accessory.ExerciseDefinition != null ? h.Accessory.ExerciseDefinition.Name : h.Accessory.Name, h.Weight, h.Reps, h.Sets, Notes = (string?)null, Date = h.RecordedAt, h.Id })
            .ToListAsync();

        // Accessories linked to the same library exercise are one exercise.
        return workoutRows.Concat(historyRows)
            .GroupBy(r => r.ExerciseDefinitionId is int definitionId ? $"d:{definitionId}" : $"a:{r.AccessoryId}")
            .Select(g => g.OrderByDescending(r => r.Weight).ThenByDescending(r => r.Date).ThenByDescending(r => r.Id).First())
            .Select(r => new AccessoryWeightOption(r.AccessoryId, r.Name, r.Weight, r.Reps, r.Date) { Sets = r.Sets, Notes = r.Notes })
            .OrderBy(o => o.Name)
            .ToList();
    }

    private static string MovementKey(string name)
    {
        // Equal token sets are the exact matches recognized by ExerciseNameMatcher.Score.
        var tokens = ExerciseNameMatcher.Tokenize(name);
        if (EstimatedStrengthProfile.MainLiftNameType(string.Join(" ", tokens)) is { } lift)
            return $"lift:{lift}";
        return tokens.Count == 0 ? ExerciseHistoryService.BuildKey(name)
            : string.Join(" ", tokens.Distinct().Order(StringComparer.Ordinal));
    }

    private string Key(string name)
    {
        var key = MovementKey(name);
        return aliases.GetValueOrDefault(key, key);
    }

    private LoggedSet? Find(string name) => byExercise.GetValueOrDefault(Key(name));

    public PplWeightSuggestion? FindHeaviest(string name)
    {
        // A less certain accessory match is only a fallback when the exercise has no record.
        var set = Find(name) ?? best.Where(s => s.Source == "Accessory")
            .Select(s => (Set: s, Score: ExerciseNameMatcher.Score(name, s.Name)))
            .Where(m => m.Score >= ExerciseNameMatcher.AutoMatchThreshold)
            .OrderByDescending(m => m.Score)
            .Select(m => m.Set)
            .FirstOrDefault();
        return set is null ? null : new PplWeightSuggestion(set.Weight, set.Reps, set.Date, set.Source);
    }

    public AccessoryUsageSuggestion? SuggestAccessory(string name)
    {
        var set = Find(name);
        if (set is null) return null;
        return new AccessoryUsageSuggestion
        {
            Weight = set.Weight, Reps = set.Reps ?? 10, Sets = set.Sets, Notes = set.Notes,
            LastPerformed = set.Date, Source = set.Source == "Accessory" ? null : set.Source
        };
    }
}
