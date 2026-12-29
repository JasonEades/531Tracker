namespace FiveThreeOneTracker.Models;

public sealed class ExerciseDefault
{
    public required string UserId { get; set; }
    public int ExerciseDefinitionId { get; set; }
    public int Sets { get; set; }
    public int RepsMin { get; set; }
    public int RepsMax { get; set; }

    public void ApplyTo(PplExerciseSlot slot)
    {
        slot.TargetSets = Sets;
        slot.RepsMin = RepsMin;
        slot.RepsMax = RepsMax;
    }

    public void ApplyTo(PplSessionExercise exercise) => exercise.SetTargets(Sets, RepsMin, RepsMax);
}
