using FiveThreeOneTracker.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace FiveThreeOneTracker.Services;

public static class ExerciseHelpVideoLinks
{
    // Keys match the exercise IDs in the built-in catalog.
    private static readonly Dictionary<int, string> DefaultVideoIds = new()
    {
        [-1] = "hWbUlkb5Ms4", // Barbell Bench Press
        [-2] = "hChjZQhX1Ls", // Incline DB Press
        [-3] = "_RlRDWO2jfg", // Overhead Press
        [-4] = "3VcKaXpzqRo", // Lateral Raise
        [-5] = "2-LAMcpzODU", // Tricep Pushdown
        [-6] = "YbX7Wd8jQ-Q", // Overhead Tricep Ext
        [-7] = "ZaTM37cfiDs", // Conventional Deadlift
        [-8] = "CAwf7n6Luuc", // Lat Pulldown
        [-9] = "9efgcAjQe7E", // Barbell Row
        [-10] = "GZbfZ033f74", // Cable Row
        [-11] = "sAq_ocpRh_I", // Dumbbell Curl
        [-12] = "zC3nLlEvin4", // Hammer Curl
        [-13] = "eIq5CB9JfKE", // Face Pulls
        [-14] = "TrJVszDm7ik", // Tricep Dips
        [-15] = "XxPnmbSBSZo", // Weighted Pull-ups
        [-16] = "bs_Ej32IYgo", // Back Squat
        [-17] = "_oyxCn2iSjU", // Romanian Deadlift
        [-18] = "ahaJTts1f3s", // Leg Press
        [-19] = "lUH80pneL5w", // Leg Curl
        [-20] = "smIfc3JFDDM", // Standing Calf Raise
        [-21] = "0tn5K9NlCfo", // Hack Squat
        [-22] = "hiLF_pF3EJM", // Bulgarian Split Squat
        [-23] = "4ZDm5EbiFI8", // Leg Extension
        [-24] = "ELOCsoDSmrg", // Seated Leg Curl
        [-25] = "SrqOu55lrYU", // Incline Barbell Bench
        [-26] = "JUDTGZh4rhg", // Cable Fly
        [-27] = "yN6Q1UI_xkE", // Dips
        [-28] = "KDEl3AmZbVE", // T-Bar Row
        [-29] = "DCe8f6vMe9A", // Incline DB Curl
        [-31] = "3ZRe_QpvRPg", // Seated Calf Raise
        [-32] = "pYcpY20QaE8", // Dumbbell Row
        [-34] = "-LhNegiwBZs", // Chin-Ups
        [-35] = "5I3LgiumTJM", // Ab Wheel
        [-36] = "Yrtvs-nEnk0", // Hanging Leg Raise
        [-37] = "E9ShwbwZ1zw", // DB Shoulder Press
        [-38] = "QZEqB6wUPxQ", // Barbell Curl
        [-39] = "Y_7aHqXeCfQ", // Dumbbell Bench Press
        [-41] = "nEF0bv2FW94", // Close-Grip Bench Press
        [-42] = "IODxDxX7oi4", // Push-Up
        [-43] = "lRo9zZ7EwpM", // Machine Chest Press
        [-44] = "10hg4LAa7UQ", // Pec Deck
        [-45] = "LoFb_PBPl9c", // Dumbbell Fly
        [-46] = "kLW7nbw4lcY", // Reverse Fly
        [-47] = "-TKqxK7-ehc", // Reverse Pec Deck
        [-48] = "Z5FA9aq3L6A", // Cable Lateral Raise
        [-49] = "-t7fuZ0KhDA", // Front Raise
        [-51] = "CmjbusFUzck", // Upright Row
        [-52] = "xDt6qbKgLkY", // Dumbbell Shrug
        [-53] = "eGo4IYlbE5g", // Pull-Up
        [-54] = "0-DXJiceG-0", // Chest-Supported Row
        [-56] = "di6xdmulLJc", // Single-Arm Cable Row
        [-57] = "IjoFCmLX7z0", // Close-Grip Lat Pulldown
        [-58] = "iyJ15x6yMEw", // Straight-Arm Pulldown
        [-59] = "Zbs3ko8ycyg", // Preacher Curl
        [-60] = "Jvj2wV0vOYU", // Concentration Curl
        [-61] = "3VLTzIrnb5g", // Wrist Curl
        [-62] = "S0fmDR60X-o", // Skull Crusher
        [-63] = "4Jch_pU8R7s", // Overhead Cable Tricep Extension
        [-64] = "G2mlaEfpEIM", // Close-Grip Push-Up
        [-65] = "v-mQm_droHg", // Front Squat
        [-66] = "MeIiIdhvXT4", // Goblet Squat
        [-67] = "XsrD5y8EIKU", // Sumo Deadlift
        [-68] = "sNmGkfMhma0", // Trap Bar Deadlift
        [-69] = "nWyx81AfTos", // Good Morning
        [-70] = "yTnWiBECvLk", // Barbell Hip Thrust
        [-71] = "Z3cY3d3BBo4", // Glute Bridge
        [-72] = "LRoSqkvpj10", // Walking Lunge
        [-73] = "Q2k3kYbtOcI", // Reverse Lunge
        [-74] = "DxUNi119Qzs", // Step-Up
        [-75] = "iS7atZhcRnw", // Single-Leg Romanian Deadlift
        [-76] = "G_8LItOiZ0Q", // Hip Abduction
        [-77] = "GmRSV_n2E_0", // Hip Adduction
        [-80] = "0KEP6A1deBE", // Cable Crunch
        [-81] = "pSHjTRCQxIw", // Plank
        [-82] = "NXr4Fw8q60o", // Side Plank
        [-83] = "O7iDA3ory-w", // Hanging Knee Raise
        [-84] = "LA6Uc5yIV1c", // Pallof Press
    };

    public static string? GetWatchUrl(ExerciseDefinition exercise)
    {
        var videoId = exercise.HelpVideoOverrides.SingleOrDefault()?.VideoId
            ?? DefaultVideoIds.GetValueOrDefault(exercise.Id);
        return videoId is null ? null : $"https://www.youtube.com/watch?v={videoId}";
    }

    public static string GetSearchUrl(ExerciseDefinition exercise) =>
        "https://www.youtube.com/results?search_query="
        + Uri.EscapeDataString($"{exercise.Name} {exercise.Equipment} exercise demonstration");

    internal static string ParseVideoId(string url)
    {
        if (url.Length <= 2048 && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" && uri.IsDefaultPort && uri.UserInfo.Length == 0)
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            var videoId = uri.Host.ToLowerInvariant() switch
            {
                "youtu.be" when segments is [var shortId] => shortId,
                "youtube.com" or "www.youtube.com" or "m.youtube.com" => segments switch
                {
                    ["watch"] => QueryHelpers.ParseQuery(uri.Query)["v"].ToString(),
                    ["shorts" or "live" or "embed", var pathId] => pathId,
                    _ => null
                },
                _ => null
            };

            if (videoId is { Length: 11 }
                && videoId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return videoId;
        }

        throw new ArgumentException("Enter the link to a specific YouTube video.");
    }
}
