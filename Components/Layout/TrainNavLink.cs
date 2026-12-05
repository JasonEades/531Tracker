using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace FiveThreeOneTracker.Components.Layout;

public sealed class TrainNavLink : NavLink
{
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    protected override bool ShouldMatch(string currentUriAbsolute) => base.ShouldMatch(currentUriAbsolute)
        || Navigation.ToBaseRelativePath(currentUriAbsolute).StartsWith("ppl/session/", StringComparison.OrdinalIgnoreCase);
}
