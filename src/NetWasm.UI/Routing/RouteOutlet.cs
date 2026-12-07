using System;
using System.Collections.Generic;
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
/// <item><see cref="GetRoutes"/> and <see cref="Match"/> find the route. While <see cref="IsHidden"/> is true, nothing happens.</item>
/// <item>The shown page is taken out with <see cref="RemovePage"/>. If <see cref="ShouldKeep"/> is true for its route, it's
/// put aside with its scope; if not, its scope is disposed.</item>
/// <item>A page put aside before for the new route and parameters comes back through <see cref="InsertPage"/>. If there's
/// none, <see cref="BuildPage"/> builds one in a fresh scope and <see cref="InsertPage"/> adds it to the DOM.</item>
/// </list>
/// <para>Nesting, titles, leave guards, <see cref="Router.Reload"/> and <see cref="Router.Match"/> work the same for
/// any outlet.</para>
/// </remarks>
public abstract class RouteOutlet : Fragment
{
    // Set on each page's scope to the outlet that built it, so nested outlets and leave guards can find their level.
    internal static readonly object PageKey = new();

    /// <summary>Set by the first route name; lets routes in a layout's own Routes learn their parent.</summary>
    internal static Action<Route, IReadOnlyList<Route>>? LearnParents;

    /// <summary>Set by the first <see cref="Route"/> with a title; called before a page is built.</summary>
    internal static Action<RouteOutlet>? TitleChanged;

    // Set by the first Route with keep > 0 (KeptPages.Enable), so apps without kept pages don't include that code.
    internal static Func<RouteOutlet, bool>? KeepHook;
    internal static Func<RouteOutlet, bool>? RestoreHook;
    internal static Func<RouteOutlet, bool>? HiddenHook;
    internal static Action<RouteOutlet, IReadOnlyList<Route>>? DropKept;
    internal static Action<RouteOutlet, Route>? PageBuilding;

    private IReadOnlySignal<string>? outer;
    private bool discard;

    // The shown page and what it was built from; kept pages move these into a KeptPage and back.
    internal Signal<string>? remainder;
    internal Router? router;
    internal Scope? owner;
    internal Scope? pageScope;
    internal Node? page;
    internal Route? pageRoute;
    internal RouteParams? pageParams;
    internal Anchor? anchor;
    internal string shownRest = string.Empty;

    /// <summary>The outer level's page this outlet was built in; it's hidden while another page is shown there.</summary>
    internal Scope? OuterPage;

    /// <summary>Kept pages not shown now, newest first, or null.</summary>
    internal List<KeptPage>? Kept;


    /// <summary>The activation hooks of the shown page, when it's kept.</summary>
    internal PageHooks? Hooks;

    /// <summary>
    /// The first outlet built in this one's page, or null; follow <see cref="Next"/> for the others, in build order.
    /// A linked list, so the router adds no generic list code. Check <see cref="IsLive"/> before use.
    /// </summary>
    internal RouteOutlet? FirstInner;

    /// <summary>The next outlet built beside this one (in the same page, or at the top level).</summary>
    internal RouteOutlet? Next;

    /// <summary>The outlet whose page this one is nested in, or null at the top level. Set when this outlet is rendered.</summary>
    public RouteOutlet? Outer { get; private set; }

    /// <summary>The matched route, or null when no route matches (the not-found page).</summary>
    public Route? ShownRoute { get; private set; }

    /// <summary>The matched route's parameters, or null before the first match.</summary>
    public RouteParams? ShownParams { get; private set; }

    /// <summary>The page shown now, or null.</summary>
    public Node? Page => page;

    /// <summary>
    /// The most pages put aside here, of all routes together. Past it, the page put aside longest ago is disposed.
    /// No limit by default. <see cref="Routes.KeepAtMost"/> sets it.
    /// </summary>
    protected internal int MaxKeptPages { get; set; } = int.MaxValue;

    /// <summary>False once the component or page that built this outlet is gone.</summary>
    internal bool IsLive => owner is null || !owner.IsDisposed;

    /// <summary>True once the first match has been shown.</summary>
    internal bool HasShown { get; private set; }

    /// <summary>True when the shown route is a prefix route, whose nested outlets match the rest of the path.</summary>
    internal bool ShowsPrefix => remainder is not null;

    /// <summary>
    /// The routes to match. Called inside an effect: signals read here are tracked, and the path is matched again
    /// when they change. Return the same <see cref="Route"/> objects each time.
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

    /// <summary>Adds a built or restored page to the DOM. By default, at this outlet's place.</summary>
    protected internal virtual void InsertPage(Node page) => Renderer.InsertBefore(anchor!.Id, page.Id);

    /// <summary>Takes the shown page out of the DOM, before it's disposed or put aside.</summary>
    protected internal virtual void RemovePage(Node page) => page.Remove();

    /// <summary>
    /// True to put the pages of <paramref name="route"/> aside when another page is shown, instead of disposing them.
    /// By default, routes with <c>keep:</c>. A route with no <c>keep:</c> kept here has no limit of its own, only
    /// <see cref="MaxKeptPages"/>. Call <see cref="EnableKeptPages"/> when you override this.
    /// </summary>
    protected internal virtual bool ShouldKeep(Route route) => route.Keep > 0;

