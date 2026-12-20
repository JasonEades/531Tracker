namespace FiveThreeOneTracker.Models;

/// <summary>The heaviest logged weight for an accessory.</summary>
public sealed record AccessoryWeightOption(int AccessoryId, string Name, double Weight, int Reps, DateTime LastUsed)
{
    public int Sets { get; init; }
    public string? Notes { get; init; }
}

public sealed class AccessoryUsageSuggestion
{
    public double Weight { get; init; }
    public int Reps { get; init; }
    public int Sets { get; init; }
    public string? Notes { get; init; }
    public DateTime? LastPerformed { get; init; }

    /// <summary>Program supplying the weight when it came from outside the accessory log.</summary>
    public string? Source { get; init; }
}

/// <summary>
/// One pickable exercise for 5/3/1 accessory work. Key is "a:{accessoryId}" for an existing accessory or
/// "d:{exerciseDefinitionId}" for a library exercise that has not been logged as an accessory yet.
/// </summary>
public sealed record AccessoryExerciseOption(string Key, string Name, bool IsCardio)
{
    public string? Equipment { get; init; }
}
