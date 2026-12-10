namespace FiveThreeOneTracker.Models;

public enum LoadingType
{
    Barbell = 0,
    Dumbbell = 1,
    TwoHornMachine = 2,
    OneHornMachine = 3
}

/// <summary>A selectable bar or equipment preset for calculating a set's load.</summary>
public class Bar
{
    public int Id { get; set; }

    /// <summary>Owner user ID (Identity).</summary>
    public string? UserId { get; set; }

    public string Name { get; set; } = "";

    public double Weight { get; set; }

    public LoadingType LoadingType { get; set; }

    /// <summary>Used when a workout doesn't explicitly select a bar.</summary>
    public bool IsDefault { get; set; }

    public bool IsPreset => LoadingType != LoadingType.Barbell;

    public string DisplayName => IsPreset ? Name : $"{Name} ({Weight:0.##} lbs)";

    public int LoadingSides => LoadingType switch
    {
        LoadingType.Dumbbell => 0,
        LoadingType.OneHornMachine => 1,
        _ => 2
    };

    public string PlateLoadingLabel => LoadingType switch
    {
        LoadingType.OneHornMachine => "Plates on the horn",
        LoadingType.TwoHornMachine => "Plates per horn",
        _ => "Plates per side"
    };
}