    /// <summary>
    /// Turns on kept pages for outlets that keep pages without <c>keep:</c> on their routes. Call it from your outlet's
    /// constructor. Kept pages are left out of apps that never turn them on.
    /// </summary>
    protected static void EnableKeptPages() => KeptPages.Enable();

    /// <summary>True while this outlet is in a page put aside; the outlet doesn't match until it's shown again.</summary>
    protected internal virtual bool IsHidden() => HiddenHook is not null && HiddenHook(this);

    /// <summary>The current table. Inside an effect, a reactive table is tracked.</summary>
    internal IReadOnlyList<Route> Table() => GetRoutes();

    /// <summary>The route matching <paramref name="path"/> in this outlet's table, or null.</summary>
    internal Route? MatchPath(string path, out RouteParams parameters, out string rest) => Match(Table(), path, out parameters, out rest);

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
        var router = this.router = Router.Current ?? throw new InvalidOperationException("Router.Install(history) must be called before rendering Routes.");
        owner = Scope.Current;
        if (owner is not null && owner.TryGetContext(PageKey, out var found))
        {
            // Nested outlets read the rest of a prefix route, or the same path as the outlet around them.
            Outer = (RouteOutlet)found!;
            outer = Outer.remainder ?? Outer.outer;
            OuterPage = Outer.pageScope;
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

        anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);

        _ = new Effect(Sync);
    }

    /// <summary>Called once <see cref="Outer"/> is known, before the first match.</summary>
    internal virtual void Attached()
    {
    }

    /// <summary>Matches the path again outside an effect, for a kept page shown again.</summary>
    internal void Resync() => Tracker.Untracked(Sync);

    private void Sync()
    {
        var path = outer is null ? router!.Path.Value : outer.Value;
        var table = Table();
        if (IsHidden())
        {
            // In a kept page that isn't shown: wait; the page matches again when it comes back.
            return;
        }

        DropKept?.Invoke(this, table);
        if (LearnParents is not null && Outer?.ShownRoute is { } parentRoute)
        {
            // Routes shown under a layout learn their parent, so PathFor can build their full path.
            LearnParents(parentRoute, table);
        }

        var route = Match(table, path, out var parameters, out var rest);
        shownRest = rest;

        if (HasShown && route == ShownRoute && (route is null || parameters.SameAs(ShownParams!)))
        {
            if (remainder is not null)
            {
                remainder.Value = rest;
            }

            return;
        }

        HasShown = true;
        ShownRoute = route;
        ShownParams = parameters;
        Tracker.Untracked(Show);
    }

    /// <summary>
    /// Disposed with the component or page that built an outlet: <see cref="Router.Match"/> and the title stop counting
    /// it, for example when a sidebar's Routes is hidden without a navigation.
    /// </summary>
    private sealed class Gone : IDisposable
    {
        private readonly RouteOutlet level;

        public Gone(RouteOutlet level) => this.level = level;

        public void Dispose()
        {
            level.router!.LevelChanged?.Invoke();
            TitleChanged?.Invoke(level);
        }
    }

    /// <summary>Adds <paramref name="level"/> after <paramref name="first"/> and its siblings, dropping levels that are gone.</summary>
    private static void AddLive(ref RouteOutlet? first, RouteOutlet level)
    {
        while (first is not null && !first.IsLive)
        {
            first = first.Next;
        }

        if (first is null)
        {
            first = level;
            return;
        }

        var last = first;
        while (true)
        {
            while (last.Next is { IsLive: false } gone)
            {
                last.Next = gone.Next;
            }

            if (last.Next is null)
            {
                break;
            }

            last = last.Next;
        }

        last.Next = level;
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

    /// <summary>Disposes the shown page, even a kept one, and builds the shown route's page again.</summary>
    internal void Rebuild()
    {
        discard = true;
        Tracker.Untracked(Show);
    }

    private void Show()
    {
        var keep = !discard;
        discard = false;
        if (page is not null && !(keep && KeepHook is not null && KeepHook(this)))
        {
            RemovePage(page);
            pageScope!.Dispose();
        }

        page = null;
        pageScope = null;
        Hooks = null;
        if (RestoreHook is not null && RestoreHook(this))
        {
            return;
        }

        var route = ShownRoute;
        var parameters = ShownParams!;
        pageScope = new Scope(owner);
        pageRoute = route;
        pageParams = parameters;
        remainder = route is not null && route.Pattern.IsPrefix ? new Signal<string>(shownRest) : null;
        pageScope.SetContext(PageKey, this);
        if (PageBuilding is not null && route is not null && ShouldKeep(route))
        {
            PageBuilding(this, route);
        }

        FirstInner = null;
        TitleChanged?.Invoke(this);
        router!.LevelChanged?.Invoke();

        page = pageScope.Run(() => BuildPage(route, parameters));
        if (page is null)
        {
            pageScope.Dispose();
            pageScope = null;
            return;
        }

        InsertPage(page);
    }
}
