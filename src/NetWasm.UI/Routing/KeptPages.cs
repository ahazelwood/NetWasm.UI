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
            var page = new KeptPage(level, route);
            if (KeptHooks.RunsHidden is not null)
            {
                page.RunsHidden = KeptRoute.Find(route) is { RunsHidden: true };
            }
        }
    }

    /// <summary>
    /// Takes the shown page away, puts it aside or disposes it, and puts back a page kept for the route shown now. The
    /// page's scope is null after it when a page has to be built.
    /// </summary>
    public static ExceptionDispatchInfo? Swap(RouteOutlet level)
    {
        ExceptionDispatchInfo? error = null;

        // Found before the shown page is put aside, or its limit could push the wanted one out.
        var back = FindBack(level, ref error);
        if (level.pageScope is { } scope)
        {
            // Not kept, or it goes. A page that failed to build has a scope but no node.
            var node = level.page;
            var old = node is not null && KeptPage.Around(scope, level) is { Goes: false } kept && level.HasRoute((Route)kept.Group!) ? kept : null;
            if (old is not null)
            {
                old.Node = node;
                old.Hide();
                try
                {
                    level.RemovePage(node!);
                }
                catch (Exception ex)
                {
                    // It may still be in the DOM; its nodes go with its scope.
                    error ??= ExceptionDispatchInfo.Capture(ex);
                    old = null;
                }
            }
            else if (node is not null)
            {
                level.RemovePage(node);
            }

            if (old is null)
            {
                error = scope.DisposeAll(error);
            }
            else
            {
                old.Remainder = level.remainder;
                old.FirstInner = level.FirstInner;
            }

            level.page = null;
            level.pageScope = null;
            level.remainder = null;
            level.FirstInner = null;
            if (old is not null)
            {
                error = KeptStore.For(level).Add(old, Limit(level, (Route)old.Group!),
                    KeptHooks.Limits is not null && level.MaxKeptPages is > 0 and var max ? max : int.MaxValue, error);
            }
        }

        if (back is null)
        {
            return error;
        }

        level.page = back.Node;
        level.pageScope = back.Scope;
        level.remainder = back.Remainder;
        level.FirstInner = back.FirstInner;
        back.FirstInner = null;
        back.Hidden = false;

        // Told again, now that the outlets in the page are back: a RefreshIf or a cleanup above can have asked for a
        // route name, and the names made then lack theirs.
        level.Router.OutletChanged(level);
        try
        {
            level.InsertPage(back.Node!);
        }
        catch
        {
            _ = back.Scope.DisposeAll();
            level.page = null;
            level.pageScope = null;
            throw;
        }

        // The path below this page may have changed while it was put aside; the outlets in it read it now.
        if (level.remainder is { } remainder)
        {
            remainder.Value = level.Rest;
        }

        back.Show(level.effect!, page: level.Router.PeekPath().IndexOf('#') < 0);
        return error;
    }

    private static int Limit(RouteOutlet level, Route route) =>
        KeptRoute.Find(route) is { Pages: > 0 and var pages } ? pages : KeptHooks.Limits is not null && level.MaxKeptPages > 0 ? int.MaxValue : 1;

    /// <summary>Takes the page kept for what is matched now out of the store; null when there is none, or it is stale and has gone.</summary>
    private static KeptPage? FindBack(RouteOutlet level, ref ExceptionDispatchInfo? error)
    {
        if (KeptStore.Of(level.effect) is { } store && level.ShownRoute is { } route)
        {
            for (var c = store.First; c is not null; c = c.Next)
            {
                if (c.Group == route && !c.Goes && ((KeptPage)c).Params.SameAs(level.ShownParams!))
                {
                    store.Remove(c);
                    if (!c.IsStale(ref error))
                    {
                        return (KeptPage)c;
                    }

                    error = c.Scope.DisposeAll(error);
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>The outlets of a <c>Reload(RouteLevel.All)</c>, whose kept pages go too once that reload commits.</summary>
    internal sealed class AllTargets : List<RouteOutlet>
    {
    }

    public static void RebuildAll(RouteOutlet level)
    {
        var error = KeptStore.Of(level.effect) is { } store ? Drop(store, null, null) : null;
        level.Rebuild();
        error?.Throw();
    }

    /// <summary>
    /// True while the page <paramref name="guard"/> was added in is shown, and each page around it. A hidden tab around
    /// it doesn't count: what the user typed there is still in the page.
    /// </summary>
    public static bool IsShown(NavigationPipeline.Entry guard)
    {
        for (var content = KeptContent.Around(guard.PageScope); content is not null; content = content.Outer)
        {
            if (content is KeptPage { Hidden: true })
            {
                return false;
            }
        }

        return guard.Page!.pageScope == guard.PageScope;
    }

    /// <summary>Disposes the pages put aside, of <paramref name="route"/> or of all routes, in every outlet of <paramref name="router"/>.</summary>
    public static void Remove(Router router, Route? route) =>
        Scheduler.Batch(() => Tracker.Untracked(() => Remove(router.FirstRoot, route, null)?.Throw()));

    private static ExceptionDispatchInfo? Remove(RouteOutlet? first, Route? route, ExceptionDispatchInfo? error)
    {
        for (var level = first; level is not null; level = level.Next)
        {
            error = Remove(level.FirstInner, route, error);
            if (KeptStore.Of(level.effect) is { } store)
            {
                error = Drop(store, route, error);
                for (var c = store.First; c is not null; c = c.Next)
                {
                    error = Remove(((KeptPage)c).FirstInner, route, error);
                }
            }
        }

        return error;
    }

    /// <summary>Drops the pages of <paramref name="route"/>, or all of them.</summary>
    private static ExceptionDispatchInfo? Drop(KeptStore store, Route? route, ExceptionDispatchInfo? error)
    {
        for (var c = store.First; c is not null; c = c.Next)
        {
            c.Goes |= route is null || c.Group == route;
        }

        return store.Drop(error);
    }

    /// <summary>Whether <paramref name="route"/> is in the outlet's table now (see <see cref="RouteOutlet.HasRoute"/>).</summary>
    public static bool Contains(RouteOutlet level, Route route)
    {
        var table = level.GetRoutes();
        for (var i = 0; i < table.Count; i++)
        {
            if (table[i] == route)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Drops the pages in <paramref name="store"/> whose route leaves the table (see <see cref="RouteOutlet.FollowTable"/>).</summary>
    public static void Follow(RouteOutlet level, KeptStore store)
    {
        void Create() => _ = new Effect(() =>
        {
            var table = level.GetRoutes();
            if (store.First is null)
            {
                return;
            }

            // Not a HashSet: every app has this Dictionary already (a scope's contexts), and a HashSet is code of its own.
            var known = new Dictionary<object, object?>();
            for (var i = 0; i < table.Count; i++)
            {
                known[table[i]] = null;
            }

            for (var c = store.First; c is not null; c = c.Next)
            {
                c.Goes |= !known.TryGetValue(c.Group!, out _);
            }

            Tracker.Untracked(() => store.Drop(null)?.Throw());
        });

        if (level.Place is { } owner)
        {
            owner.Run(Create);
        }
        else
        {
            Create();
        }
    }
}
