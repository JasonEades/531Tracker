using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FiveThreeOneTracker.Models;

public class PplSessionExercise
{
    public int Id { get; set; }

    public int PplSessionId { get; set; }
    public PplSession Session { get; set; } = null!;

    /// <summary>The plan exercise this came from. Null for an exercise added to just this session.</summary>
    public int? PplExerciseSlotId { get; set; }
    public PplExerciseSlot? ExerciseSlot { get; set; }

    /// <summary>Muscle group of a session-only exercise (plan exercises use their slot's).</summary>
    public MuscleGroup? AddedMuscleGroup { get; set; }

    /// <summary>Bodyweight setting for an exercise added or swapped into just this session.</summary>
    public bool AddedIsBodyweight { get; set; }

    public bool IsAddedToSession => PplExerciseSlotId is null && ExerciseSlot is null;

    public MuscleGroup? EffectiveMuscleGroup => ExerciseSlot?.MuscleGroup ?? AddedMuscleGroup;

    public bool EffectiveIsBodyweight => ExerciseSlot is null || IsOneOffSwap
        ? AddedIsBodyweight
        : ExerciseSlot.IsBodyweight;

    /// <summary>True when a plan exercise was swapped for a different one in this session only.</summary>
    public bool IsOneOffSwap => ExerciseSlot is not null
        && !string.Equals(ExerciseName, ExerciseSlot.ExerciseName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Snapshot of the exercise name at time of session creation.</summary>
    [Required]
    [StringLength(100)]
    public string ExerciseName { get; set; } = string.Empty;

    public int TargetSets { get; set; }

    public int RepsMin { get; set; }

    public int RepsMax { get; set; }

    /// <summary>Weight planned at session creation. Null means the user has not established a starting weight.</summary>
    public double? SuggestedWeight { get; set; }

    [NotMapped]
    public double? PreviousHeaviestWeight { get; set; }

    [NotMapped]
    public PplPreviousSet? PreviousProgressionSet { get; set; }

    /// <summary>Older open workouts may have been planned below the best working weight.</summary>
    public double? EffectiveSuggestedWeight => EffectiveIsBodyweight ? null
        : PreviousHeaviestWeight is double best ? Math.Max(best, SuggestedWeight ?? 0) : SuggestedWeight;

    public int OrderInSession { get; set; }

    /// <summary>Selected equipment or the equipment captured when logging a set.</summary>
    public int? BarId { get; set; }
    public Bar? Bar { get; set; }

    [NotMapped]
    public LoadingType? DefaultLoadingType { get; set; }

    public bool IsCompleted => Sets.Count > 0 && Sets.All(s => s.IsCompleted);

    public ICollection<PplSessionSet> Sets { get; set; } = [];
}
