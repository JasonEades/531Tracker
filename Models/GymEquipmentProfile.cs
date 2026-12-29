namespace FiveThreeOneTracker.Models;

public sealed class GymEquipmentProfile
{
    public static IReadOnlyList<string> FreeWeights { get; } =
    [
        "Barbell", "Dumbbells", "Kettlebell", "EZ bar", "Trap bar", "Weight plates", "Rack",
        "Flat bench", "Adjustable bench", "Preacher bench", "Box", "Pull-up bar", "Dip bars", "Resistance band", "Ab wheel"
    ];

    public static IReadOnlyList<string> Machines { get; } =
    [
        "Cable station", "Lat pulldown station", "Seated cable row station", "Rope attachment", "Close-grip handle",
        "Chest press machine", "Pec deck machine", "T-bar row machine", "Chest supported row machine",
        "Leg press machine", "Hack squat machine",
        "Leg curl machine", "Leg extension machine", "Calf raise machine", "Seated calf raise machine",
        "Hip abduction machine", "Hip adduction machine"
    ];

    public static IReadOnlyList<string> Options { get; } = [.. FreeWeights, .. Machines];
    public IReadOnlySet<string> Equipment { get; }
    public IReadOnlySet<string> CustomMachines { get; }

    public GymEquipmentProfile(IEnumerable<string> equipment, IEnumerable<string>? customMachines = null)
    {
        Equipment = equipment.Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        CustomMachines = (customMachines ?? []).Select(name => name.Trim()).Concat(Equipment)
            .Except(Options, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static string ValidateMachineName(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 100 || name.Any(char.IsControl) || name.Contains(';') || name.Contains(',')
            || name.Contains(" or ", StringComparison.OrdinalIgnoreCase) || name.EndsWith(" optional", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a single machine name of 1–100 characters without commas, semicolons, “ or ” or a trailing “optional”.");
        if (IsBuiltIn(name.ToLowerInvariant()))
            throw new ArgumentException("That equipment is already listed. Select it above.");
        return name;
    }

    public GymExerciseAvailability Check(string? requirements)
    {
        if (string.IsNullOrWhiteSpace(requirements)) return GymExerciseAvailability.Unknown;

        var unknown = false;
        var groups = requirements.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (groups.Length == 0) return GymExerciseAvailability.Unknown;

        foreach (var group in groups)
        {
            if (group.EndsWith(" optional", StringComparison.OrdinalIgnoreCase)) continue;

            var alternatives = group.ToLowerInvariant().Split(" or ", StringSplitOptions.TrimEntries);
            if (alternatives.Any(IsAvailable)) continue;
            if (alternatives.All(IsKnown)) return GymExerciseAvailability.MissingEquipment;
            unknown = true;
        }

        return unknown ? GymExerciseAvailability.Unknown : GymExerciseAvailability.Available;
    }

    public bool CanPerform(string? requirements) => Check(requirements) == GymExerciseAvailability.Available;

    private bool IsAvailable(string equipment) => equipment switch
    {
        "bodyweight" => true,
        "bench" or "flat bench" => Equipment.Contains("Flat bench") || Equipment.Contains("Adjustable bench"),
        _ => Equipment.Contains(CanonicalName(equipment))
    };

    private bool IsKnown(string equipment) => CustomMachines.Contains(equipment) || IsBuiltIn(equipment);

    private static bool IsBuiltIn(string equipment) => equipment is "bodyweight" or "bench"
        || Options.Contains(CanonicalName(equipment), StringComparer.OrdinalIgnoreCase);

    private static string CanonicalName(string equipment) => equipment switch
    {
        "dumbbell" => "Dumbbells",
        "kettlebells" => "Kettlebell",
        "incline bench" => "Adjustable bench",
        "cable" => "Cable station",
        "weight" => "Weight plates",
        "chest-supported row machine" => "Chest supported row machine",
        _ => equipment
    };
}

public enum GymExerciseAvailability { Available, MissingEquipment, Unknown }
