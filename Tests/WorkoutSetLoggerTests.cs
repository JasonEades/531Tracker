using FiveThreeOneTracker.Components.Shared;
using FiveThreeOneTracker.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class WorkoutSetLoggerTests
{
    [Theory]
    [InlineData(LoadingType.Barbell, 105, false, "Plates per side", ">25</span>", "These plates load 95 lb total.")]
    [InlineData(LoadingType.Barbell, 45, false, "Plates per side", "Empty bar", null)]
    [InlineData(LoadingType.Barbell, 105, true, null, null, null)]
    [InlineData(LoadingType.Dumbbell, 45, false, "Dumbbell weight", ">45</span>", null)]
    [InlineData(LoadingType.TwoHornMachine, 60, false, "Plates per horn", ">25</span>", "These plates load 50 lb total.")]
    [InlineData(LoadingType.OneHornMachine, 60, false, "Plates on the horn", ">25</span>", "These plates load 50 lb total.")]
    public async Task PlateGuidanceAppearsOnTheInitialRender(LoadingType type, int weight, bool bodyweight,
        string? label, string? guidance, string? total)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<WorkoutSetLogger>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(WorkoutSetLogger.SetLabel)] = "Set 1",
                    [nameof(WorkoutSetLogger.Weight)] = (double)weight,
                    [nameof(WorkoutSetLogger.Bodyweight)] = bodyweight,
                    [nameof(WorkoutSetLogger.Equipment)] = new Bar { LoadingType = type, Weight = type == LoadingType.Barbell ? 45 : 0 },
                    [nameof(WorkoutSetLogger.PlateInventory)] = type == LoadingType.Dumbbell
                        ? null : new[] { new PlateInventory { Weight = 25, PairsAvailable = 1 } }
                }));
            return component.ToHtmlString();
        });

        if (label is null)
            Assert.DoesNotContain("set-plates", html);
        else
        {
            Assert.Contains(label, html);
            Assert.Contains(guidance!, html);
        }

        if (total is not null)
            Assert.Contains(total, html);
        if (type == LoadingType.Dumbbell)
        {
            Assert.DoesNotContain("Plates per side", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "plate-chip-sm"));
        }
    }
}
