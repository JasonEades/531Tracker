using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed record PplWeightSuggestion(double Weight, int? LoggedReps, DateTime OccurredOn, string Source);

/// <summary>Starting weights from the user's latest logged working sets in PPL and Full Body programs.</summary>
internal sealed class PplWeightHistory(IReadOnlyList<PplWeightHistory.LoggedSet> latestSets)
{
    internal sealed record LoggedSet(string Name, double Weight, int? Reps, DateTime OccurredOn, TrainingSplit Split);

    public static async Task<PplWeightHistory> LoadAsync(AppDbContext db, string userId, PplSession? beforeSession = null)
    {
        var sets = db.PplSessionSets.AsNoTracking()
            .Where(s => !s.IsExtraVolume && s.ActualWeight >= 0
                && (s.IsCompleted || s.SessionExercise.Session.Status == WorkoutStatus.Completed)
                && !s.SessionExercise.Session.IsSkipped && s.SessionExercise.Session.Program.UserId == userId);
        if (beforeSession is not null)
        {
            var date = beforeSession.OccurredOn;
            var id = beforeSession.Id;
            sets = sets.Where(s => s.SessionExercise.Session.OccurredOn < date
                || (s.SessionExercise.Session.OccurredOn == date && s.SessionExercise.PplSessionId < id));
        }

        var loggedSets = await sets.OrderByDescending(s => s.SessionExercise.Session.OccurredOn)
            .ThenByDescending(s => s.SessionExercise.PplSessionId)
            .ThenByDescending(s => s.IsCompleted)
            .ThenByDescending(s => s.SetNumber)
            .ThenByDescending(s => s.Id)
            .Select(s => new LoggedSet(s.SessionExercise.ExerciseName, s.ActualWeight!.Value, s.ActualReps,
                s.SessionExercise.Session.OccurredOn, s.SessionExercise.Session.Program.Split))
            .ToListAsync();

        return new PplWeightHistory(loggedSets.Where(s => PplSessionService.IsValidWeight(s.Weight))
            .DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public PplWeightSuggestion? FindLatest(string exerciseName)
    {
        var key = ExerciseHistoryService.BuildKey(exerciseName);
        var lift = EstimatedStrengthProfile.MainLiftNameType(exerciseName);
        var latest = latestSets.FirstOrDefault(s => ExerciseHistoryService.BuildKey(s.Name) == key
            || (lift.HasValue && EstimatedStrengthProfile.MainLiftNameType(s.Name) == lift)
            || ExerciseNameMatcher.Score(s.Name, exerciseName) == 1);
        return latest is null ? null : new PplWeightSuggestion(latest.Weight, latest.Reps, latest.OccurredOn,
            latest.Split == TrainingSplit.FullBody ? PplProgram.FullBodyName : "PPL");
    }
}
