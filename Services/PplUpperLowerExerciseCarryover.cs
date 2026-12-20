using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public static class PplUpperLowerExerciseCarryover
{
    public static async Task BackfillAsync(AppDbContext db)
    {
        var pendingIds = await db.PplPrograms.Where(p => p.NeedsUpperLowerExerciseBackfill)
            .Select(p => p.Id).ToListAsync();
        foreach (var id in pendingIds)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var claimed = await db.PplPrograms.Where(p => p.Id == id && p.NeedsUpperLowerExerciseBackfill)
                .ExecuteUpdateAsync(p => p.SetProperty(program => program.NeedsUpperLowerExerciseBackfill, false));
            if (claimed == 0) continue;

            var program = await db.PplPrograms.AsNoTracking().SingleAsync(p => p.Id == id);
            var days = await db.PplDayTemplates.Include(d => d.ExerciseSlots)
                .Where(d => d.PplProgramId == id && d.WeekNumber == null).ToListAsync();
            var covered = ExerciseNames(days);
            var additions = new List<PplExerciseSlot>();
            foreach (var defaultDay in PplProgramService.BuildDefaultTemplates(PplProgram.UpperLowerDaysPerWeek))
            {
                var day = days.SingleOrDefault(d => d.DayType == defaultDay.DayType);
                if (day is null) continue;
                foreach (var slot in defaultDay.ExerciseSlots.Where(s => covered.Add(Key(s.ExerciseName))))
                {
                    Append(day, slot);
                    additions.Add(slot);
                }
            }

            if (program.UserId is { } userId)
            {
                additions.AddRange(await AddLoggedExercisesAsync(db, userId, days));
                if (additions.Count > 0)
                {
                    var history = await WorkingWeightHistory.LoadAsync(db, userId);
                    foreach (var slot in additions.Where(s => !s.IsBodyweight))
                        slot.CurrentWeight = slot.StartingWeight = history.FindHeaviest(slot.ExerciseName)?.Weight;
                }
            }

            if (additions.Count > 0)
            {
                var catalogIds = await db.ExerciseDefinitions.Where(d => d.UserId == null)
                    .ToDictionaryAsync(d => d.Name, d => d.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var slot in additions)
                {
                    if (slot.ExerciseDefinitionId is null && catalogIds.TryGetValue(slot.ExerciseName, out var definitionId))
                        slot.ExerciseDefinitionId = definitionId;
                }
            }
            await UpdateUnfinishedWorkoutsAsync(db, program, days, additions);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
    }

    private static async Task UpdateUnfinishedWorkoutsAsync(AppDbContext db, PplProgram program,
        IReadOnlyCollection<PplDayTemplate> days, List<PplExerciseSlot> additions)
    {
        if (days.Count == 0 || program.UserId is not { } userId) return;

        var completed = db.PplSessions.Where(s => s.PplProgramId == program.Id && s.Status == WorkoutStatus.Completed);
        var weekNumber = await completed.CountAsync() / days.Count + 1;
        var weekDays = await db.PplDayTemplates.Include(d => d.ExerciseSlots)
            .Where(d => d.PplProgramId == program.Id && d.WeekNumber == weekNumber).ToListAsync();
        if (weekDays.Count > 0 && additions.Count > 0)
        {
            var covered = ExerciseNames(weekDays);
            var completedOrders = (await completed.Where(s => s.Week != null && s.Week.WeekNumber == weekNumber)
                .Select(s => s.DayTemplate.OrderInWeek).ToListAsync()).ToHashSet();
            foreach (var slot in additions.ToList())
            {
                var day = weekDays.SingleOrDefault(d => d.OrderInWeek == slot.DayTemplate.OrderInWeek);
                if (day is null || completedOrders.Contains(day.OrderInWeek) || !covered.Add(Key(slot.ExerciseName)))
                    continue;
                var copy = new PplExerciseSlot
                {
                    ExerciseName = slot.ExerciseName,
                    ExerciseDefinitionId = slot.ExerciseDefinitionId,
                    MuscleGroup = slot.MuscleGroup,
                    TargetSets = slot.TargetSets,
                    RepsMin = slot.RepsMin,
                    RepsMax = slot.RepsMax,
                    IsBodyweight = slot.IsBodyweight,
                    ProgressionIncrement = slot.ProgressionIncrement,
                    CurrentWeight = slot.CurrentWeight,
                    StartingWeight = slot.StartingWeight
                };
                Append(day, copy);
                additions.Add(copy);
            }
        }

        var openSessions = await db.PplSessions.Where(s => s.PplProgramId == program.Id && s.Status != WorkoutStatus.Completed)
            .Include(s => s.Exercises).ThenInclude(e => e.ExerciseSlot)
            .Include(s => s.Exercises).ThenInclude(e => e.Sets)
            .AsSplitQuery().ToListAsync();
        foreach (var session in openSessions)
        {
            var planned = additions.Where(s => s.DayTemplate.Id == session.PplDayTemplateId).ToList();
            var existing = session.Exercises.GroupBy(e => Key(e.ExerciseName)).ToDictionary(g => g.Key, g => g.First());
            var exercisesWithoutBars = session.Exercises.Where(e => e.BarId is null && !e.EffectiveIsBodyweight
                && HasNoLoggedSets(e)).ToList();
            var bars = await PplSessionService.FindPreviousBarsAsync(db, userId, session,
                planned.Where(s => !s.IsBodyweight).Select(s => s.ExerciseName).Concat(exercisesWithoutBars.Select(e => e.ExerciseName)));
            foreach (var exercise in exercisesWithoutBars)
                exercise.BarId = bars.GetValueOrDefault(exercise.ExerciseName);

            var order = session.Exercises.Select(e => e.OrderInSession).DefaultIfEmpty().Max();
            foreach (var slot in planned)
            {
                var barId = bars.GetValueOrDefault(slot.ExerciseName);
                if (!existing.TryGetValue(Key(slot.ExerciseName), out var exercise))
                {
                    session.Exercises.Add(PplSessionService.CreatePlannedExercise(slot, ++order, slot.CurrentWeight, barId));
                }
                else if (exercise.IsAddedToSession && HasNoLoggedSets(exercise))
                {
                    // A matching temporary exercise can adopt the updated plan while keeping its selected bar and order.
                    session.Exercises.Remove(exercise);
                    db.PplSessionExercises.Remove(exercise);
                    session.Exercises.Add(PplSessionService.CreatePlannedExercise(slot, exercise.OrderInSession,
                        slot.CurrentWeight ?? exercise.SuggestedWeight, exercise.BarId ?? barId));
                }
            }
        }
    }

    private static bool HasNoLoggedSets(PplSessionExercise exercise) =>
        exercise.Sets.All(s => !s.IsCompleted && s.ActualWeight is null && s.ActualReps is null);

    internal static async Task<List<PplExerciseSlot>> AddLoggedExercisesAsync(
        AppDbContext db, string userId, IReadOnlyCollection<PplDayTemplate> days)
    {
        var history = await db.PplSessionExercises.AsNoTracking()
            .Where(e => e.Session.Program.UserId == userId && e.Session.Program.Split == TrainingSplit.Ppl
                && e.Session.Program.DaysPerWeek == 6 && !e.Session.IsSkipped
                && e.Sets.Any(s => s.IsCompleted || (e.Session.Status == WorkoutStatus.Completed
                    && (s.ActualReps != null || s.ActualWeight != null))))
            .OrderByDescending(e => e.Session.OccurredOn).ThenByDescending(e => e.PplSessionId).ThenByDescending(e => e.Id)
            .Select(e => new
            {
                e.ExerciseName, e.TargetSets, e.RepsMin, e.RepsMax,
                e.Session.DayTemplate.DayType, e.Session.DayTemplate.Variant,
                e.AddedMuscleGroup, e.AddedIsBodyweight,
                Slot = e.ExerciseSlot
            }).ToListAsync();
        var covered = ExerciseNames(days);
        var additions = new List<PplExerciseSlot>();
        var missing = history.Where(e => covered.Add(Key(e.ExerciseName))).ToList();
        if (missing.Count == 0) return additions;

        var definitions = await db.ExerciseDefinitions.AsNoTracking()
            .Where(d => d.UserId == userId || d.UserId == null)
            .OrderByDescending(d => d.UserId == userId).ThenBy(d => d.Id)
            .ToListAsync();
        var byName = definitions.DistinctBy(d => Key(d.Name)).ToDictionary(d => Key(d.Name));
        foreach (var exercise in missing)
        {
            var dayType = (exercise.DayType, exercise.Variant) switch
            {
                (PplDayType.Push or PplDayType.Pull, PplVariant.B) => PplDayType.Upper,
                (PplDayType.Legs, PplVariant.B) => PplDayType.Lower,
                _ => exercise.DayType
            };
            var day = days.SingleOrDefault(d => d.DayType == dayType);
            if (day is null) continue;

            var original = exercise.Slot;
            byName.TryGetValue(Key(exercise.ExerciseName), out var definition);
            var isOriginal = original is not null && Key(original.ExerciseName) == Key(exercise.ExerciseName);
            var isBodyweight = isOriginal ? original!.IsBodyweight : exercise.AddedIsBodyweight
                || string.Equals(definition?.Equipment.Trim(), "Bodyweight", StringComparison.OrdinalIgnoreCase);
            var slot = new PplExerciseSlot
            {
                ExerciseName = exercise.ExerciseName,
                ExerciseDefinitionId = (isOriginal ? original!.ExerciseDefinitionId : null) ?? definition?.Id,
                MuscleGroup = exercise.AddedMuscleGroup ?? (isOriginal ? original!.MuscleGroup : definition?.PrimaryMuscle)
                    ?? original?.MuscleGroup ?? (dayType is PplDayType.Legs or PplDayType.Lower ? MuscleGroup.Quads : MuscleGroup.Back),
                TargetSets = exercise.TargetSets,
                RepsMin = exercise.RepsMin,
                RepsMax = exercise.RepsMax,
                IsBodyweight = isBodyweight,
                ProgressionIncrement = isBodyweight ? 0 : isOriginal ? original!.ProgressionIncrement : 2.5
            };
            Append(day, slot);
            additions.Add(slot);
        }
        return additions;
    }

    private static HashSet<string> ExerciseNames(IEnumerable<PplDayTemplate> days) =>
        days.SelectMany(d => d.ExerciseSlots).Select(s => Key(s.ExerciseName)).ToHashSet();

    private static string Key(string name) => ExerciseHistoryService.BuildKey(name);

    private static void Append(PplDayTemplate day, PplExerciseSlot slot)
    {
        slot.DayTemplate = day;
        slot.OrderInDay = day.ExerciseSlots.Select(s => s.OrderInDay).DefaultIfEmpty().Max() + 1;
        day.ExerciseSlots.Add(slot);
    }
}
