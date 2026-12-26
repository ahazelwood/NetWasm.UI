using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// Kept pages for <see cref="RouteOutlet"/>, which calls this once <see cref="KeptHooks.Pages"/> is set, so an app that
/// keeps no page has none of this code.
/// </summary>
internal static class KeptPages
{
    /// <summary>Called by <see cref="Route.KeepAlive"/> and <see cref="RouteOutlet.MaxKeptPages"/>.</summary>
    public static void Enable() => KeptHooks.Pages = KeptHooks.InUse ??= new object();

    /// <summary>Called with a new page's scope in place, before the page is built.</summary>
    public static void Open(RouteOutlet level)
    {
        if (level.ShownRoute is { } route && level.ShouldKeep(route))
        {
            _ = new KeptContent(level.pageScope!, level, route, level.ShownParams!)
            {
                Remainder = level.remainder,
                Limit = route.MaxKept > 0 ? route.MaxKept : KeptHooks.Limits is not null && level.MaxKeptPages > 0 ? int.MaxValue : 1,
            };
        }
    }

    /// <summary>
    /// Takes the shown page away, puts it aside or disposes it, and puts back a page kept for the route shown now. The
    /// page's scope is null after it when a page has to be built.
    /// </summary>
    public static ExceptionDispatchInfo? Swap(RouteOutlet level)
    {
        // First: when an override throws, nothing has changed yet, as in an app that keeps no page.
        if (level.page is { } node)
        {
            KeptContent.Leaving(level.pageScope, node);
            level.RemovePage(node);
        }

        // Before the shown page is put aside, or its limit could push the wanted one out.
        ExceptionDispatchInfo? error = null;
        var back = level.ShownRoute is { } route ? KeptContent.Take(level, route, level.ShownParams!, ref error) : null;
        var kept = KeptContent.Of(level.pageScope);
        error = KeptContent.Leave(level.pageScope, level.page,
            KeptHooks.Limits is not null && level.MaxKeptPages is > 0 and var max ? max : int.MaxValue, error);
        level.page = back?.Node;
        level.pageScope = back?.Scope;
        level.remainder = back?.Remainder;

        // Told again when the outlets in a page came or went without being built or disposed: a RefreshIf or a cleanup
        // above can have asked for a route name. Not otherwise, or each new outlet would have every name made again.
        if (back is not null || kept is not null)
        {
            level.Router.OutletChanged(level);
        }

        if (back is not null)
        {
            level.InsertPage(back.Node!);

            // The path below this page may have changed while it was put aside; the outlets in it read it now.
            if (level.remainder is { } remainder)
            {
                remainder.Value = level.Rest;
            }

            back.Show(wholePage: level.Router.PeekPath().IndexOf('#') < 0);
        }

        return error;
    }

    /// <summary>The outlets of a <c>Reload(RouteLevel.All)</c>, whose kept pages go too once that reload commits.</summary>
    internal sealed class AllTargets : List<RouteOutlet>
    {
    }

    /// <summary>
    /// True while the page <paramref name="guard"/> was added in is shown, and each page around it. A hidden tab around
    /// it doesn't count: what the user typed there is still in the page.
    /// </summary>
    public static bool IsShown(NavigationPipeline.Entry guard)
    {
        for (var content = KeptContent.Around(guard.PageScope); content is not null; content = content.Outer)
        {
            if (content is { Route: not null, Scope: { Paused: true } })
            {
                return false;
            }
        }

        return guard.Page!.pageScope == guard.PageScope;
    }

    /// <summary>Disposes the pages put aside, of <paramref name="route"/> or of all routes.</summary>
    public static void Remove(Route? route) =>
        Scheduler.Batch(() =>
        {
            KeptContent.Mark(null, route);
            Tracker.Untracked(Sweep);
        });

    /// <summary>See <see cref="RouteOutlet.FollowTable"/>.</summary>
    public static void Follow(RouteOutlet level, IReadOnlyList<Route> table, bool stays)
    {
        KeptContent.MarkMissing(level, table, KeptContent.Of(level.pageScope));
        if (stays)
        {
            Tracker.Untracked(Sweep);
        }
    }

    private static void Sweep() => KeptContent.Sweep(null)?.Throw();
}
