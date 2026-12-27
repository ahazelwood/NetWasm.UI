using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// The page lifecycle behind <see cref="Routes"/>: it matches the path against a table of routes and shows the
/// matched page in its own scope. Derive from it to build your own outlet; each step is a method you can override.
/// </summary>
/// <remarks>
/// <para>The steps, in order, when the matched route or its parameters change:</para>
/// <list type="number">
/// <item><see cref="GetRoutes"/> and <see cref="Match"/> find the route.</item>
/// <item>The shown page is taken out with <see cref="RemovePage"/> and its scope is disposed.</item>
/// <item><see cref="BuildPage"/> builds the new page in a fresh scope and <see cref="InsertPage"/> adds it to the DOM.</item>
/// </list>
/// <para>Nesting, titles and <see cref="Router.Match"/> work the same for any outlet: an outlet built in the page
/// of a prefix route (<c>/settings/*</c>) matches the rest of the path.</para>
/// <para>An outlet is shown in one place at a time. Once that place is gone, it can be shown again, and starts afresh.</para>
/// </remarks>
public abstract class RouteOutlet : Fragment
{
    // Set on each page's scope to the outlet that built it, so nested outlets can find the level around them.
    internal static readonly object PageKey = new();

    /// <summary>Set by the first <see cref="Route"/> with a title; called before a page is built.</summary>
    internal static Action? TitleChanged;

    private Router? router;
    private Scope? owner;
    private IReadOnlySignal<string>? outer;
    internal Signal<string>? remainder;
    internal Scope? pageScope;
    internal Node? page;
    private Anchor? anchor;
    private string shownRest = string.Empty;
    private bool hasShown;

    // Small enough for the padding after the bools: an outlet is no bigger with it.
    private ushort maxKept;

    /// <summary>
    /// The first outlet built in this one's page, or null; follow <see cref="Next"/> for the others, in build order.
    /// A linked list, so the router adds no generic list code. Check <see cref="IsLive"/> before use.
    /// </summary>
    internal RouteOutlet? FirstInner;

    /// <summary>The next outlet built beside this one (in the same page, or at the top level).</summary>
    internal RouteOutlet? Next;

    /// <summary>True when the shown route is a prefix route, whose nested outlets match the rest of the path.</summary>
    internal bool ShowsPrefix => remainder is not null;

    /// <summary>The route matching <paramref name="path"/> in this outlet's table, or null.</summary>
    internal Route? MatchPath(string path, out RouteParams parameters, out string rest) => Match(GetRoutes(), path, out parameters, out rest);

    /// <summary>The next outlet queued for the router's route names; see <see cref="Router.OutletChanged"/>.</summary>
    internal RouteOutlet? NextAdded;

    /// <summary>True once the router's route names hold this outlet's table; set only by the router.</summary>
    internal bool Counted;

    /// <summary>False once the component or page that built this outlet is gone, and while that page is put aside.</summary>
    internal bool IsLive => (owner is null || !owner.IsDisposed) && (KeptHooks.InUse is null || KeptContent.IsShown(owner));

    /// <summary>The outlet whose page this one is nested in, or null at the top level. Set when this outlet is rendered.</summary>
    public RouteOutlet? Outer { get; private set; }

    /// <summary>The matched route, or null when no route matches (the not-found page).</summary>
    public Route? ShownRoute { get; private set; }

    /// <summary>The matched route's parameters, or null before the first match.</summary>
    public RouteParams? ShownParams { get; private set; }

    /// <summary>The page shown now, or null.</summary>
    public Node? Page => page;

    /// <summary>
    /// The routes to match. Called inside an effect: signals read here are tracked, and the path is matched again
    /// when they change.
    /// </summary>
    protected internal abstract IReadOnlyList<Route> GetRoutes();

    /// <summary>The route in <paramref name="routes"/> that shows <paramref name="path"/>, or null. The first match by default.</summary>
    /// <param name="routes">The table from <see cref="GetRoutes"/>.</param>
    /// <param name="path">The path, relative to the prefix route around this outlet, if any.</param>
    /// <param name="parameters">The matched route's parameters.</param>
    /// <param name="rest">For a prefix route, the rest of the path, which nested outlets match.</param>
    protected internal virtual Route? Match(IReadOnlyList<Route> routes, string path, out RouteParams parameters, out string rest) =>
        FirstMatch(routes, path, out parameters, out rest);

    /// <summary>Builds the page for <paramref name="route"/>, in the page's own scope. Returns null to show nothing.</summary>
    /// <param name="route">The matched route, or null when no route matches.</param>
    /// <param name="parameters">The route's parameters.</param>
    protected internal virtual Node? BuildPage(Route? route, RouteParams parameters) => route?.Render(parameters);

