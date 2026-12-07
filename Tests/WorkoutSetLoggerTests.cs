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
    [InlineData(105, false, ">25</span>", "These plates load 95 lb total.")]
    [InlineData(45, false, "Empty bar", null)]
    [InlineData(105, true, null, null)]
    public async Task PlateGuidanceAppearsOnTheInitialRender(int weight, bool bodyweight, string? guidance, string? total)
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
                    [nameof(WorkoutSetLogger.BarWeight)] = 45d,
                    [nameof(WorkoutSetLogger.PlateInventory)] = new[] { new PlateInventory { Weight = 25, PairsAvailable = 1 } }
                }));
            return component.ToHtmlString();
        });

        if (guidance is null)
            Assert.DoesNotContain("Plates per side", html);
        else
        {
            Assert.Contains("Plates per side", html);
            Assert.Contains(guidance, html);
        }

        if (total is not null)
            Assert.Contains(total, html);
    }
}
