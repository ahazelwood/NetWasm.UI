using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>A page put aside by <c>Route(…, keep: n)</c>: out of the DOM, with its scope, state and scroll position.</summary>
internal sealed class KeptPage
{
    public KeptPage(RouteOutlet level, double scrollY)
    {
        Route = level.pageRoute!;
        Params = level.pageParams!;
        Page = level.page!;
        Scope = level.pageScope!;
        Remainder = level.remainder;
        FirstInner = level.FirstInner;
        Hooks = level.Hooks;
        ScrollY = scrollY;
    }

    public Route Route { get; }
    public RouteParams Params { get; }
    public Node Page { get; }
    public Scope Scope { get; }
    public Signal<string>? Remainder { get; }
    public RouteOutlet? FirstInner { get; }
    public PageHooks? Hooks { get; }
    public double ScrollY { get; }
}

/// <summary>
/// The <see cref="Html.OnActivated"/> and <see cref="Html.OnDeactivated"/> callbacks of a kept page. A kept page
/// inside another kept page is active only while both are shown.
/// </summary>
internal sealed class PageHooks
{
    private readonly PageHooks? parent;
    private List<PageHooks>? children;
    private List<Action>? activated;
    private List<Action>? deactivated;
    private bool shown = true;

    public PageHooks(PageHooks? parent)
    {
        this.parent = parent;
        if (parent is not null)
        {
            (parent.children ??= new List<PageHooks>()).Add(this);
        }
    }

    public bool Active => shown && (parent is null || parent.Active);

    /// <summary>Adds <paramref name="callback"/>, run in the scope adding it, so timers it starts go with the page.</summary>
    /// <returns>The callback as it will run.</returns>
    public Action Add(bool onActivated, Action callback)
    {
        var list = onActivated ? activated ??= new List<Action>() : deactivated ??= new List<Action>();
        var scope = Scope.Current;
        Action run = scope is null ? callback : () => scope.Run(callback);
        list.Add(run);

        // A callback added by a page nested in this one goes with that page.
        scope?.Register(new Removal(list, run));
        return run;
    }

    public void Remove() => parent?.children?.Remove(this);

    public void SetShown(bool value)
    {
        if (shown == value)
        {
            return;
        }

        var was = Active;
        shown = value;
        Changed(was);
    }

    private void Changed(bool was)
    {
        var now = Active;
        if (was == now)
        {
            return;
        }

        // Inner pages go first when hiding, and last when showing.
        if (!now)
        {
            ChildrenChanged(was);
        }

        if ((now ? activated : deactivated) is { } list)
        {
            foreach (var callback in list.ToArray())
            {
                callback();
            }
        }

        if (now)
        {
            ChildrenChanged(was);
        }
    }

    private void ChildrenChanged(bool was)
    {
        if (children is null)
        {
            return;
        }

        foreach (var child in children.ToArray())
        {
            child.Changed(child.shown && was);
        }
    }

    private sealed class Removal : IDisposable
    {
        private readonly List<Action> list;
        private readonly Action callback;

        public Removal(List<Action> list, Action callback)
        {
            this.list = list;
            this.callback = callback;
        }

        public void Dispose() => list.Remove(callback);
    }

    /// <summary>Takes a disposed kept page's hooks out of the kept page around it.</summary>
    internal sealed class Unlink : IDisposable
    {
        private readonly PageHooks hooks;

        public Unlink(PageHooks hooks) => this.hooks = hooks;

        public void Dispose() => hooks.Remove();
    }
}

/// <summary>
/// Kept pages (<c>Route(…, keep: n)</c>). Plugged into <see cref="Routes"/> and <see cref="Router"/> through
/// delegates by <see cref="Enable"/>, so an app without kept pages doesn't include this code.
/// </summary>
internal static class KeptPages
{
    private static readonly object HooksKey = new();

    public static void Enable()
    {
        if (RouteOutlet.KeepHook is not null)
        {
            return;
        }

        RouteOutlet.KeepHook = Keep;
        RouteOutlet.RestoreHook = Restore;
        RouteOutlet.HiddenHook = IsHidden;
        RouteOutlet.DropKept = DropMissing;
        RouteOutlet.PageBuilding = AddHooks;
        Router.CaptureScroll = router => router.ScrollBefore = router.History is IBrowserHistory browser ? browser.ScrollY : 0;
    }

    public static void OnActivated(Action callback) => Add(true, callback);

    public static void OnDeactivated(Action callback) => Add(false, callback);

