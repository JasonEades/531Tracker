using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public interface IPplSessionService
{
    Task<PplSession?> GetSessionWithDetailsAsync(int sessionId);
    Task StartSessionAsync(int sessionId);
    Task CompleteSessionAsync(int sessionId);
    Task ReopenSessionAsync(int sessionId);
    /// <summary>
    /// Closes an open session without training it (e.g. injury): clears any logged sets, restores plan weights it
    /// carried forward, and counts toward the week so the rotation moves on. A skip also holds the next session's weight.
    /// </summary>
    Task SkipSessionAsync(int sessionId);
    Task UpdateSessionDateAsync(int sessionId, DateTime occurredOn);
    Task UpdateRestSecondsAsync(int sessionId, int restSeconds);
    Task UpdateSessionNotesAsync(int sessionId, string? notes);
    Task UpdateSetAsync(int setId, double? actualWeight, int? actualReps, bool isCompleted, bool weightEdited = false);
    Task<IReadOnlyList<int>> UpdateSetWeightAsync(int setId, double weight);
    /// <summary>Removes a set from an open session (at least one set must remain) and renumbers the rest.</summary>
    Task<bool> RemoveSetAsync(int setId);
    /// <summary>Appends an extra volume set to an open session exercise, copying the last set's target reps and weight.</summary>
    Task<PplSessionSet?> AddSetAsync(int sessionExerciseId);
    Task SetStartingWeightAsync(int exerciseSlotId, double weight);
    /// <summary>Sets equipment for plate loading (null = automatic) and remembers the choice for the plan exercise.</summary>
    Task SetExerciseBarAsync(int sessionExerciseId, int? barId);
    Task<List<PplSession>> GetSessionHistoryAsync(int programId, int take = 30);
    /// <summary>
    /// For each exercise in the session (keyed by session-exercise id), the completed sets (keyed by set number)
    /// from the most recent earlier PPL session of the user that included an exercise with the same name.
    /// </summary>
    Task<Dictionary<int, Dictionary<int, PplPreviousSet>>> GetPreviousSetsAsync(int sessionId);
    Task<Dictionary<int, PplPreviousSet>> GetPreviousProgressionSetsAsync(int sessionId);
    /// <summary>
    /// For each exercise in the session (keyed by session-exercise id), the most recent earlier completed PPL set
    /// for every distinct (set number, weight) pair, so a set can show the reps last achieved at the same weight.
    /// </summary>
    Task<Dictionary<int, IReadOnlyList<PplPreviousSet>>> GetSameWeightPreviousSetsAsync(int sessionId);
}

public class PplSessionService(AppDbContext db, ICurrentUserService userContext) : IPplSessionService
{
    public const double MaxWeight = 2000;
    /// <summary>Weight added to the next session's suggestion after every target rep was hit on the final working set.</summary>
    public const double ProgressionStep = 5;

    /// <summary>
    /// The final working set when it was completed at a positive weight and reached its target reps. The next session adds
    /// <see cref="ProgressionStep"/> next session; otherwise null.
    /// </summary>
    public static PplSessionSet? FinalSetHitAllReps(IEnumerable<PplSessionSet> sets)
    {
        var final = sets.Where(s => !s.IsExtraVolume).MaxBy(s => s.SetNumber);
        return final is { IsCompleted: true, ActualWeight: > 0, ActualReps: int reps }
            && reps >= final.TargetReps ? final : null;
    }
    public const int MaxReps = 100;

    public static bool IsValidWeight(double weight) => double.IsFinite(weight) && weight is >= 0 and <= MaxWeight;
    public static bool IsValidReps(int reps) => reps is >= 0 and <= MaxReps;

