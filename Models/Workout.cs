namespace FiveThreeOneTracker.Models;

public class Workout
{
    public int Id { get; set; }

    public int WeekId { get; set; }
    public Week Week { get; set; } = null!;

    public LiftType MainLiftType { get; set; }

    public WorkoutStatus Status { get; set; } = WorkoutStatus.NotStarted;

    /// <summary>Closed without training (e.g. injury): completes its slot in the cycle but logs no sets.</summary>
    public bool IsSkipped { get; set; }

    public int RestSeconds { get; set; } = 90;

    public DateTime OccurredOn { get; set; } = DateTime.UtcNow;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? CompletedAt { get; set; }

    public string? Notes { get; set; }

    /// <summary>Optional bar override for this workout's plate calculations. Null = use the user's default bar.</summary>
    public int? BarId { get; set; }
    public Bar? Bar { get; set; }

    public ICollection<WorkoutSet> Sets { get; set; } = [];

    public ICollection<WorkoutAccessory> WorkoutAccessories { get; set; } = [];
}
