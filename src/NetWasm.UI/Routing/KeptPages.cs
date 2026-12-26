using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// Kept pages for <see cref="RouteOutlet"/>. Plugged in by <see cref="Enable"/>, which <see cref="Route.KeepAlive"/>
/// and <see cref="RouteOutlet.MaxKeptPages"/> call, so an app that keeps no page has none of this code.
/// </summary>
internal static class KeptPages
{
    public static void Enable()
    {
        KeptHooks.Swap ??= Swap;
        KeptHooks.Opened ??= Opened;
        KeptContent.Enable();
    }

    private static void Opened(RouteOutlet level)
    {
        var page = new RoutePage(level);
        KeptLevel.Of(level).Current = page;
        if (page.Route is { } route && level.ShouldKeep(route))
        {
            page.Kept = new KeptContent(page.Scope, page, route, KeptRoute.Find(route) is { RunsHidden: true });
        }
    }

    private static ExceptionDispatchInfo? Swap(RouteOutlet level)
    {
        ExceptionDispatchInfo? error = null;
        var keeps = KeptLevel.Of(level);

        // Found before the shown page is put aside, or its limit could push the wanted one out.
        var back = FindBack(level, keeps, ref error);
        if (keeps.Current is { Kept: { } kept } old && old.Scope == level.pageScope && level.page is { } node
            && !keeps.Discard && Contains(level.GetRoutes(), old.Route!))
        {
            kept.Node = node;
            kept.Hide();
            try
            {
                level.RemovePage(node);
                old.Take();
                keeps.Store ??= Follow(level);
                error = keeps.Store.Add(kept, Limit(level, old.Route!), level.MaxKeptPages is > 0 and var max ? max : int.MaxValue, error);
            }
            catch (Exception ex)
            {
                // It may still be in the DOM; its nodes go with its scope.
                error = kept.Scope.DisposeAll(ExceptionDispatchInfo.Capture(ex));
                level.page = null;
                level.pageScope = null;
            }
        }

        keeps.Discard = false;
        if (level.pageScope is { } scope)
        {
            // Not kept. A page that failed to build has a scope but no node.
            if (level.page is not null)
            {
                level.RemovePage(level.page);
            }

            error = scope.DisposeAll(error);
            level.page = null;
            level.pageScope = null;
        }

        if (back is null)
        {
            return error;
        }

        var page = (RoutePage)back.Tag!;
        page.Return();

        // Told again, now that the outlets in the page are back: a RefreshIf or a cleanup above can have asked for a
        // route name, and the names made then lack theirs.
        level.Router.OutletChanged(level);
        try
        {
            level.InsertPage(level.page!);
        }
        catch
        {
            _ = page.Scope.DisposeAll();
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
        KeptRoute.Find(route) is { Pages: > 0 and var pages } ? pages : level.MaxKeptPages > 0 ? int.MaxValue : 1;

    /// <summary>Takes the page kept for what is matched now out of the store; null when there is none, or it is stale and has gone.</summary>
    private static KeptContent? FindBack(RouteOutlet level, KeptLevel keeps, ref ExceptionDispatchInfo? error)
    {
        if (keeps.Store is { } store && level.ShownRoute is { } route)
        {
            for (var c = store.First; c is not null; c = c.Next)
            {
                if (c.Group == route && !c.Failed && ((RoutePage)c.Tag!).Params.SameAs(level.ShownParams!))
                {
                    store.Remove(c);
                    if (!c.IsStale(ref error))
                    {
                        return c;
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
        public AllTargets(List<RouteOutlet> targets)
            : base(targets)
        {
        }
    }

    public static void RebuildAll(RouteOutlet level)
    {
        var error = KeptLevel.Of(level.effect)?.Store?.Drop(static _ => true, null);
        level.Rebuild();
        error?.Throw();
    }

    /// <summary>True while the page <paramref name="guard"/> was added in is shown, and each page around it.</summary>
    public static bool IsShown(NavigationPipeline.Entry guard) =>
        guard.Page!.pageScope == guard.PageScope && RoutePage.Around(guard.PageScope, guard.Page) is null or { IsShown: true };

    /// <summary>Disposes the pages put aside, of <paramref name="route"/> or of all routes, in every outlet of <paramref name="router"/>.</summary>
    public static void Remove(Router router, Route? route) =>
        Scheduler.Batch(() => Tracker.Untracked(() => Remove(router.FirstRoot, route, null)?.Throw()));

    private static ExceptionDispatchInfo? Remove(RouteOutlet? first, Route? route, ExceptionDispatchInfo? error)
    {
        for (var level = first; level is not null; level = level.Next)
        {
            error = Remove(level.FirstInner, route, error);
            if (KeptLevel.Of(level.effect)?.Store is { } store)
            {
                error = store.Drop(c => route is null || c.Group == route, error);
                for (var c = store.First; c is not null; c = c.Next)
                {
                    error = Remove(((RoutePage)c.Tag!).FirstInner, route, error);
                }
            }
        }

        return error;
    }

    private static bool Contains(IReadOnlyList<Route> table, Route route)
    {
        for (var i = 0; i < table.Count; i++)
        {
            if (table[i] == route)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Creates the outlet's store, and drops the pages in it whose route leaves the table.</summary>
    private static KeptStore Follow(RouteOutlet level)
    {
        var store = new KeptStore();
        void Create() => _ = new Effect(() =>
        {
            var table = level.GetRoutes();
            if (store.First is null)
            {
                return;
            }

            var known = new HashSet<Route>(table);
            Tracker.Untracked(() => store.Drop(c => !known.Contains((Route)c.Group!), null)?.Throw());
        });

        if (level.Place is { } owner)
        {
            owner.Run(Create);
        }
        else
        {
            Create();
        }

        return store;
    }
}
