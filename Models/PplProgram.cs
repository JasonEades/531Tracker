using System.ComponentModel.DataAnnotations;

namespace FiveThreeOneTracker.Models;

public class PplProgram
{
    public const int UpperLowerDaysPerWeek = 5;
    public const int FullBodyMinDays = 2;
    public const int FullBodyMaxDays = 6;
    public const string FullBodyName = "Full Body";

    public int Id { get; set; }

    /// <summary>Owner user ID (Identity).</summary>
    public string? UserId { get; set; }

    [Required]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Number of planned workouts in each rotation.</summary>
    public int DaysPerWeek { get; set; } = 3;
    public TrainingSplit Split { get; set; } = TrainingSplit.Ppl;

    public bool IsUpperLower => Split == TrainingSplit.Ppl && DaysPerWeek == UpperLowerDaysPerWeek;
    public string SplitAbbreviation => GetSplitAbbreviation(Split, DaysPerWeek);
    public static string GetSplitAbbreviation(TrainingSplit split, int daysPerWeek) =>
        split == TrainingSplit.FullBody ? FullBodyName : daysPerWeek == UpperLowerDaysPerWeek ? "PPL UL" : "PPL";
    public string SplitName => Split == TrainingSplit.FullBody ? FullBodyName : IsUpperLower ? "Push/Pull/Legs/Upper/Lower" : "Push/Pull/Legs";

    public bool IsActive { get; set; }
    internal bool NeedsUpperLowerExerciseBackfill { get; set; }

    /// <summary>Set when the user ends the program; inactive programs without it are paused and can be resumed.</summary>
    public DateTime? EndedAt { get; set; }

    public bool IsEnded => EndedAt.HasValue;

    public string StatusLabel => IsActive ? "Active" : IsEnded ? "Ended" : "Paused";

    [StringLength(500)]
    public string? Notes { get; set; }

    public ICollection<PplDayTemplate> DayTemplates { get; set; } = [];
    public ICollection<PplSession> Sessions { get; set; } = [];
    public ICollection<PplWeek> Weeks { get; set; } = [];
}
