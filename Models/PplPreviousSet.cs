namespace FiveThreeOneTracker.Models;

/// <summary>
/// A completed set of the same exercise. Source is null for the current program and names any fallback.
/// </summary>
public sealed record PplPreviousSet(int SetNumber, int Reps, double? Weight, DateTime OccurredOn, string? Source = null);

public sealed class PplSetHistory
{
    public Dictionary<int, Dictionary<int, PplPreviousSet>> Previous { get; } = [];
    public Dictionary<int, IReadOnlyList<PplPreviousSet>> SameWeight { get; } = [];
}
