using FiveThreeOneTracker.Models;

namespace FiveThreeOneTracker.Services;

/// <summary>Chooses where the Workout nav tab (/workout) lands so it opens a workout rather than the History pages.</summary>
public static class WorkoutDestination
{
    public static string Resolve(Cycle? currentCycle, PplProgram? activePplProgram, PplWeekPlan? pplWeekPlan)
    {
        var nextWorkout = GetNextCycleWorkout(currentCycle);
        if (nextWorkout?.Status == WorkoutStatus.InProgress)
            return $"/workout/{nextWorkout.Id}";

        var openPplDay = pplWeekPlan?.OpenDay;
        if (activePplProgram is not null && openPplDay?.SessionId is int openSessionId && openPplDay.HasLoggedSets)
            return $"/ppl/session/{openSessionId}";

        if (currentCycle is not null)
            return nextWorkout is not null ? $"/workout/{nextWorkout.Id}" : $"/cycles/{currentCycle.Id}";

        if (activePplProgram is not null)
            return openPplDay?.SessionId is int sessionId ? $"/ppl/session/{sessionId}" : $"/ppl/{activePplProgram.Id}";

        return "/";
    }

    public static Workout? GetNextCycleWorkout(Cycle? cycle) => cycle?.Weeks
        .SelectMany(week => week.Workouts.Select(workout => (week.WeekNumber, Workout: workout)))
        .Where(entry => entry.Workout.Status != WorkoutStatus.Completed)
        .OrderByDescending(entry => entry.Workout.Status == WorkoutStatus.InProgress)
        .ThenBy(entry => entry.WeekNumber)
        .ThenBy(entry => entry.Workout.MainLiftType)
        .Select(entry => entry.Workout)
        .FirstOrDefault();
}