    private static void Add(bool onActivated, Action callback)
    {
        if (Scope.Current is not { } scope || !scope.TryGetContext(HooksKey, out var found))
        {
            return;     // not in a kept page: never runs
        }

        var hooks = (PageHooks)found!;
        var run = hooks.Add(onActivated, callback);
        if (onActivated)
        {
            // Also when the page is first shown, as Vue's onActivated does.
            Lifecycle.OnMount(() =>
            {
                if (hooks.Active)
                {
                    run();
                }
            });
        }
    }

    /// <summary>Gives a kept route's page its activation hooks, before it's built.</summary>
    private static void AddHooks(RouteOutlet level, Route route)
    {
        var scope = level.pageScope!;
        PageHooks? parent = null;
        if (level.owner is { } owner && owner.TryGetContext(HooksKey, out var found))
        {
            parent = (PageHooks)found!;
        }

        var hooks = level.Hooks = new PageHooks(parent);
        scope.SetContext(HooksKey, hooks);
        if (parent is not null)
        {
            scope.Register(new PageHooks.Unlink(hooks));
        }
    }

    /// <summary>Puts the shown page aside instead of disposing it, when its route keeps pages.</summary>
    private static bool Keep(RouteOutlet level)
    {
        if (level.pageRoute is not { } route || !level.ShouldKeep(route))
        {
            return false;
        }

        level.RemovePage(level.page!);
        var kept = new KeptPage(level, level.router!.ScrollBefore);
        var list = level.Kept ??= new List<KeptPage>();
        list.Insert(0, kept);
        kept.Hooks?.SetShown(false);

        // Past the route's limit, the oldest kept page of that route is disposed.
        var count = 0;
        for (var i = 0; i < list.Count; i++)
        {
            if (route.Keep > 0 && list[i].Route == route && ++count > route.Keep)
            {
                list[i].Scope.Dispose();
                list.RemoveAt(i--);
            }
        }

        // And past the Routes' own limit, the page put aside longest ago, whatever its route.
        while (list.Count > level.MaxKeptPages)
        {
            list[list.Count - 1].Scope.Dispose();
            list.RemoveAt(list.Count - 1);
        }

        return true;
    }

    /// <summary>Puts a kept page back when its route and parameters are shown again.</summary>
    private static bool Restore(RouteOutlet level)
    {
        var list = level.Kept;
        var route = level.ShownRoute;
        if (list is null || route is null)
        {
            return false;
        }

        for (var i = 0; i < list.Count; i++)
        {
            var kept = list[i];
            if (kept.Route != route || !kept.Params.SameAs(level.ShownParams!))
            {
                continue;
            }

            list.RemoveAt(i);
            level.page = kept.Page;
            level.pageScope = kept.Scope;
            level.pageRoute = kept.Route;
            level.pageParams = kept.Params;
            level.remainder = kept.Remainder;
            level.FirstInner = kept.FirstInner;
            level.Hooks = kept.Hooks;
            level.InsertPage(kept.Page);

            // The path may have changed below this page while it was put aside.
            if (kept.Remainder is { } remainder)
            {
                remainder.Value = level.shownRest;
            }

            for (var inner = kept.FirstInner; inner is not null; inner = inner.Next)
            {
                if (inner.IsLive)
                {
                    inner.Resync();
                }
            }

            RouteOutlet.TitleChanged?.Invoke(level);
            level.router!.LevelChanged?.Invoke();

            var history = level.router.History;
            Scheduler.AfterFlush(() =>
            {
                if (level.pageScope != kept.Scope)
                {
                    return;     // put aside again before the DOM caught up
                }

                if (history is IBrowserHistory browser)
                {
                    browser.ScrollTo(kept.ScrollY);
                }

                kept.Hooks?.SetShown(true);
            });

            return true;
        }

        return false;
    }

    /// <summary>True while <paramref name="level"/> is inside a kept page that isn't shown.</summary>
    private static bool IsHidden(RouteOutlet level)
    {
        for (var l = level; l.Outer is { } outer; l = outer)
        {
            if (outer.pageScope != l.OuterPage)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Disposes kept pages whose route has left a reactive table.</summary>
    private static void DropMissing(RouteOutlet level, IReadOnlyList<Route> table)
    {
        if (level.Kept is not { } list)
        {
            return;
        }

        for (var i = list.Count - 1; i >= 0; i--)
        {
            var found = false;
            for (var t = 0; t < table.Count; t++)
            {
                found |= table[t] == list[i].Route;
            }

            if (!found)
            {
                list[i].Scope.Dispose();
                list.RemoveAt(i);
            }
        }
    }
}
