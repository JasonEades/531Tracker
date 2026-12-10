using FiveThreeOneTracker.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class WorkoutFinishControlsTests
{
    [Theory]
    [InlineData(0, 12, "Finish with 0 of 12 sets logged", "Skip workout")]
    [InlineData(8, 12, "Finish with 8 of 12 sets logged", "Discard workout")]
    [InlineData(12, 12, "Finish workout", "Discard workout")]
    public async Task FinishAndSkipLabelsReflectLoggedSets(int setsDone, int setsTotal, string finishLabel, string skipLabel)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var finish = await renderer.RenderComponentAsync<FinishWorkoutButton>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(FinishWorkoutButton.SetsDone)] = setsDone,
                    [nameof(FinishWorkoutButton.SetsTotal)] = setsTotal
                }));
            var skip = await renderer.RenderComponentAsync<SkipWorkoutButton>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(SkipWorkoutButton.HasLoggedWork)] = setsDone > 0 }));

            Assert.Contains(finishLabel, finish.ToHtmlString());
            Assert.Contains(skipLabel, skip.ToHtmlString());
        });
    }
}
