using FiveThreeOneTracker.Data;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

/// <summary>Matches exercise snapshots across programs without guessing between different equipment or variations.</summary>
internal sealed class ExerciseMovementKeys
{
    private readonly Dictionary<string, string> aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> keys = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<ExerciseMovementKeys> LoadAsync(AppDbContext db, string userId)
    {
        var definitions = await db.ExerciseDefinitions.AsNoTracking()
            .Where(d => (d.UserId == null || d.UserId == userId)
                && (d.Equipment == "Cable" || d.Equipment == "Barbell" || d.Equipment == "Dumbbell" || d.Equipment == "Machine"))
            .OrderByDescending(d => d.UserId != null)
            .Select(d => new { d.Name, d.Equipment })
            .ToListAsync();

        // Only merge an equipment prefix when the catalog confirms it belongs to the movement.
        var result = new ExerciseMovementKeys();
        foreach (var d in definitions)
            result.aliases.TryAdd(MovementKey($"{d.Equipment} {d.Name}"), MovementKey(d.Name));
        return result;
    }

    public string For(string name)
    {
        if (keys.TryGetValue(name, out var cached)) return cached;
        var key = MovementKey(name);
        return keys[name] = aliases.GetValueOrDefault(key, key);
    }

    private static string MovementKey(string name)
    {
        if (name.Any(c => !char.IsAscii(c) && char.IsLetterOrDigit(c)))
            return ExerciseHistoryService.BuildKey(name);

        var tokens = ExerciseNameMatcher.Tokenize(name);
        var mainName = tokens.FirstOrDefault() == "barbell" ? tokens.Skip(1) : tokens;
        if (EstimatedStrengthProfile.MainLiftNameType(string.Join(" ", mainName)) is { } lift)
            return $"lift:{lift}";
        return tokens.Count == 0 ? name.Trim().ToLowerInvariant()
            : string.Join(" ", tokens.Distinct().Order(StringComparer.Ordinal));
    }
}
