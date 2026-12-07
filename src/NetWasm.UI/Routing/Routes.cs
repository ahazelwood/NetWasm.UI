using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>A pattern paired with the page builder it renders, with optional title, metadata and same-link behaviour.</summary>
public sealed class Route
{
    public Route(string pattern, Func<RouteParams, Node> render)
    {
        Pattern = new RoutePattern(pattern);
        Render = render;
    }

    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>.</param>
    /// <param name="render">Builds the page.</param>
    /// <param name="name">A name for <see cref="Router.PathFor"/> and <see cref="Router.HasRoute"/>. The latest route created with a name wins.</param>
    /// <param name="title">
    /// The document title while this route's page is shown. The innermost shown route with a title wins; with several
    /// <see cref="Routes"/> side by side at the same depth, the one built first.
    /// </param>
    /// <param name="meta">Any object the app chooses, for example an access rule a guard reads from <see cref="NavigationRequest.ToMatch"/>.</param>
    /// <param name="sameLink">What a navigation to the current path does while this route is the deepest one shown in its branch.</param>
    /// <param name="children">
    /// The routes nested under this one. A route with children is a prefix: <c>/settings</c> matches <c>/settings</c>
    /// and the paths below it, as <c>/settings/*</c> does. The page renders them with
    /// <c>Routes()</c>. Declared here, they are known before the page is built: names, <see cref="Router.PathFor"/> and
    /// <see cref="NavigationRequest.ToMatch"/> work for them at any time.
    /// </param>
    /// <param name="keep">
    /// How many pages of this route to keep alive when another page is shown, one per set of parameters
    /// (<c>/users/1</c> and <c>/users/2</c> are two). A kept page is taken out of the DOM with its state, effects and
    /// scroll position, and put back when its path is shown again; past the limit the oldest is disposed. 0, the
    /// default, disposes the page when it is left. See <see cref="Html.OnActivated"/> and <see cref="Html.OnDeactivated"/>.
    /// </param>
    public Route(string pattern, Func<RouteParams, Node> render, string? name = null, string? title = null, object? meta = null, SameLink sameLink = SameLink.Ignore, IReadOnlyList<Route>? children = null, int keep = 0)
        : this(pattern, render, name, title, meta, sameLink, children is null ? null : () => children, children, keep)
    {
    }

