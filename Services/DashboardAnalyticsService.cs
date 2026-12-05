using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public interface IDashboardAnalyticsService
{
    Task<DashboardAnalytics> GetDashboardAsync(bool includeDetails = true);
}

public sealed class DashboardAnalyticsService(
    AppDbContext db,
    ICurrentUserService userContext,
    IWeightCalculator weightCalculator) : IDashboardAnalyticsService
{
    public async Task<DashboardAnalytics> GetDashboardAsync(bool includeDetails = true)
    {
        var userId = await userContext.GetUserIdAsync();
        var today = DateTime.UtcNow.Date;
        var yearStart = new DateTime(today.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var weekStart = StartOfWeek(today);
        var historyStart = today.AddYears(-1);
        var hasGoogleHealth = includeDetails && await db.GoogleHealthConnections.AsNoTracking()
            .AnyAsync(x => x.UserId == userId && x.Status == HealthConnectionStatus.Connected);

        var currentCycle = !includeDetails ? null : await db.Cycles
            .AsNoTracking()
            .Where(c => c.UserId == userId && !c.IsCompleted)
            .OrderByDescending(c => c.CycleNumber)
            .Select(c => new CurrentCycleRow
            {
                Id = c.Id,
                Name = c.Name,
                CurrentWeek = c.Weeks
                    .Where(w => w.Workouts.Any(x => x.Status != WorkoutStatus.Completed))
                    .OrderBy(w => w.WeekNumber)
                    .Select(w => "Week " + (int)w.WeekNumber)
                    .FirstOrDefault(),
                Planned = c.Weeks.SelectMany(w => w.Workouts).Count(),
                Completed = c.Weeks.SelectMany(w => w.Workouts).Count(w => w.Status == WorkoutStatus.Completed),
                Additional = c.AdditionalSessions.Count(s => s.Status == WorkoutStatus.Completed)
            })
            .FirstOrDefaultAsync();

        var workouts = await db.Workouts.AsNoTracking()
            .Where(w => w.Week.Cycle.UserId == userId && w.Status == WorkoutStatus.Completed && !w.IsSkipped && w.OccurredOn >= historyStart)
            .Select(w => new WorkoutRow
            {
                Date = w.OccurredOn,
                CycleId = w.Week.CycleId,
                CycleNumber = w.Week.Cycle.CycleNumber,
                LiftType = w.MainLiftType,
                WeekNumber = w.Week.WeekNumber,
                Sets = w.Sets.Where(s => s.IsCompleted && s.ActualWeight.HasValue && s.ActualReps.HasValue)
                    .Select(s => new ActualSetRow
                    {
                        Weight = s.ActualWeight!.Value,
                        Reps = s.ActualReps!.Value,
                        LiftName = s.Lift.Name,
                        LiftKey = s.LiftId.ToString(),
                        IsWarmup = s.SetType == SetType.Warmup,
                        IsMainWork = s.SetType == SetType.Main
                    })
                    .ToList()
            })
            .ToListAsync();

        var stepRecords = !includeDetails ? [] : await db.DailyStepRecords.AsNoTracking()
            .Where(x => x.UserId == userId && x.LocalDate >= historyStart)
            .Select(x => new DailyStepPoint { Date = x.LocalDate, Steps = x.StepCount })
            .ToListAsync();

        var pplSessionHeaders = await db.PplSessions.AsNoTracking()
            .Where(s => s.Program.UserId == userId && s.Status == WorkoutStatus.Completed && !s.IsSkipped && s.OccurredOn >= historyStart)
            .Select(s => new { s.Id, s.OccurredOn })
            .ToListAsync();

        var pplSetRows = await db.PplSessionSets.AsNoTracking()
            .Where(x => x.SessionExercise.Session.Program.UserId == userId
                && x.SessionExercise.Session.Status == WorkoutStatus.Completed
                && x.SessionExercise.Session.OccurredOn >= historyStart
                && x.IsCompleted && x.ActualWeight.HasValue && x.ActualReps.HasValue)
            .Select(x => new
            {
                SessionId = x.SessionExercise.PplSessionId,
                SlotId = x.SessionExercise.PplExerciseSlotId,
                Name = x.SessionExercise.ExerciseName,
                Weight = x.ActualWeight!.Value,
                Reps = x.ActualReps!.Value
            })
            .ToListAsync();

        var pplExercisesBySession = pplSetRows
            .GroupBy(x => x.SessionId)
            .ToDictionary(
                session => session.Key,
                session => session
                    .GroupBy(x => new { Key = x.SlotId != null ? x.SlotId.Value.ToString() : $"added:{x.Name.ToLowerInvariant()}", x.Name })
                    .Select(exercise => new PplExerciseRow
                    {
                        Key = exercise.Key.Key,
                        Name = exercise.Key.Name,
                        Sets = exercise
                            .Select(x => new ActualSetRow { Weight = x.Weight, Reps = x.Reps, LiftName = exercise.Key.Name, LiftKey = exercise.Key.Key })
                            .ToList()
                    })
                    .ToList());

        var pplSessions = pplSessionHeaders
            .Select(s => new PplSessionRow
            {
                Date = s.OccurredOn,
                Exercises = pplExercisesBySession.GetValueOrDefault(s.Id) ?? []
            })
            .ToList();

        var additionalHeaders = await db.AdditionalSessions.AsNoTracking()
            .Where(s => s.Status == WorkoutStatus.Completed &&
                ((s.WeekId != null && s.Week!.Cycle.UserId == userId) ||
                 (s.CycleId != null && s.Cycle!.UserId == userId) ||
                 (s.PplWeekId != null && s.PplWeek!.Program.UserId == userId)) &&
                s.OccurredOn >= historyStart)
            .Select(s => new { s.Id, s.OccurredOn, s.SessionType })
            .ToListAsync();

        var additionalSessionIds = additionalHeaders.Select(s => s.Id).ToList();

        var cardioRows = await db.CardioEntries.AsNoTracking()
            .Where(e => additionalSessionIds.Contains(e.AdditionalSessionId))
            .Select(e => new { e.AdditionalSessionId, e.Quantity, e.Unit })
            .ToListAsync();

        var additionalStrengthRows = await db.AdditionalStrengthSets.AsNoTracking()
            .Where(x => additionalSessionIds.Contains(x.Exercise.AdditionalSessionId)
                && x.Weight.HasValue && x.Reps.HasValue)
            .Select(x => new
            {
                x.Exercise.AdditionalSessionId,
                Name = x.Exercise.ExerciseName,
                Weight = x.Weight!.Value,
                Reps = x.Reps!.Value
            })
            .ToListAsync();

        var cardioBySession = cardioRows
            .GroupBy(x => x.AdditionalSessionId)
            .ToDictionary(g => g.Key, g => g.Select(x => new CardioRow { Quantity = x.Quantity, Unit = x.Unit }).ToList());

        var strengthSetsBySession = additionalStrengthRows
            .GroupBy(x => x.AdditionalSessionId)
            .ToDictionary(g => g.Key, g => g.Select(x => new ActualSetRow { Weight = x.Weight, Reps = x.Reps, LiftName = x.Name, LiftKey = x.Name }).ToList());

        var additional = additionalHeaders
            .Select(s => new AdditionalRow
            {
                Date = s.OccurredOn,
                Type = s.SessionType,
                Cardio = cardioBySession.GetValueOrDefault(s.Id) ?? [],
                StrengthSets = strengthSetsBySession.GetValueOrDefault(s.Id) ?? []
            })
            .ToList();

        var currentProgram = BuildCurrentProgram(currentCycle, pplSessions, additional, today);
        var manualMaxes = await db.ManualOneRepMaxes.AsNoTracking()
            .Where(x => x.UserId == userId && x.Weight > 0)
            .Select(x => new ManualMaxRow(x.ExerciseName.Trim(), x.AchievedOn, x.Weight))
            .ToListAsync();
        var thisWeek = BuildWeek(workouts, pplSessions, additional, weekStart);
        var personalRecords = BuildPersonalRecords(workouts, pplSessions, additional, manualMaxes);
        if (!includeDetails)
            return new DashboardAnalytics { ThisWeek = thisWeek, PersonalRecords = personalRecords };

        var allSessions = workouts.Select(w => w.Date).Concat(pplSessions.Select(s => s.Date)).Concat(additional.Select(s => s.Date));
        var yearWorkouts = workouts.Where(w => InYear(w.Date, yearStart)).ToList();
        var yearPpl = pplSessions.Where(s => InYear(s.Date, yearStart)).ToList();
        var yearAdditional = additional.Where(s => InYear(s.Date, yearStart)).ToList();

        return new DashboardAnalytics
        {
            Program = currentProgram,
            ThisWeek = thisWeek,
            YearToDate = BuildYear(yearStart.Year, yearWorkouts, yearPpl, yearAdditional),
            MonthlyTraining = BuildMonthly(yearStart.Year, yearWorkouts, yearPpl, yearAdditional),
            StrengthProgress = BuildStrengthProgress(workouts, pplSessions, manualMaxes, today, currentCycle?.Id),
            CompoundProgress = await BuildCompoundProgressAsync(userId, manualMaxes),
            RecentRecords = BuildRecords(workouts, pplSessions),
            PersonalRecords = personalRecords,
            Steps = BuildSteps(stepRecords, today, weekStart, yearStart, hasGoogleHealth)
        };
    }

    private static StepAnalytics BuildSteps(List<DailyStepPoint> records, DateTime today, DateTime weekStart, DateTime yearStart, bool isConnected)
    {
        var week = records.Where(x => x.Date >= weekStart && x.Date <= today).OrderBy(x => x.Date).ToList();
        var year = records.Where(x => x.Date >= yearStart && x.Date <= today).ToList();
        var last30Start = today.AddDays(-29);
        var recordsByDate = records.ToDictionary(x => x.Date.Date, x => x.Steps);
        var last30 = Enumerable.Range(0, 30)
            .Select(offset =>
            {
                var date = last30Start.AddDays(offset);
                return new DailyStepPoint { Date = date, Steps = recordsByDate.GetValueOrDefault(date) };
            })
            .ToList();
        return new StepAnalytics
        {
            IsConnected = isConnected,
            Today = records.Where(x => x.Date == today).Select(x => x.Steps).FirstOrDefault(),
            ThisWeekTotal = week.Sum(x => x.Steps),
            ThisWeekAverage = week.Count == 0 ? 0 : week.Average(x => x.Steps),
            ThisWeekHighest = week.Count == 0 ? 0 : week.Max(x => x.Steps),
            ThisWeekLowest = week.Count == 0 ? 0 : week.Min(x => x.Steps),
            ThisWeekDaysWithData = week.Count,
            YearTotal = year.Sum(x => x.Steps),
            YearAverage = year.Count == 0 ? 0 : year.Average(x => x.Steps),
            ThisWeek = week,
            Last30Days = last30
        };
    }

    private CurrentProgramAnalytics BuildCurrentProgram(CurrentCycleRow? cycle, List<PplSessionRow> ppl, List<AdditionalRow> additional, DateTime today)
    {
        if (cycle is not null)
            return new CurrentProgramAnalytics { Name = cycle.Name, ProgramType = "5/3/1", CurrentWeek = cycle.CurrentWeek ?? "Complete", PlannedSessions = cycle.Planned, CompletedSessions = cycle.Completed, AdditionalSessions = cycle.Additional };

        var completedPpl = ppl.Count(s => s.Date <= today);
        return new CurrentProgramAnalytics { ProgramType = "PPL", PlannedSessions = completedPpl, CompletedSessions = completedPpl, CurrentWeek = completedPpl == 0 ? null : $"{completedPpl} sessions logged", AdditionalSessions = additional.Count };
    }

    private WeeklyAnalytics BuildWeek(List<WorkoutRow> workouts, List<PplSessionRow> ppl, List<AdditionalRow> additional, DateTime start)
    {
        var w = workouts.Where(x => x.Date >= start).ToList();
        var p = ppl.Where(x => x.Date >= start).ToList();
        var a = additional.Where(x => x.Date >= start).ToList();
        var sets = w.SelectMany(x => x.Sets).Concat(p.SelectMany(x => x.Exercises).SelectMany(x => x.Sets)).Concat(a.SelectMany(x => x.StrengthSets)).ToList();
        return new WeeklyAnalytics
        {
            ProgrammedWorkouts = w.Count,
            PplSessions = p.Count,
            AdditionalSessions = a.Count,
            CardioSessions = a.Count(x => x.Type == SessionType.Cardio),
            CompletedSets = sets.Count,
            TotalReps = sets.Sum(x => x.Reps),
            StrengthVolume = sets.Sum(x => x.Weight * x.Reps)
        };
    }

    private YearlyAnalytics BuildYear(int year, List<WorkoutRow> workouts, List<PplSessionRow> ppl, List<AdditionalRow> additional)
    {
        var sets = workouts.SelectMany(x => x.Sets).Concat(ppl.SelectMany(x => x.Exercises).SelectMany(x => x.Sets)).Concat(additional.SelectMany(x => x.StrengthSets)).ToList();
        var cardio = additional.SelectMany(x => x.Cardio).ToList();
        var distance = cardio.Where(x => x.Unit is CardioUnit.Miles or CardioUnit.Kilometers or CardioUnit.Meters or CardioUnit.Yards).ToList();
        var distanceUnit = distance.GroupBy(x => x.Unit).OrderByDescending(g => g.Sum(x => x.Quantity)).Select(g => (CardioUnit?)g.Key).FirstOrDefault();
        return new YearlyAnalytics
        {
            Year = year, ProgrammedWorkouts = workouts.Count, PplSessions = ppl.Count,
            AdditionalStrengthSessions = additional.Count(x => x.Type == SessionType.CustomStrength),
            CardioSessions = additional.Count(x => x.Type == SessionType.Cardio),
            CompletedSets = sets.Count, TotalReps = sets.Sum(x => x.Reps), StrengthVolume = sets.Sum(x => x.Weight * x.Reps),
            CardioMinutes = cardio.Where(x => x.Unit == CardioUnit.Minutes).Sum(x => x.Quantity) + cardio.Where(x => x.Unit == CardioUnit.Hours).Sum(x => x.Quantity * 60),
            CardioDistance = distance.Where(x => x.Unit == distanceUnit).Sum(x => x.Quantity), CardioDistanceUnit = distanceUnit
        };
    }

    private static List<MonthlyTrainingPoint> BuildMonthly(int year, List<WorkoutRow> workouts, List<PplSessionRow> ppl, List<AdditionalRow> additional)
    {
        return Enumerable.Range(1, 12).Select(month =>
        {
            var dates = workouts.Where(x => x.Date.Year == year && x.Date.Month == month).Select(x => x.Date).Concat(ppl.Where(x => x.Date.Year == year && x.Date.Month == month).Select(x => x.Date)).Concat(additional.Where(x => x.Date.Year == year && x.Date.Month == month).Select(x => x.Date));
            var sets = workouts.Where(x => x.Date.Year == year && x.Date.Month == month).SelectMany(x => x.Sets).Concat(ppl.Where(x => x.Date.Year == year && x.Date.Month == month).SelectMany(x => x.Exercises).SelectMany(x => x.Sets)).Concat(additional.Where(x => x.Date.Year == year && x.Date.Month == month).SelectMany(x => x.StrengthSets));
            return new MonthlyTrainingPoint { Month = month, Label = new DateTime(year, month, 1).ToString("MMM"), Sessions = dates.Count(), StrengthVolume = sets.Sum(x => x.Weight * x.Reps), CardioSessions = additional.Count(x => x.Date.Year == year && x.Date.Month == month && x.Type == SessionType.Cardio) };
        }).ToList();
    }

    private List<StrengthAnalytics> BuildStrengthProgress(List<WorkoutRow> workouts, List<PplSessionRow> ppl, List<ManualMaxRow> manual, DateTime today, int? currentCycleId)
    {
        var tracked = workouts
            .Where(w => w.WeekNumber != WeekNumber.Week4)
            .SelectMany(w => w.Sets
                .Where(s => s.IsMainWork)
                .Select(s => new Observation { Key = $"531:{s.LiftKey}", Name = s.LiftName, Date = w.Date, CycleId = w.CycleId, Value = weightCalculator.CalculateEstimated1RM(s.Weight, s.Reps) }))
            .Concat(ppl.SelectMany(s => s.Exercises.SelectMany(e => e.Sets.Select(x => new Observation { Key = $"ppl:{e.Key}", Name = e.Name, Date = s.Date, Value = weightCalculator.CalculateEstimated1RM(x.Weight, x.Reps) }))))
            .Where(x => x.Value > 0)
            .ToList();

        // Manual 1RMs join every tracked lift with the matching name; otherwise they form their own row.
        var trackedNames = tracked.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var manualObservations = manual.SelectMany(m =>
        {
            var match = ExerciseObservations.MatchName(trackedNames, m.ExerciseName);
            var keys = match is null
                ? new List<string> { $"manual:{ExerciseHistoryService.BuildKey(m.ExerciseName)}" }
                : tracked.Where(t => string.Equals(t.Name, match, StringComparison.OrdinalIgnoreCase)).Select(t => t.Key).Distinct().ToList();
            return keys.Select(key => new Observation { Key = key, Name = match ?? m.ExerciseName, Date = m.Date, Value = m.Weight, IsManual = true });
        });

        var observations = tracked.Concat(manualObservations).GroupBy(x => x.Key);
        return observations.Select(group =>
        {
            var items = group
                .GroupBy(x => x.Date.Date)
                .Select(session => session.OrderByDescending(x => x.Value).First())
                .OrderBy(x => x.Date)
                .ToList();
            var name = group.Where(x => !x.IsManual).OrderBy(x => x.Date).Select(x => x.Name).LastOrDefault() ?? items.Last().Name;
            return new StrengthAnalytics
            {
                ExerciseKey = group.Key, ExerciseName = name, Current = items.Last().Value,
                PreviousCycle = currentCycleId is null ? null : items.Where(x => x.CycleId is not null && x.CycleId < currentCycleId).Select(x => (double?)x.Value).LastOrDefault(),
                ThreeMonthsAgo = AtOrBefore(items, today.AddMonths(-3)), SixMonthsAgo = AtOrBefore(items, today.AddMonths(-6)), OneYearAgo = AtOrBefore(items, today.AddYears(-1)),
                History = items.Select(x => new StrengthPoint { Date = x.Date, Value = x.Value }).ToList()
            };
        }).OrderBy(x => x.ExerciseName).ToList();
    }

    /// <summary>All-time (not windowed) per-session best e1RM for the four main compounds.</summary>
    private async Task<List<CompoundLiftProgress>> BuildCompoundProgressAsync(string userId, List<ManualMaxRow> manual)
    {
        var mainSets = await db.WorkoutSets.AsNoTracking()
            .Where(s => s.Workout.Week.Cycle.UserId == userId
                && s.Workout.Status == WorkoutStatus.Completed
                && s.Workout.Week.WeekNumber != WeekNumber.Week4
                && s.SetType == SetType.Main
                && s.IsCompleted && s.ActualWeight > 0 && s.ActualReps > 0)
            .Select(s => new { s.Workout.MainLiftType, s.Workout.OccurredOn, Weight = s.ActualWeight!.Value, Reps = s.ActualReps!.Value })
            .ToListAsync();

        var pplSets = await db.PplSessionSets.AsNoTracking()
            .Where(s => s.SessionExercise.Session.Program.UserId == userId
                && s.SessionExercise.Session.Status == WorkoutStatus.Completed
                && s.IsCompleted && s.ActualWeight > 0 && s.ActualReps > 0)
            .Select(s => new
            {
                s.SessionExercise.ExerciseName,
                // A slot linked to a 5/3/1 lift only identifies the movement when it wasn't swapped for this session.
                LinkedLift = s.SessionExercise.ExerciseSlot!.LiftId != null && s.SessionExercise.ExerciseSlot.ExerciseName == s.SessionExercise.ExerciseName
                    ? (LiftType?)s.SessionExercise.ExerciseSlot.Lift!.LiftType
                    : null,
                s.SessionExercise.Session.OccurredOn,
                Weight = s.ActualWeight!.Value,
                Reps = s.ActualReps!.Value
            })
            .ToListAsync();

        var observations = mainSets
            .Select(s => (Lift: (LiftType?)s.MainLiftType, s.OccurredOn, Value: weightCalculator.CalculateEstimated1RM(s.Weight, s.Reps)))
            .Concat(pplSets.Select(s => (Lift: s.LinkedLift ?? ResolveCompoundLift(s.ExerciseName), s.OccurredOn, Value: weightCalculator.CalculateEstimated1RM(s.Weight, s.Reps))))
            .Concat(manual.Select(m => (Lift: ResolveCompoundLift(m.ExerciseName), OccurredOn: m.Date, Value: m.Weight)))
            .Where(o => o.Lift is not null && o.Value > 0);

        return observations
            .GroupBy(o => o.Lift!.Value)
            .Select(lift =>
            {
                var history = lift
                    .GroupBy(o => o.OccurredOn.Date)
                    .Select(day => new StrengthPoint { Date = day.Key, Value = day.Max(o => o.Value) })
                    .OrderBy(p => p.Date)
                    .ToList();
                return new CompoundLiftProgress
                {
                    LiftType = lift.Key,
                    LiftName = CompoundLiftName(lift.Key),
                    First = history[0],
                    Current = history[^1],
                    Best = history.Max(p => p.Value),
                    History = history
                };
            })
            .OrderBy(p => p.LiftType)
            .ToList();
    }

    private static readonly (LiftType Lift, string Name)[] CompoundCanonicalNames =
    [
        (LiftType.Squat, "Squat"), (LiftType.Squat, "Back Squat"),
        (LiftType.BenchPress, "Bench Press"), (LiftType.BenchPress, "Barbell Bench Press"),
        (LiftType.Deadlift, "Deadlift"), (LiftType.Deadlift, "Conventional Deadlift"),
        (LiftType.OverheadPress, "Overhead Press"), (LiftType.OverheadPress, "Standing Press"), (LiftType.OverheadPress, "Military Press")
    ];

    // Non-barbell implements make it a different movement (e.g. Dumbbell Bench, Trap Bar Deadlift, Smith Squat).
    private static readonly HashSet<string> NonBarbellEquipment = new(StringComparer.Ordinal)
        { "dumbbell", "cable", "machine", "kettlebell", "smith", "ezbar", "band", "trapbar" };

    /// <summary>Maps a free-text PPL exercise name to a main compound, tolerating names like "Barbell Squat" or "BB Bench" but not variations.</summary>
    public static LiftType? ResolveCompoundLift(string exerciseName)
    {
        if (EstimatedStrengthProfile.MainLiftNameType(exerciseName) is { } exact) return exact;
        if (ExerciseNameMatcher.Tokenize(exerciseName).Any(NonBarbellEquipment.Contains)) return null;

        var best = CompoundCanonicalNames
            .Select(c => (c.Lift, Score: ExerciseNameMatcher.Score(exerciseName, c.Name)))
            .MaxBy(c => c.Score);
        return best.Score >= ExerciseNameMatcher.AutoMatchThreshold ? best.Lift : null;
    }

    private static string CompoundLiftName(LiftType liftType) => liftType switch
    {
        LiftType.BenchPress => "Bench Press",
        LiftType.OverheadPress => "Overhead Press",
        _ => liftType.ToString()
    };

    private static List<PerformanceRecord> BuildRecords(List<WorkoutRow> workouts, List<PplSessionRow> ppl)
        => workouts.SelectMany(w => w.Sets.Select(s => new PerformanceRecord { ExerciseName = s.LiftName, Date = w.Date, Weight = s.Weight, Reps = s.Reps }))
            .Concat(ppl.SelectMany(s => s.Exercises.SelectMany(e => e.Sets.Select(x => new PerformanceRecord { ExerciseName = e.Name, Date = s.Date, Weight = x.Weight, Reps = x.Reps })))).OrderByDescending(x => x.Date).Take(5).ToList();

    private List<PersonalRecord> BuildPersonalRecords(List<WorkoutRow> workouts, List<PplSessionRow> ppl, List<AdditionalRow> additional, List<ManualMaxRow> manual)
    {
        var observations = workouts.SelectMany(w => w.Sets.Where(s => !s.IsWarmup)
                .Select(s => new RecordObservation(s.LiftName, w.Date, s.Weight, s.Reps)))
            .Concat(ppl.SelectMany(s => s.Exercises.SelectMany(e => e.Sets
                .Select(x => new RecordObservation(e.Name, s.Date, x.Weight, x.Reps)))))
            .Concat(additional.SelectMany(s => s.StrengthSets
                .Select(x => new RecordObservation(x.LiftName, s.Date, x.Weight, x.Reps))))
            .Concat(manual.Select(m => new RecordObservation(m.ExerciseName, m.Date, m.Weight, 1, IsManual: true)))
            .Where(x => x.Weight > 0 && x.Reps > 0)
            .ToList();

        return observations
            .GroupBy(x => x.ExerciseName, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group =>
            {
                var bestEstimated = group.OrderByDescending(x => weightCalculator.CalculateEstimated1RM(x.Weight, x.Reps)).First();
                var bestWeight = group.OrderByDescending(x => x.Weight).First();
                // A manual 1RM is a single max attempt, not a rep record.
                var bestRep = group.Where(x => !x.IsManual).OrderByDescending(x => x.Reps).ThenByDescending(x => x.Weight).FirstOrDefault();

                var records = new List<PersonalRecord>
                {
                    new PersonalRecord { ExerciseName = bestEstimated.ExerciseName, RecordType = "Estimated 1RM", Value = weightCalculator.CalculateEstimated1RM(bestEstimated.Weight, bestEstimated.Reps), Weight = bestEstimated.Weight, Reps = bestEstimated.Reps, Date = bestEstimated.Date },
                    new PersonalRecord { ExerciseName = bestWeight.ExerciseName, RecordType = "Heaviest weight", Value = bestWeight.Weight, Weight = bestWeight.Weight, Reps = bestWeight.Reps, Date = bestWeight.Date }
                };
                if (bestRep is not null)
                    records.Add(new PersonalRecord { ExerciseName = bestRep.ExerciseName, RecordType = "Rep PR", Value = bestRep.Reps, Weight = bestRep.Weight, Reps = bestRep.Reps, Date = bestRep.Date });
                return records;
            })
            .OrderBy(x => x.ExerciseName)
            .ThenBy(x => x.RecordType)
            .ToList();
    }

    private static double? AtOrBefore(List<Observation> items, DateTime date) => items.Where(x => x.Date.Date <= date.Date).Select(x => (double?)x.Value).LastOrDefault();
    private static bool InYear(DateTime date, DateTime start) => date >= start && date < start.AddYears(1);
    private static DateTime StartOfWeek(DateTime date) => date.AddDays(-(int)date.DayOfWeek + (int)DayOfWeek.Monday).Date;

    private sealed class CurrentCycleRow { public int Id { get; init; } public string Name { get; init; } = ""; public string? CurrentWeek { get; init; } public int Planned { get; init; } public int Completed { get; init; } public int Additional { get; init; } }
    private sealed class WorkoutRow { public DateTime Date { get; init; } public int CycleId { get; init; } public int CycleNumber { get; init; } public LiftType LiftType { get; init; } public WeekNumber WeekNumber { get; init; } public List<ActualSetRow> Sets { get; init; } = []; }
    private sealed class PplSessionRow { public DateTime Date { get; init; } public List<PplExerciseRow> Exercises { get; init; } = []; }
    private sealed class PplExerciseRow { public string Key { get; init; } = ""; public string Name { get; init; } = ""; public List<ActualSetRow> Sets { get; init; } = []; }
    private sealed class AdditionalRow { public DateTime Date { get; init; } public SessionType Type { get; init; } public List<CardioRow> Cardio { get; init; } = []; public List<ActualSetRow> StrengthSets { get; init; } = []; }
    private sealed class ActualSetRow { public double Weight { get; init; } public int Reps { get; init; } public string LiftName { get; init; } = ""; public string LiftKey { get; init; } = ""; public bool IsWarmup { get; init; } public bool IsMainWork { get; init; } }
    private sealed record RecordObservation(string ExerciseName, DateTime Date, double Weight, int Reps, bool IsManual = false);
    private sealed class CardioRow { public double Quantity { get; init; } public CardioUnit Unit { get; init; } }
    private sealed class Observation { public string Key { get; init; } = ""; public string Name { get; init; } = ""; public DateTime Date { get; init; } public int? CycleId { get; init; } public double Value { get; init; } public bool IsManual { get; init; } }
    private sealed record ManualMaxRow(string ExerciseName, DateTime Date, double Weight);
}