    public async Task<PplSession?> GetSessionWithDetailsAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions
            .Include(s => s.Program)
            .Include(s => s.DayTemplate)
            .Include(s => s.Week)
            .Include(s => s.Exercises.OrderBy(e => e.OrderInSession))
                .ThenInclude(e => e.ExerciseSlot)
                    .ThenInclude(s => s!.Lift)
            .Include(s => s.Exercises)
                .ThenInclude(e => e.ExerciseSlot)
                    .ThenInclude(s => s!.ExerciseDefinition)
            .Include(s => s.Exercises)
                .ThenInclude(e => e.Sets.OrderBy(s => s.SetNumber))
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is not null)
            await ResolveDefaultLoadingTypesAsync(userId, session.Exercises);
        return session;
    }

    public async Task StartSessionAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions.Include(s => s.Program)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is not null && session.Status == WorkoutStatus.NotStarted)
        {
            session.Status = WorkoutStatus.InProgress;
            session.StartedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
    }

    public async Task UpdateSessionDateAsync(int sessionId, DateTime occurredOn)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions.Include(s => s.Program)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is null) return;

        session.OccurredOn = DateTime.SpecifyKind(occurredOn.Date, DateTimeKind.Utc);
        await db.SaveChangesAsync();
    }

    public async Task UpdateRestSecondsAsync(int sessionId, int restSeconds)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions.Include(s => s.Program)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is null) return;

        session.RestSeconds = Math.Clamp(restSeconds, 0, 600);
        await db.SaveChangesAsync();
    }

    public async Task UpdateSessionNotesAsync(int sessionId, string? notes)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions.Include(s => s.Program)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is null) return;

        session.Notes = notes;
        await db.SaveChangesAsync();
    }

    public async Task SetStartingWeightAsync(int exerciseSlotId, double weight)
    {
        if (weight <= 0 || !IsValidWeight(weight)) return;

        var userId = await userContext.GetUserIdAsync();
        var slot = await db.PplExerciseSlots
            .Include(s => s.DayTemplate)
            .ThenInclude(d => d.Program)
            .FirstOrDefaultAsync(s => s.Id == exerciseSlotId && s.DayTemplate.Program.UserId == userId);
        if (slot is not null)
        {
            slot.StartingWeight ??= weight;
            slot.CurrentWeight ??= weight;
            await db.SaveChangesAsync();
        }
    }

    public async Task CompleteSessionAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions
            .Include(s => s.Exercises)
                .ThenInclude(e => e.Sets)
            .Include(s => s.Exercises)
                .ThenInclude(e => e.ExerciseSlot)
                    .ThenInclude(s => s!.ExerciseDefinition)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is not null)
        {
            var usesAutomaticEquipment = session.Exercises.Where(e => e.BarId is null && !e.EffectiveIsBodyweight
                && e.Sets.Any(s => s.IsCompleted || s.ActualReps != null || s.ActualWeight != null)).ToList();
            await CaptureAutomaticEquipmentAsync(userId, usesAutomaticEquipment);
            session.Status = WorkoutStatus.Completed;
            session.CompletedAt = DateTime.UtcNow;
            foreach (var exercise in session.Exercises)
                CarryWeightForward(exercise);
            await db.SaveChangesAsync();
        }
    }

    public async Task ReopenSessionAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions.Include(s => s.Program)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is not null && session.Status == WorkoutStatus.Completed)
        {
            session.Status = WorkoutStatus.InProgress;
            session.CompletedAt = null;
            session.IsSkipped = false;
            await db.SaveChangesAsync();
        }
    }

    public async Task SkipSessionAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var session = await db.PplSessions
            .Include(s => s.Exercises)
                .ThenInclude(e => e.Sets)
            .Include(s => s.Exercises)
                .ThenInclude(e => e.ExerciseSlot)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.Program.UserId == userId);
        if (session is null || session.Status == WorkoutStatus.Completed) return;

        var changedExercises = session.Exercises.Where(e => e.ExerciseSlot is { IsBodyweight: false }
            && !e.IsOneOffSwap && e.Sets.Any(s => !s.IsExtraVolume && s.ActualWeight != null)).ToList();
        var previousWeights = await FindPreviousWorkingWeightsAsync(db, userId, session.PplProgramId, session.Id,
            session.OccurredOn, changedExercises.Select(e => e.ExerciseName));
        foreach (var exercise in changedExercises)
        {
            exercise.ExerciseSlot!.CurrentWeight = previousWeights.GetValueOrDefault(exercise.ExerciseName)?.Weight
                ?? exercise.SuggestedWeight;
        }

        foreach (var set in session.Exercises.SelectMany(e => e.Sets))
        {
            set.IsCompleted = false;
            set.ActualWeight = null;
            set.ActualReps = null;
        }
        session.Status = WorkoutStatus.Completed;
        session.IsSkipped = true;
        session.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    public async Task UpdateSetAsync(int setId, double? actualWeight, int? actualReps, bool isCompleted, bool weightEdited = false)
    {
        if (actualWeight is double w && !IsValidWeight(w))
            throw new ArgumentOutOfRangeException(nameof(actualWeight), $"Weight must be between 0 and {MaxWeight}.");
        if (actualReps is int r && !IsValidReps(r))
            throw new ArgumentOutOfRangeException(nameof(actualReps), $"Reps must be between 0 and {MaxReps}.");

        var userId = await userContext.GetUserIdAsync();
        var set = await db.PplSessionSets
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.Sets)
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.ExerciseSlot)
                    .ThenInclude(s => s!.ExerciseDefinition)
            .FirstOrDefaultAsync(s => s.Id == setId && s.SessionExercise.Session.Program.UserId == userId);
        if (set is not null)
        {
            var exercise = set.SessionExercise;
            if (exercise.BarId is null && (isCompleted || actualReps.HasValue) && !exercise.EffectiveIsBodyweight)
                await CaptureAutomaticEquipmentAsync(userId, [exercise]);
            if (weightEdited && actualWeight is double weight && !exercise.EffectiveIsBodyweight)
            {
                foreach (var target in IncludingRemainingSets(set))
                    target.ActualWeight = weight;

                if (weight > 0 && !set.IsExtraVolume && !exercise.IsOneOffSwap
                    && exercise.SuggestedWeight is null && exercise.ExerciseSlot is { } slot)
                {
                    slot.StartingWeight ??= weight;
                    slot.CurrentWeight ??= weight;
                }
            }
            set.ActualWeight = actualWeight;
            set.ActualReps = actualReps;
            set.IsCompleted = isCompleted;
            if (!set.IsExtraVolume)
                CarryWeightForward(set.SessionExercise);
            await db.SaveChangesAsync();
        }
    }

    private static IEnumerable<PplSessionSet> IncludingRemainingSets(PplSessionSet set) =>
        set.SessionExercise.Sets.Where(target => target.Id == set.Id || (target.SetNumber > set.SetNumber && !target.IsCompleted));

    /// <summary>
    /// Carries forward the weight of the last working set
    /// (completed sets first, otherwise any set with an entered weight) — so the next session starts from it.
    /// Adjusting mid-session (e.g. 30 → 45 → 55) carries the final 55 forward, up or down.
    /// Weights here only change through the user's own edits; the +5 after hitting every rep on the final set is
    /// applied as the next session's suggestion (see PplProgramService) and only sticks once that weight is logged.
    /// One-off swaps and bodyweight exercises leave the plan untouched.
    /// </summary>
    private static void CarryWeightForward(PplSessionExercise exercise)
    {
        var slot = exercise.ExerciseSlot;
        if (slot is null || slot.IsBodyweight || exercise.IsOneOffSwap)
            return;

        if (LastWorkingSet(exercise.Sets, allowUnchecked: true) is { } working)
            slot.CurrentWeight = working.ActualWeight;
    }

    private static PplSessionSet? LastWorkingSet(IEnumerable<PplSessionSet> sets, bool allowUnchecked) =>
        sets.Where(s => !s.IsExtraVolume && s.ActualWeight >= 0 && (s.IsCompleted || allowUnchecked))
            .OrderByDescending(s => s.IsCompleted)
            .ThenByDescending(s => s.SetNumber)
            .FirstOrDefault();

    public async Task<bool> RemoveSetAsync(int setId)
    {
        var userId = await userContext.GetUserIdAsync();
        var set = await db.PplSessionSets
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.Sets)
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.ExerciseSlot)
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.Session)
            .FirstOrDefaultAsync(s => s.Id == setId && s.SessionExercise.Session.Program.UserId == userId);
        if (set is null) return false;

        var exercise = set.SessionExercise;
        if (exercise.Session.Status == WorkoutStatus.Completed)
            throw new InvalidOperationException("Reopen the session to change its sets.");
        if (exercise.Sets.Count <= 1)
            throw new InvalidOperationException("An exercise needs at least one set.");

        exercise.Sets.Remove(set);
        db.PplSessionSets.Remove(set);
        var number = 1;
        foreach (var remaining in exercise.Sets.OrderBy(s => s.SetNumber))
            remaining.SetNumber = number++;
        if (!set.IsExtraVolume)
        {
            exercise.TargetSets = exercise.Sets.Count(s => !s.IsExtraVolume);
            CarryWeightForward(exercise);
        }
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<PplSessionSet?> AddSetAsync(int sessionExerciseId)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await db.PplSessionExercises
            .Include(e => e.Sets)
            .Include(e => e.Session)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId && e.Session.Program.UserId == userId);
        if (exercise is null) return null;
        if (exercise.Session.Status == WorkoutStatus.Completed)
            throw new InvalidOperationException("Reopen the session to change its sets.");

        var last = exercise.Sets.OrderBy(s => s.SetNumber).LastOrDefault();
        var set = new PplSessionSet
        {
            PplSessionExerciseId = exercise.Id,
            SetNumber = (last?.SetNumber ?? 0) + 1,
            IsExtraVolume = true,
            TargetReps = last?.TargetReps ?? exercise.RepsMax,
            ActualWeight = last?.ActualWeight
        };
        exercise.Sets.Add(set);
        await db.SaveChangesAsync();
        return set;
    }

    private sealed record SessionExerciseRef(int Id, string ExerciseName);
    private sealed record CurrentSessionRef(int Id, DateTime OccurredOn, List<SessionExerciseRef> Exercises);
    private sealed record EarlierSetRow(string Name, int SessionId, DateTime OccurredOn, int SetNumber, int Reps, double? ActualWeight);
    internal sealed record PreviousWorkingWeight(double Weight, PplPreviousSet? ProgressionSet);

    public async Task<Dictionary<int, PplPreviousSet>> GetPreviousProgressionSetsAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var current = await db.PplSessions
            .Where(s => s.Id == sessionId && s.Program.UserId == userId)
            .Select(s => new
            {
                s.Id, s.PplProgramId, s.OccurredOn,
                Exercises = s.Exercises.Where(e => e.PplExerciseSlotId != null)
                    .Select(e => new SessionExerciseRef(e.Id, e.ExerciseName)).ToList()
            })
            .FirstOrDefaultAsync();
        if (current is null || current.Exercises.Count == 0)
            return [];

        var byName = await FindPreviousWorkingWeightsAsync(db, userId, current.PplProgramId, current.Id, current.OccurredOn,
            current.Exercises.Select(e => e.ExerciseName));
        return current.Exercises
            .Select(e => (e.Id, Set: byName.GetValueOrDefault(e.ExerciseName)?.ProgressionSet))
            .Where(e => e.Set is not null)
            .ToDictionary(e => e.Id, e => e.Set!);
    }

    internal static async Task<Dictionary<string, PreviousWorkingWeight>> FindPreviousWorkingWeightsAsync(
        AppDbContext db, string userId, int programId, int? beforeSessionId, DateTime occurredOn, IEnumerable<string> exerciseNames)
    {
        var names = exerciseNames.Select(n => n.ToLowerInvariant()).Distinct().ToList();
        if (names.Count == 0) return new(StringComparer.OrdinalIgnoreCase);

        var earlier = await db.PplSessionExercises.AsNoTracking()
            .Where(e => e.Session.Program.UserId == userId
                && e.Session.PplProgramId == programId
                && (e.Session.OccurredOn < occurredOn
                    || (e.Session.OccurredOn == occurredOn && (beforeSessionId == null || e.PplSessionId < beforeSessionId)))
                && names.Contains(e.ExerciseName.ToLower())
                && (e.Session.IsSkipped || e.Sets.Any(s => !s.IsExtraVolume && s.ActualWeight >= 0
                    && (s.IsCompleted || e.Session.Status == WorkoutStatus.Completed))))
            .Select(e => new
            {
                e.ExerciseName, e.Session.OccurredOn, e.PplSessionId, e.Session.IsSkipped, e.Session.Status,
                Sets = e.Sets.Where(s => !s.IsExtraVolume).ToList()
            })
            .ToListAsync();

        var result = new Dictionary<string, PreviousWorkingWeight>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in earlier.GroupBy(e => e.ExerciseName, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderByDescending(e => e.OccurredOn).ThenByDescending(e => e.PplSessionId).ToList();
            var lastTrained = ordered.FirstOrDefault(e => !e.IsSkipped);
            if (lastTrained is null) continue;

            var lastSet = LastWorkingSet(lastTrained.Sets, allowUnchecked: lastTrained.Status == WorkoutStatus.Completed);
            if (lastSet?.ActualWeight is not double weight) continue;

            var progression = !ordered[0].IsSkipped && FinalSetHitAllReps(lastTrained.Sets) is { ActualReps: int reps } final
                ? new PplPreviousSet(final.SetNumber, reps, weight, lastTrained.OccurredOn)
                : null;
            result[group.Key] = new PreviousWorkingWeight(weight, progression);
        }
        return result;
    }

    /// <summary>Loads the owned session and every completed set of the same-named exercises from earlier PPL sessions.</summary>
    private async Task<(string UserId, CurrentSessionRef? Current, List<EarlierSetRow> Rows)> LoadEarlierPplSetsAsync(int sessionId)
    {
        var userId = await userContext.GetUserIdAsync();
        var current = await db.PplSessions
            .Where(s => s.Id == sessionId && s.Program.UserId == userId)
            .Select(s => new CurrentSessionRef(
                s.Id,
                s.OccurredOn,
                s.Exercises.Select(e => new SessionExerciseRef(e.Id, e.ExerciseName)).ToList()))
            .FirstOrDefaultAsync();
        if (current is null || current.Exercises.Count == 0)
            return (userId, null, []);

        var names = current.Exercises.Select(e => e.ExerciseName.ToLower()).Distinct().ToList();
        var rows = await db.PplSessionSets
            .Where(s => s.IsCompleted && s.ActualReps != null
                && s.SessionExercise.Session.Program.UserId == userId
                && s.SessionExercise.PplSessionId != current.Id
                && (s.SessionExercise.Session.OccurredOn < current.OccurredOn
                    || (s.SessionExercise.Session.OccurredOn == current.OccurredOn && s.SessionExercise.PplSessionId < current.Id))
                && names.Contains(s.SessionExercise.ExerciseName.ToLower()))
            .Select(s => new EarlierSetRow(
                s.SessionExercise.ExerciseName,
                s.SessionExercise.PplSessionId,
                s.SessionExercise.Session.OccurredOn,
                s.SetNumber,
                s.ActualReps!.Value,
                s.ActualWeight))
            .ToListAsync();
        return (userId, current, rows);
    }

    public async Task<Dictionary<int, IReadOnlyList<PplPreviousSet>>> GetSameWeightPreviousSetsAsync(int sessionId)
    {
        var (_, current, rows) = await LoadEarlierPplSetsAsync(sessionId);
        if (current is null || rows.Count == 0)
            return [];

        var byName = rows
            .GroupBy(r => r.Name.ToLowerInvariant())
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<PplPreviousSet>)g
                    .GroupBy(r => (r.SetNumber, r.ActualWeight))
                    .Select(sg => sg.OrderByDescending(r => r.OccurredOn).ThenByDescending(r => r.SessionId).First())
                    .Select(r => new PplPreviousSet(r.SetNumber, r.Reps, r.ActualWeight, r.OccurredOn))
                    .OrderBy(p => p.SetNumber)
                    .ThenByDescending(p => p.OccurredOn)
                    .ToList());

        return current.Exercises
            .Where(e => byName.ContainsKey(e.ExerciseName.ToLowerInvariant()))
            .ToDictionary(e => e.Id, e => byName[e.ExerciseName.ToLowerInvariant()]);
    }

    public async Task<Dictionary<int, Dictionary<int, PplPreviousSet>>> GetPreviousSetsAsync(int sessionId)
    {
        var (userId, current, rows) = await LoadEarlierPplSetsAsync(sessionId);
        if (current is null)
            return [];

        var latestByName = rows
            .GroupBy(r => r.Name.ToLowerInvariant())
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var latest = g.OrderByDescending(r => r.OccurredOn).ThenByDescending(r => r.SessionId).First();
                    return g.Where(r => r.SessionId == latest.SessionId)
                        .GroupBy(r => r.SetNumber)
                        .ToDictionary(sg => sg.Key, sg =>
                        {
                            var r = sg.First();
                            return new PplPreviousSet(r.SetNumber, r.Reps, r.ActualWeight, r.OccurredOn);
                        });
                });

        var result = current.Exercises
            .Where(e => latestByName.ContainsKey(e.ExerciseName.ToLowerInvariant()))
            .ToDictionary(e => e.Id, e => latestByName[e.ExerciseName.ToLowerInvariant()]);

        // Never trained in PPL: fall back to the latest earlier session from any program (5/3/1 accessories,
        // main lifts, additional work), matching close names too.
        var missing = current.Exercises.Where(e => !result.ContainsKey(e.Id)).ToList();
        if (missing.Count == 0) return result;

        var currentKey = $"ppl:s{current.Id}";
        var observations = (await ExerciseObservations.LoadAsync(db, userId, new WeightCalculator()))
            .Where(o => o.SessionKey != currentKey && o.Date <= current.OccurredOn)
            .ToList();
        foreach (var exercise in missing)
        {
            var latest = ExerciseObservations.Latest(observations, exercise.ExerciseName);
            if (latest is null) continue;
            result[exercise.Id] = latest.Sets
                .Select((set, index) => new PplPreviousSet(index + 1, set.Reps, set.Weight, set.Date, latest.Source))
                .ToDictionary(set => set.SetNumber);
        }

        return result;
    }

    /// <summary>
    /// Sets a set's weight and carries it forward to every later, not-yet-completed set of the same exercise.
    /// Returns the ids of all sets whose weight was changed.
    /// </summary>
    public async Task<IReadOnlyList<int>> UpdateSetWeightAsync(int setId, double weight)
    {
        if (!IsValidWeight(weight))
            throw new ArgumentOutOfRangeException(nameof(weight), $"Weight must be between 0 and {MaxWeight}.");

        var userId = await userContext.GetUserIdAsync();
        var set = await db.PplSessionSets
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.Sets)
            .Include(s => s.SessionExercise)
                .ThenInclude(e => e.ExerciseSlot)
            .FirstOrDefaultAsync(s => s.Id == setId && s.SessionExercise.Session.Program.UserId == userId);
        if (set is null)
            return [];

        var updated = new List<int>();
        foreach (var target in IncludingRemainingSets(set))
        {
            target.ActualWeight = weight;
            updated.Add(target.Id);
        }
        if (!set.IsExtraVolume)
            CarryWeightForward(set.SessionExercise);
        await db.SaveChangesAsync();
        return updated;
    }

    public async Task SetExerciseBarAsync(int sessionExerciseId, int? barId)
    {
        var userId = await userContext.GetUserIdAsync();
        var exercise = await db.PplSessionExercises
            .Include(e => e.ExerciseSlot)
            .FirstOrDefaultAsync(e => e.Id == sessionExerciseId && e.Session.Program.UserId == userId)
            ?? throw new InvalidOperationException("Exercise was not found.");
        if (barId is int id && !await db.Bars.AnyAsync(b => b.Id == id && b.UserId == userId))
            throw new InvalidOperationException("The selected equipment is unavailable.");

        exercise.BarId = barId;
        // Remember the bar for future sessions of the plan exercise, but not for a one-off swap or added exercise.
        if (exercise.ExerciseSlot is not null && !exercise.IsOneOffSwap)
            exercise.ExerciseSlot.BarId = barId;
        await db.SaveChangesAsync();
    }

    private Task<int?> GetDefaultBarIdAsync(string userId) => db.Bars
        .Where(b => b.UserId == userId && b.LoadingType == LoadingType.Barbell)
        .OrderByDescending(b => b.IsDefault).ThenBy(b => b.Weight).ThenBy(b => b.Id)
        .Select(b => (int?)b.Id).FirstOrDefaultAsync();

    private async Task CaptureAutomaticEquipmentAsync(string userId, IReadOnlyCollection<PplSessionExercise> exercises)
    {
        if (exercises.Count == 0) return;

        await ResolveDefaultLoadingTypesAsync(userId, exercises);
        if (exercises.All(e => e.DefaultLoadingType is null))
        {
            var defaultBarId = await GetDefaultBarIdAsync(userId);
            foreach (var exercise in exercises)
                exercise.BarId = defaultBarId;
            return;
        }

        var bars = await PlateCalculatorService.GetBarsForUserAsync(db, userId);
        foreach (var exercise in exercises)
            exercise.BarId = bars.FirstOrDefault(b => b.LoadingType == exercise.DefaultLoadingType)?.Id ?? bars[0].Id;
    }

    private async Task ResolveDefaultLoadingTypesAsync(string userId, IEnumerable<PplSessionExercise> exercises)
    {
        var needsCatalogMatch = new List<PplSessionExercise>();
        foreach (var exercise in exercises.Where(e => !e.EffectiveIsBodyweight))
        {
            var definition = exercise.IsOneOffSwap ? null : exercise.ExerciseSlot?.ExerciseDefinition;
            exercise.DefaultLoadingType = ExerciseLoadingDefaults.For(exercise.ExerciseName, definition?.Equipment);
            if (exercise.DefaultLoadingType is null && definition is null)
                needsCatalogMatch.Add(exercise);
        }
        if (needsCatalogMatch.Count == 0) return;

        var names = needsCatalogMatch.Select(e => e.ExerciseName.Trim().ToLowerInvariant()).Distinct().ToList();
        var matches = await db.ExerciseDefinitions.AsNoTracking()
            .Where(d => (d.UserId == null || d.UserId == userId) && names.Contains(d.Name.Trim().ToLower()))
            .OrderByDescending(d => d.UserId != null).ThenBy(d => d.Id)
            .Select(d => new { d.Name, d.Equipment })
            .ToListAsync();
        var catalog = matches.ToLookup(d => d.Name.Trim(), d => d.Equipment, StringComparer.OrdinalIgnoreCase);
        foreach (var exercise in needsCatalogMatch)
            exercise.DefaultLoadingType = ExerciseLoadingDefaults.For(exercise.ExerciseName, catalog[exercise.ExerciseName.Trim()].FirstOrDefault());
    }

    internal static PplSessionExercise CreatePlannedExercise(PplExerciseSlot slot, int order,
        double? weight, int? barId)
    {
        var exercise = new PplSessionExercise
        {
            ExerciseSlot = slot,
            ExerciseName = slot.ExerciseName,
            TargetSets = slot.TargetSets,
            RepsMin = slot.RepsMin,
            RepsMax = slot.RepsMax,
            SuggestedWeight = weight,
            BarId = slot.IsBodyweight ? null : barId,
            OrderInSession = order
        };
        for (var i = 1; i <= slot.TargetSets; i++)
            exercise.Sets.Add(new PplSessionSet { SetNumber = i, TargetReps = slot.RepsMax });
        return exercise;
    }

    internal static async Task<Dictionary<string, int?>> FindPreviousBarsAsync(
        AppDbContext db, string userId, PplSession beforeSession, IEnumerable<string> exerciseNames)
    {
        var names = exerciseNames.Select(n => n.Trim().ToLowerInvariant()).Distinct().ToList();
        var result = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return result;

        var date = beforeSession.OccurredOn;
        var id = beforeSession.Id;
        var previous = await db.PplSessionExercises.AsNoTracking()
            .Where(e => e.Session.Program.UserId == userId && !e.Session.IsSkipped
                && (e.Session.OccurredOn < date || (e.Session.OccurredOn == date && e.PplSessionId < id))
                && names.Contains(e.ExerciseName.Trim().ToLower())
                && e.Sets.Any(s => s.IsCompleted || (e.Session.Status == WorkoutStatus.Completed
                    && (s.ActualReps != null || s.ActualWeight != null))))
            .OrderByDescending(e => e.Session.OccurredOn).ThenByDescending(e => e.PplSessionId).ThenByDescending(e => e.Id)
            .Select(e => new { e.ExerciseName, BarId = e.Bar!.UserId == userId ? e.BarId : null })
            .ToListAsync();
        foreach (var exercise in previous)
            result.TryAdd(exercise.ExerciseName.Trim(), exercise.BarId);
        return result;
    }

    public async Task<List<PplSession>> GetSessionHistoryAsync(int programId, int take = 30)
    {
        var userId = await userContext.GetUserIdAsync();
        return await db.PplSessions
            .Include(s => s.DayTemplate)
            .Include(s => s.Exercises)
                .ThenInclude(e => e.Sets)
            .Where(s => s.PplProgramId == programId && s.Program.UserId == userId)
            .OrderByDescending(s => s.CreatedAt)
            .Take(take)
            .ToListAsync();
    }
}