    /// <summary>A route whose nested routes can change, for example with the user's permissions.</summary>
    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>. With children it is a prefix: <c>/admin</c> is read as <c>/admin/*</c>.</param>
    /// <param name="render">Builds the page, which renders the children with <c>Routes()</c>.</param>
    /// <param name="name">A name for <see cref="Router.PathFor"/> and <see cref="Router.HasRoute"/>.</param>
    /// <param name="title">The document title while this route's page is shown.</param>
    /// <param name="meta">Any object the app chooses.</param>
    /// <param name="sameLink">What a navigation to the current path does while this route is the deepest one shown.</param>
    /// <param name="children">
    /// Read like any reactive value: when it returns another list, the shown pages are matched again. Return the same
    /// <see cref="Route"/> objects each time (create them once), so pages that stay in the list are kept.
    /// </param>
    /// <param name="keep">How many pages of this route to keep alive when another page is shown; see the other constructor.</param>
    public Route(string pattern, Func<RouteParams, Node> render, Func<IReadOnlyList<Route>> children, string? name = null, string? title = null, object? meta = null, SameLink sameLink = SameLink.Ignore, int keep = 0)
        : this(pattern, render, name, title, meta, sameLink, children, null, keep)
    {
    }

    private Route(string pattern, Func<RouteParams, Node> render, string? name, string? title, object? meta, SameLink sameLink, Func<IReadOnlyList<Route>>? children, IReadOnlyList<Route>? fixedChildren, int keep)
        : this(children is null ? pattern : AsPrefix(pattern), render)
    {
        if (keep < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(keep), "keep can't be negative.");
        }

        Keep = keep;
        Name = name;
        Title = title;
        Meta = meta;
        SameLink = sameLink;
        Children = children;

        // Only apps that use these options reach the code behind them.
        if (title is not null)
        {
            Routes.TitleChanged ??= Router.UpdateTitle;
        }

        if (keep > 0)
        {
            KeptPages.Enable();
        }

        if (sameLink == SameLink.Reload)
        {
            Router.SameLinkNavigated ??= Router.ReloadIfSameLink;
        }

        if (children is not null)
        {
            Adopt(fixedChildren ?? Tracker.Untracked(children));
            if (fixedChildren is null)
            {
                RouteNames.AddReactiveParent(this);
            }
        }

        if (name is not null)
        {
            RouteNames.Add(name, this);
        }
    }

    /// <summary>A route with children is a prefix: <c>/settings</c> is read as <c>/settings/*</c>.</summary>
    private static string AsPrefix(string pattern) =>
        pattern.EndsWith("/*", StringComparison.Ordinal) ? pattern
        : pattern.EndsWith("/", StringComparison.Ordinal) ? pattern + "*"
        : pattern + "/*";

    public RoutePattern Pattern { get; }
    public Func<RouteParams, Node> Render { get; }

    /// <summary>The document title while this route's page is shown, or null.</summary>
    public string? Title { get; }

    /// <summary>The app's metadata for this route, or null.</summary>
    public object? Meta { get; }

    /// <summary>What a navigation to the current path does while this route is the deepest one shown.</summary>
    public SameLink SameLink { get; }

    /// <summary>How many pages of this route are kept alive when another page is shown; 0 when none are.</summary>
    public int Keep { get; }

    /// <summary>The name given to the constructor, or null.</summary>
    public string? Name { get; }

    /// <summary>The declared nested routes, or null.</summary>
    internal Func<IReadOnlyList<Route>>? Children { get; }

    /// <summary>The route this one is nested under, once known: from <c>children</c>, or when a layout's own Routes first shows it.</summary>
    internal Route? Parent { get; set; }

    /// <summary>Links <paramref name="routes"/> to this route as their parent, unless they already have one.</summary>
    internal void Adopt(IReadOnlyList<Route> routes)
    {
        for (var i = 0; i < routes.Count; i++)
        {
            routes[i].Parent ??= this;
        }
    }
}

/// <summary>Named routes, for <see cref="Router.PathFor"/>. Reached only by apps that name a route.</summary>
internal static class RouteNames
{
    // A list, not a Dictionary: apps have few names, and a Dictionary<string, Route> costs kilobytes of Wasm.
    private static List<Route>? named;

    public static void Add(string name, Route route)
    {
        if (named is null)
        {
            named = new List<Route>();
            Routes.LearnParents = (parent, table) => parent.Adopt(table);
        }

        for (var i = 0; i < named.Count; i++)
        {
            if (named[i].Name == name)
            {
                named[i] = route;
                return;
            }
        }

        named.Add(route);
    }

    public static Route? Find(string name)
    {
        Route? route = null;
        for (var i = 0; named is not null && i < named.Count; i++)
        {
            if (named[i].Name == name)
            {
                route = named[i];
                break;
            }
        }

        if (route is null)
        {
            return null;
        }

        if (route.Parent is null && reactiveParents is not null)
        {
            // A route in a reactive children list learns its parent once it's in the list.
            foreach (var parent in reactiveParents)
            {
                parent.Adopt(Tracker.Untracked(parent.Children!));
            }
        }

        return route;
    }

    private static List<Route>? reactiveParents;

    public static void AddReactiveParent(Route route) => (reactiveParents ??= new List<Route>()).Add(route);
}

/// <summary>What a navigation (or a link click) to the path already shown does.</summary>
public enum SameLink
{
    /// <summary>Nothing: the page stays as it is. The default.</summary>
    Ignore,

    /// <summary>Rebuilds the page, as <see cref="Router.Reload"/> does.</summary>
    Reload,
}

/// <summary>
/// Renders the first <see cref="Route"/> matching <see cref="Router.Current"/>'s path, rebuilding the
/// page in a fresh scope when the matched route or its parameters change. Works like <see cref="Show"/>
/// with an anchor marking the insertion point.
/// </summary>
/// <remarks>
/// Routes nest: a page matched by a prefix pattern such as <c>/settings/*</c> can render its own
/// <see cref="Routes"/>, whose patterns are relative to the prefix (<c>/profile</c> matches
/// <c>/settings/profile</c>). The outer page (the layout) stays mounted while only the nested part changes.
/// A change of the query alone keeps the page; pages read <see cref="Router.Query"/> to react to it.
/// </remarks>
public sealed class Routes : Fragment
{
    // Set on each page's scope to the Routes that built it, so nested Routes and leave guards can find their level.
    internal static readonly object PageKey = new();

    /// <summary>Set by the first route name; lets routes in a layout's own Routes learn their parent.</summary>
    internal static Action<Route, IReadOnlyList<Route>>? LearnParents;

    /// <summary>Set by the first <see cref="Route"/> with a title; called before a page is built.</summary>
    internal static Action<Routes>? TitleChanged;

    // Set by the first Route with keep > 0 (KeptPages.Enable), so apps without kept pages don't include that code.
    internal static Func<Routes, bool>? KeepPage;
    internal static Func<Routes, bool>? RestorePage;
    internal static Func<Routes, bool>? IsHidden;
    internal static Action<Routes, IReadOnlyList<Route>>? DropKept;
    internal static Action<Routes, Route>? PageBuilding;

    private readonly IReadOnlyList<Route>? fixedRoutes;
    private Func<IReadOnlyList<Route>>? dynamicRoutes;
    private readonly bool childrenOfOuter;
    private readonly Func<Node>? notFound;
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

    /// <summary>The outer level's page this Routes was built in; it's hidden while another page is shown there.</summary>
    internal Scope? OuterPage;

    /// <summary>Kept pages not shown now, newest first, or null.</summary>
    internal List<KeptPage>? Kept;

    /// <summary>The most pages kept here, of all routes together; see <see cref="KeepAtMost"/>.</summary>
    internal int MaxKept = int.MaxValue;

    /// <summary>The activation hooks of the shown page, when it's kept.</summary>
    internal PageHooks? Hooks;

    public Routes(IReadOnlyList<Route> routes, Func<Node>? notFound = null)
    {
        fixedRoutes = routes;
        this.notFound = notFound;
    }

    /// <summary>
    /// Routes from a reactive table: when <paramref name="routes"/> returns another list (the user signed in, say), the
    /// path is matched again. A page whose route is still in the list with the same parameters is kept. Return the
    /// same <see cref="Route"/> objects each time (create them once). This isn't a navigation: guards don't run.
    /// </summary>
    public Routes(Func<IReadOnlyList<Route>> routes, Func<Node>? notFound = null)
    {
        dynamicRoutes = routes;
        this.notFound = notFound;
    }

    /// <summary>Renders the children declared on the route whose page this is in.</summary>
    private Routes(Func<Node>? notFound)
    {
        childrenOfOuter = true;
        this.notFound = notFound;
    }

    /// <summary>
    /// Keeps at most <paramref name="count"/> pages put aside here, of all routes together. Routes still opt in with
    /// <c>keep:</c> and their own limit; past this one, the page put aside longest ago is disposed first.
    /// </summary>
    /// <returns>This <see cref="Routes"/>, so it can be written <c>Routes(…).KeepAtMost(10)</c>.</returns>
    public Routes KeepAtMost(int count)
    {
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "count can't be negative.");
        }

        MaxKept = count;
        KeptPages.Enable();
        return this;
    }

    /// <summary><c>Routes()</c> with no routes: the current route's declared children.</summary>
    internal static Routes ChildrenOfCurrent(Func<Node>? notFound) => new(notFound);

    /// <summary>The Routes whose page this one is nested in, or null at the top level.</summary>
    internal Routes? Outer { get; private set; }

    /// <summary>
    /// The first Routes built in this one's page, or null; follow <see cref="Next"/> for the others, in build order.
    /// A linked list, so the router adds no generic list code. Check <see cref="IsLive"/> before use.
    /// </summary>
    internal Routes? FirstInner;

    /// <summary>The next Routes built beside this one (in the same page, or at the top level).</summary>
    internal Routes? Next;

    /// <summary>False once the component or page that built this Routes is gone.</summary>
    internal bool IsLive => owner is null || !owner.IsDisposed;

    /// <summary>True once the first match has been shown.</summary>
    internal bool HasShown { get; private set; }

    /// <summary>The shown route, or null for the not-found page.</summary>
    internal Route? ShownRoute { get; private set; }

    internal RouteParams? ShownParams { get; private set; }

    /// <summary>True when this Routes' table can change.</summary>
    internal bool IsDynamic => dynamicRoutes is not null;

    /// <summary>The current table. Inside an effect, a reactive table is tracked.</summary>
    internal IReadOnlyList<Route> Table() => dynamicRoutes is not null ? dynamicRoutes() : fixedRoutes!;

    /// <summary>True when the shown route is a prefix route, whose nested Routes match the rest of the path.</summary>
    internal bool ShowsPrefix => remainder is not null;

    /// <summary>The first route matching <paramref name="path"/>, or null.</summary>
    internal Route? Match(string path, out RouteParams parameters, out string rest) => Match(Table(), path, out parameters, out rest);

    /// <summary>The first route in <paramref name="routes"/> matching <paramref name="path"/>, or null.</summary>
    internal static Route? Match(IReadOnlyList<Route> routes, string path, out RouteParams parameters, out string rest)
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

    protected override void Apply(Element parent)
    {
        var router = this.router = Router.Current ?? throw new InvalidOperationException("Router.Install(history) must be called before rendering Routes.");
        owner = Scope.Current;
        if (owner is not null && owner.TryGetContext(PageKey, out var found))
        {
            // Nested Routes read the rest of a prefix route, or the same path as the Routes around them.
            Outer = (Routes)found!;
            outer = Outer.remainder ?? Outer.outer;
            OuterPage = Outer.pageScope;
        }

        if (childrenOfOuter)
        {
            dynamicRoutes = Outer?.ShownRoute?.Children
                ?? throw new InvalidOperationException("Routes() without routes must be in the page of a route declared with children.");
        }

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

    /// <summary>Matches the path again outside an effect, for a kept page shown again.</summary>
    internal void Resync() => Tracker.Untracked(Sync);

    private void Sync()
    {
        var path = outer is null ? router!.Path.Value : outer.Value;
        var table = Table();
        if (IsHidden is not null && IsHidden(this))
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
    /// Disposed with the component or page that built a Routes: <see cref="Router.Match"/> and the title stop counting
    /// it, for example when a sidebar's Routes is hidden without a navigation.
    /// </summary>
    private sealed class Gone : IDisposable
    {
        private readonly Routes level;

        public Gone(Routes level) => this.level = level;

        public void Dispose()
        {
            level.router!.LevelChanged?.Invoke();
            TitleChanged?.Invoke(level);
        }
    }

    /// <summary>Adds <paramref name="level"/> after <paramref name="first"/> and its siblings, dropping levels that are gone.</summary>
    private static void AddLive(ref Routes? first, Routes level)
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

    /// <summary>True when a Routes nested in this one's page is still built.</summary>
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
        if (page is not null && !(keep && KeepPage is not null && KeepPage(this)))
        {
            page.Remove();
            pageScope!.Dispose();
        }

        page = null;
        pageScope = null;
        Hooks = null;
        if (RestorePage is not null && RestorePage(this))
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
        if (route is { Keep: > 0 })
        {
            PageBuilding?.Invoke(this, route);
        }

        FirstInner = null;
        TitleChanged?.Invoke(this);
        router!.LevelChanged?.Invoke();

        page = pageScope.Run(() => route is not null ? route.Render(parameters) : notFound?.Invoke());
        if (page is null)
        {
            pageScope.Dispose();
            pageScope = null;
            return;
        }

        Renderer.InsertBefore(anchor!.Id, page.Id);
    }
}