    /// <summary>Adds a built page to the DOM. By default, at this outlet's place. An override can start an enter animation here.</summary>
    protected internal virtual void InsertPage(Node page) => Renderer.InsertBefore(anchor!.Id, page.Id);

    /// <summary>
    /// Takes the shown page out of the DOM. The page's scope is disposed as soon as this returns, which releases the
    /// page, so take it out before returning and don't keep it: an exit animation isn't possible here.
    /// </summary>
    protected internal virtual void RemovePage(Node page) => page.Remove();

    /// <summary>
    /// Whether <paramref name="route"/>'s page is put aside, rather than disposed, when another one is shown: by
    /// default, when the route has <see cref="Route.KeepAlive"/>. Asked only once a route has it or
    /// <see cref="MaxKeptPages"/> is set.
    /// </summary>
    protected internal virtual bool ShouldKeep(Route route) => route.MaxKept > 0;

    /// <summary>
    /// The most pages this outlet keeps out of the DOM, across its routes; 0 for no limit but the routes' own. Setting
    /// it turns kept pages on, for an outlet whose <see cref="ShouldKeep"/> keeps pages by a rule of its own.
    /// </summary>
    protected internal int MaxKeptPages
    {
        get => maxKept;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            KeptPages.Enable();
            KeptHooks.Limits ??= KeptHooks.Pages;
            maxKept = (ushort)Math.Min(value, ushort.MaxValue);
        }
    }

    /// <summary>The first route in <paramref name="routes"/> matching <paramref name="path"/>, or null.</summary>
    internal static Route? FirstMatch(IReadOnlyList<Route> routes, string path, out RouteParams parameters, out string rest)
    {
        for (var i = 0; i < routes.Count; i++)
        {
            if (routes[i].Pattern.TryMatch(path, out parameters, out rest))
            {
                return routes[i];
            }
        }

        parameters = RouteParams.Empty;
        rest = string.Empty;
        return null;
    }

    protected sealed override void Apply(Element parent)
    {
        var current = Router.Current ?? throw new InvalidOperationException("Router.Install(history) must be called before rendering Routes.");
        if (anchor is not null && owner is { IsDisposed: false })
        {
            throw new InvalidOperationException("This route outlet is shown elsewhere; create one for each place.");
        }

        if (anchor is not null)
        {
            // Out of the list it joined last time: the outlet around it may still be shown and would count it.
            if (Outer is null)
            {
                Unlink(ref router!.FirstRoot, this);
            }
            else
            {
                Unlink(ref Outer.FirstInner, this);
            }

            router!.OutletChanged(this);
        }

        router = current;

        // Shown again after the place it was shown in went: that place's scope took the page, the page's scope and
        // the effect with it, so start afresh rather than keep a page that has been released.
        owner = Scope.Current;
        Outer = null;
        outer = null;
        remainder = null;
        pageScope = null;
        page = null;
        shownRest = string.Empty;
        hasShown = false;
        ShownRoute = null;
        ShownParams = null;
        FirstInner = null;
        Next = null;
        if (owner is not null && owner.TryGetContext(PageKey, out var found))
        {
            // Nested outlets read the rest of a prefix route, or the same path as the outlet around them.
            Outer = (RouteOutlet)found!;
            outer = Outer.remainder ?? Outer.outer;
        }

        if (KeptHooks.Pages is not null)
        {
            // The page around it may be put aside (a lazy page whose code arrives): the outlet follows that page's path.
            if (KeptContent.In(Outer, owner) is { } around)
            {
                outer = around.Remainder ?? Outer!.outer;
            }
        }

        Attached();

        if (Outer is null)
        {
            AddLive(ref router.FirstRoot, this);
        }
        else
        {
            AddLive(ref Outer.FirstInner, this);
        }

        owner?.Register(new Gone(this));
        if (KeptHooks.Tabs is not null)
        {
            // No outlet matches again when a tab is put aside or shown, and other tables count then.
            KeptContent.Attach(owner, router.OutletsChanged, router.OutletsChanged);
        }

        anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);

        _ = new Effect(Sync);
    }

    /// <summary>
    /// Called each time the outlet is shown, once <see cref="Outer"/> is known and before the first match: the place
    /// to read where the outlet is, for example <c>Outer?.ShownRoute</c>, and to throw if it can't be shown there.
    /// Does nothing by default.
    /// </summary>
    protected internal virtual void Attached()
    {
    }

    private Effect? effect;
    internal string Rest => shownRest;
    internal Scope? Place => owner;
    internal Router Router => router!;

    /// <summary>
    /// Has kept pages go whose route left the table: at once when the shown page <paramref name="stays"/>, else as it is
    /// swapped. Overridden for a table that can't change, whose app then carries no code for this. Called only once some
    /// page is kept.
    /// </summary>
    internal virtual void FollowTable(IReadOnlyList<Route> table, bool stays) => KeptPages.Follow(this, table, stays);

    private void Sync()
    {
        effect = (Effect)Tracker.Current!;
        var path = outer is null ? router!.Path.Value : outer.Value;

        // The table can change with the signals it reads, and the shown route decides the parents of nested tables.
        router!.OutletChanged(this);

        var table = GetRoutes();
        var route = Match(table, path, out var parameters, out var rest);
        shownRest = rest;

        if (hasShown && route == ShownRoute && (route is null || parameters.SameAs(ShownParams!)))
        {
            if (remainder is not null)
            {
                remainder.Value = rest;
            }

            if (KeptHooks.Pages is not null)
            {
                FollowTable(table, true);
            }

            return;
        }

        if (KeptHooks.Pages is not null)
        {
            FollowTable(table, false);
        }

        hasShown = true;
        ShownRoute = route;
        ShownParams = parameters;
        Tracker.Untracked(Show);
    }

    /// <summary>
    /// Disposed with the component or page that built an outlet: takes it out of the router's list, so its page is no
    /// longer reachable from there, and <see cref="Router.Match"/> and the title stop counting it, for example when a
    /// sidebar's Routes is hidden without a navigation.
    /// </summary>
    private sealed class Gone : IDisposable
    {
        private readonly RouteOutlet level;

        public Gone(RouteOutlet level) => this.level = level;

        public void Dispose()
        {
            var router = level.router!;
            if (level.Outer is null)
            {
                Unlink(ref router.FirstRoot, level);
            }
            else
            {
                Unlink(ref level.Outer.FirstInner, level);
            }

            router.OutletChanged(level);
            router.LevelChanged?.Invoke();
            TitleChanged?.Invoke();
        }
    }

    /// <summary>Adds <paramref name="level"/> after <paramref name="first"/> and its siblings.</summary>
    private static void AddLive(ref RouteOutlet? first, RouteOutlet level)
    {
        if (first is null)
        {
            first = level;
            return;
        }

        var last = first;
        while (last.Next is not null)
        {
            last = last.Next;
        }

        last.Next = level;
    }

    /// <summary>Takes <paramref name="level"/> out of the list starting at <paramref name="first"/>, if it's there.</summary>
    private static void Unlink(ref RouteOutlet? first, RouteOutlet level)
    {
        if (first == level)
        {
            first = level.Next;
            return;
        }

        for (var o = first; o is not null; o = o.Next)
        {
            if (o.Next == level)
            {
                o.Next = level.Next;
                return;
            }
        }
    }

    /// <summary>True when an outlet nested in this one's page is still built.</summary>
    internal bool HasLiveInner()
    {
        for (var inner = FirstInner; inner is not null; inner = inner.Next)
        {
            if (inner.IsLive)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Disposes the shown page and builds the shown route's page again.</summary>
    internal void Rebuild()
    {
        if ((RouteTables.InUse is not null || KeptHooks.Pages is not null) && RebuildLater())
        {
            return;
        }

        Tracker.Untracked(Show);
    }

    /// <summary>True when the outlet is about to match again in this update, which then rebuilds its page.</summary>
    private bool RebuildLater()
    {
        if (KeptHooks.Pages is not null && KeptContent.Of(pageScope) is { } shown)
        {
            shown.Goes = true;     // rather than be put aside
        }

        if (!effect!.IsWaiting)
        {
            return false;
        }

        // The table or the path changed in the same update: rebuild for what is matched then.
        hasShown = false;
        return true;
    }

    private void Show()
    {
        ExceptionDispatchInfo? error = null;
        if (KeptHooks.Pages is not null)
        {
            error = KeptPages.Swap(this);
            if (pageScope is not null)
            {
                // A page put aside earlier is back.
                TitleChanged?.Invoke();
                router!.LevelChanged?.Invoke();
                error?.Throw();
                return;
            }
        }
        else if (pageScope is not null)
        {
            // A page that failed to build has a scope but no node.
            if (page is not null)
            {
                RemovePage(page);
            }

            error = pageScope.DisposeAll();
        }

        page = null;
        var route = ShownRoute;
        var parameters = ShownParams!;
        pageScope = new Scope(owner);
        pageScope.DrivenBy(effect!);
        remainder = route is not null && route.Pattern.IsPrefix ? new Signal<string>(shownRest) : null;
        pageScope.SetContext(PageKey, this);
        if (KeptHooks.Pages is not null)
        {
            // The outlets in pages put aside stay in the list, where IsLive skips them.
            KeptPages.Open(this);
        }
        else
        {
            FirstInner = null;
        }

        TitleChanged?.Invoke();
        router!.LevelChanged?.Invoke();

        page = pageScope.Run(() => BuildPage(route, parameters));
        if (page is null)
        {
            error = pageScope.DisposeAll(error);
            pageScope = null;
        }
        else
        {
            InsertPage(page);
        }

        error?.Throw();
    }
}
