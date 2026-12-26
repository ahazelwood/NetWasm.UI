using System;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// What <see cref="Routing.Route.KeepAlive"/> and <see cref="Routing.Route.RunWhileHidden"/> set. Held by the route's
/// <see cref="Route.Render"/>, which it wraps, so that a route is no bigger in an app that keeps no page.
/// </summary>
internal sealed class KeptRoute
{
    private readonly Route route;
    private readonly Func<RouteParams, Node> render;

    /// <summary>How many pages the route keeps, or 0.</summary>
    public int Pages;

    /// <summary>The effects of its pages run while they're put aside.</summary>
    public bool RunsHidden;

    private KeptRoute(Route route)
    {
        this.route = route;
        render = route.Render;
    }

    // Another route can be made with this one's Render, and keeps nothing by that.
    public static KeptRoute? Find(Route route) => route.Render.Target is KeptRoute kept && kept.route == route ? kept : null;

    public static KeptRoute Of(Route route)
    {
        if (Find(route) is { } found)
        {
            return found;
        }

        var kept = new KeptRoute(route);
        route.Render = kept.Build;
        return kept;
    }

    private Node Build(RouteParams parameters) => render(parameters);
}

/// <summary>
/// A page of a route that keeps pages. The outlet itself holds the page it shows, as in any app; this holds what belongs
/// to the page while it's put aside. What is built in the page finds it as context, so an outlet that a lazy page builds
/// while put aside joins this page and not the one shown.
/// </summary>
internal sealed class KeptPage : KeptContent
{
    public readonly RouteOutlet Level;
    public readonly RouteParams Params;

    /// <summary>What the outlet had for the page, while it's put aside.</summary>
    public Signal<string>? Remainder;
    public RouteOutlet? FirstInner;

    public KeptPage(RouteOutlet level, Route route)
        : base(level.pageScope!, route)
    {
        Level = level;
        Params = level.ShownParams!;
    }

    /// <summary>The kept page of <paramref name="level"/> that <paramref name="scope"/> is in; null when it isn't in one.</summary>
    public static KeptPage? Around(Scope? scope, RouteOutlet? level)
    {
        for (var content = KeptContent.Around(scope); content is not null; content = content.Outer)
        {
            if (content is KeptPage page && page.Level == level)
            {
                return page;
            }
        }

        return null;
    }
}
