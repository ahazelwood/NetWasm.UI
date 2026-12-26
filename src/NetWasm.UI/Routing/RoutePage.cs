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
/// What an outlet keeps besides the page it shows. Held by the outlet's effect, whose action it wraps, so that an outlet
/// is no bigger in an app that keeps no page. Goes with that effect when the outlet is shown in a new place.
/// </summary>
internal sealed class KeptLevel
{
    private readonly Action sync;

    /// <summary>The pages put aside, or null.</summary>
    public KeptStore? Store;

    /// <summary>The page shown now.</summary>
    public RoutePage? Current;

    /// <summary>True when the shown page is being reloaded: it goes, rather than be put aside.</summary>
    public bool Discard;

    private KeptLevel(Action sync) => this.sync = sync;

    /// <summary>What the outlet behind <paramref name="effect"/> keeps; null for any other effect.</summary>
    public static KeptLevel? Of(Effect? effect) => effect?.action?.Target as KeptLevel;

    /// <summary>What a shown outlet keeps: called once its effect runs.</summary>
    public static KeptLevel Of(RouteOutlet level)
    {
        var effect = level.effect!;
        if (Of(effect) is { } found)
        {
            return found;
        }

        var keeps = new KeptLevel(effect.action!);
        effect.action = keeps.Sync;
        return keeps;
    }

    private void Sync() => sync();
}

/// <summary>
/// One built page of an outlet, in an app that keeps pages. The outlet itself holds the page it shows, as in any app;
/// this holds what belongs to the page while it's put aside. What is built in the page finds it as context, so an
/// outlet that a lazy page builds while put aside joins this page and not the one shown.
/// </summary>
internal sealed class RoutePage
{
    private static readonly object Key = new();

    public readonly RouteOutlet Level;
    public readonly Route? Route;
    public readonly RouteParams Params;
    public readonly Scope Scope;

    /// <summary>For a page of a route that keeps pages: its state while put aside.</summary>
    public KeptContent? Kept;

    /// <summary>True while it's put aside; the fields below hold what the outlet had for it.</summary>
    public bool Aside;
    public Node? Node;
    public Signal<string>? Remainder;
    public RouteOutlet? FirstInner;

    public RoutePage(RouteOutlet level)
    {
        Level = level;
        Route = level.ShownRoute;
        Params = level.ShownParams!;
        Scope = level.pageScope!;
        Scope.SetContext(Key, this);
    }

    /// <summary>The page of <paramref name="level"/> that <paramref name="scope"/> is in; null for one built before the app kept any.</summary>
    public static RoutePage? Around(Scope? scope, RouteOutlet? level) =>
        scope is not null && scope.TryGetContext(Key, out var found) && ((RoutePage)found!).Level == level ? (RoutePage)found : null;

    /// <summary>True when the page, and each page around it, is the one its outlet shows.</summary>
    public bool IsShown
    {
        get
        {
            for (var page = this; page is not null; page = page.Level.In)
            {
                if (page.Level.pageScope != page.Scope)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Takes the page from the outlet, which shows nothing then.</summary>
    public void Take()
    {
        Node = Level.page;
        Remainder = Level.remainder;
        FirstInner = Level.FirstInner;
        Aside = true;
        Level.page = null;
        Level.pageScope = null;
        Level.remainder = null;
        Level.FirstInner = null;
        KeptLevel.Of(Level).Current = null;
    }

    /// <summary>Gives the page back to the outlet.</summary>
    public void Return()
    {
        Level.page = Node;
        Level.pageScope = Scope;
        Level.remainder = Remainder;
        Level.FirstInner = FirstInner;
        KeptLevel.Of(Level).Current = this;
        Aside = false;
        Node = null;
        Remainder = null;
        FirstInner = null;
    }
}
