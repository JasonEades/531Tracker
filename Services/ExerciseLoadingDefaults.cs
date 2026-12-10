using System.Text.RegularExpressions;
using FiveThreeOneTracker.Models;

namespace FiveThreeOneTracker.Services;

internal static partial class ExerciseLoadingDefaults
{
    public static LoadingType? For(string name, string? equipment = null) =>
        Match(name) ?? Match(equipment ?? "");

    private static LoadingType? Match(string text)
    {
        if (Dumbbell().IsMatch(text))
            return LoadingType.Dumbbell;
        if (OneHorn().IsMatch(text))
            return LoadingType.OneHornMachine;
        if (TwoHornsOrCable().IsMatch(text))
            return LoadingType.TwoHornMachine;
        return LegIsolation().IsMatch(text) ? LoadingType.OneHornMachine : null;
    }

    [GeneratedRegex(@"\b(?:d\.?bs?|dumb[\s-]*b?ell?s?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Dumbbell();

    [GeneratedRegex(@"\b(?:single|one|1)[\s-]+(?:weight[\s-]+)?horns?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OneHorn();

    [GeneratedRegex(@"\b(?:cables?|pulleys?|lat[\s-]+pull[\s-]*downs?|(?:two|double|dual|2)[\s-]+(?:weight[\s-]+)?horns?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TwoHornsOrCable();

    [GeneratedRegex(@"\bleg[\s-]+(?:ext|extensions?|curls?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegIsolation();
}
