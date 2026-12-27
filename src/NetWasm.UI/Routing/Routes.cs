using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>A pattern paired with the page builder it renders, with an optional name, title, metadata and nested routes.</summary>
public sealed class Route
{
    public Route(string pattern, Func<RouteParams, Node> render)
    {
        Pattern = new RoutePattern(pattern);
        Render = render;
    }

    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>.</param>
    /// <param name="render">Builds the page.</param>
    /// <param name="name">
    /// A name for <see cref="Router.PathFor"/> and <see cref="Router.HasRoute"/>, which find it in the tables shown
    /// now. Giving one costs nothing until they're called.
    /// </param>
    /// <param name="title">
    /// The document title while this route's page is shown. The innermost shown route with a title wins; with several
    /// <see cref="Routes"/> side by side at the same depth, the one built first. Prerendered pages get it too.
    /// </param>
    /// <param name="meta">Any object the app chooses, for example an access rule, read back from <see cref="Router.Match"/>.</param>
    /// <param name="children">
    /// The routes nested under this one. A route with children is a prefix: <c>/settings</c> matches <c>/settings</c>
    /// and the paths below it, as <c>/settings/*</c> does. The page renders them with <c>Routes()</c>. Declared here,
    /// the whole table is known before any page is built.
    /// </param>
    public Route(string pattern, Func<RouteParams, Node> render, string? name = null, string? title = null, object? meta = null, IReadOnlyList<Route>? children = null)
        : this(children is null ? pattern : AsPrefix(pattern), render)
    {
        Name = name;
        Title = title;
        Meta = meta;
        if (children is not null)
        {
            childTable = () => children;
            Adopt(children);
        }

        // Only apps that use titles reach the code behind them.
        if (title is not null)
        {
            RouteOutlet.TitleChanged ??= Router.UpdateTitle;
        }
    }

    /// <summary>A route whose nested routes can change: <paramref name="children"/> is read like any reactive value.</summary>
    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>.</param>
    /// <param name="render">Builds the page.</param>
    /// <param name="children">
    /// Returns the routes nested under this one now. Create each route once, outside the function: a page is kept
    /// while its <see cref="Route"/> stays, so one created on each call is a new page each time.
    /// </param>
    /// <param name="name">As in the other constructor.</param>
    /// <param name="title">As in the other constructor.</param>
    /// <param name="meta">As in the other constructor.</param>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public Route(string pattern, Func<RouteParams, Node> render, Func<IReadOnlyList<Route>> children, string? name = null, string? title = null, object? meta = null)
        : this(AsPrefix(pattern), render, name, title, meta)
    {
        childTable = () => RouteTables.Read(children);
        RouteTables.Enable();
    }

    /// <summary>
    /// Keeps this route's page when another one is shown: out of the DOM, with its state and scroll position, and shown
    /// again when the path comes back to it. While put aside its effects wait, and each runs at most once when it's
    /// shown again. <see cref="Html.OnActivated(Action)"/> and <see cref="Html.OnDeactivated"/> tell a page about it.
    /// </summary>
    /// <param name="pages">
    /// The most pages put aside, not counting the one shown: one per set of parameters. Past it, the page shown longest
    /// ago is disposed.
    /// </param>
    /// <returns>This route.</returns>
    public Route KeepAlive(int pages = 1)
    {
        if (pages < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pages));
        }

        MaxKept = (ushort)Math.Min(pages, ushort.MaxValue);
        KeptPages.Enable();
        return this;
    }

    /// <summary>
    /// Lets the effects of this route's kept pages run while they're put aside, for a page that must stay up to date. Its
    /// effects then also see <see cref="Router.Path"/> and <see cref="Router.Query"/> change for other pages.
    /// </summary>
    /// <returns>This route.</returns>
    public Route RunWhileHidden()
    {
        RunsHidden = true;
        KeptHooks.RunsHidden ??= new object();
        return this;
    }

    /// <summary>A route with children is a prefix: <c>/settings</c> is read as <c>/settings/*</c>.</summary>
    private static string AsPrefix(string pattern) =>
        pattern.EndsWith("/*", StringComparison.Ordinal) ? pattern
        : pattern.EndsWith("/", StringComparison.Ordinal) ? pattern + "*"
        : pattern + "/*";

    public RoutePattern Pattern { get; }
    public Func<RouteParams, Node> Render { get; }

    /// <summary>
    /// The document title while this route's page is shown, or null. For one from the route's parameters or from
    /// loaded data, put a <see cref="Html.PageTitle(Func{string?})"/> in the page.
    /// </summary>
    public string? Title { get; }

    /// <summary>The app's metadata for this route, or null.</summary>
    public object? Meta { get; }

    /// <summary>The name given to the constructor, or null.</summary>
    public string? Name { get; }

    private readonly Func<IReadOnlyList<Route>>? childTable;

    /// <summary>
    /// The routes declared under this one with <c>children</c>, or null. A custom <see cref="RouteOutlet"/> in this
    /// route's page can return them from <see cref="RouteOutlet.GetRoutes"/>, as <c>Routes()</c> does:
    /// <c>Outer?.ShownRoute?.Children</c>.
    /// </summary>
    public IReadOnlyList<Route>? Children => childTable?.Invoke();

    /// <summary>The route this one is declared under with <c>children</c>, or null.</summary>
    internal Route? Parent { get; set; }

    /// <summary>Set by <see cref="ReloadOnSameLink"/>.</summary>
    internal bool ReloadsOnSameLink { get; private set; }

    /// <summary>Set by <see cref="RunWhileHidden"/>. As the next, it fits beside the bool above: a route is no bigger with it.</summary>
    internal bool RunsHidden { get; private set; }

    /// <summary>How many of its pages are kept (<see cref="KeepAlive"/>), or 0.</summary>
    internal ushort MaxKept { get; private set; }

    /// <summary>
    /// Makes a navigation (or a link click) to the path already shown rebuild this route's page, as
    /// <see cref="Router.Reload"/> does, while it is the deepest page shown in its branch. Without it such a
    /// navigation does nothing. Call it where the table is declared: <c>Route("/feed", Feed).ReloadOnSameLink()</c>.
    /// </summary>
    /// <returns>This route.</returns>
    public Route ReloadOnSameLink()
    {
        ReloadsOnSameLink = true;

        // Registered here rather than in a constructor, so only apps that call this keep the reload code.
        Router.SameLinkNavigated ??= Router.ReloadIfSameLink;
        return this;
    }

    /// <summary>Links <paramref name="routes"/> to this route as their parent, unless they already have one.</summary>
    internal void Adopt(IReadOnlyList<Route> routes)
    {
        for (var i = 0; i < routes.Count; i++)
        {
            routes[i].Parent ??= this;
        }
    }
}

/// <summary>
/// Renders the first <see cref="Route"/> matching <see cref="Router.Current"/>'s path, rebuilding the
/// page in a fresh scope when the matched route or its parameters change. Works like <see cref="Show"/>
/// with an anchor marking the insertion point. Its page lifecycle comes from <see cref="RouteOutlet"/>.
/// </summary>
/// <remarks>
/// Routes nest: a page matched by a prefix pattern such as <c>/settings/*</c> can render its own
/// <see cref="Routes"/>, whose patterns are relative to the prefix (<c>/profile</c> matches
/// <c>/settings/profile</c>). The outer page (the layout) stays mounted while only the nested part changes.
/// A change of the query alone keeps the page; pages read <see cref="Router.Query"/> to react to it.
/// <c>Routes()</c> with no routes renders the children declared on the route whose page it is in.
/// </remarks>
public sealed class Routes : RouteOutlet
{
    private IReadOnlyList<Route>? routes;
    private readonly Func<IReadOnlyList<Route>>? table;
    private Route? parent;
    private readonly Func<Node>? notFound;

    public Routes(IReadOnlyList<Route> routes, Func<Node>? notFound = null)
    {
        this.routes = routes;
        this.notFound = notFound;
    }

    /// <summary>
    /// Renders the first matching route of a table that can change: <paramref name="routes"/> is read like any reactive
    /// value, and the path is matched again when it changes. A page whose <see cref="Route"/> is still in the table
    /// stays, so create each route once, outside the function.
    /// </summary>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public Routes(Func<IReadOnlyList<Route>> routes, Func<Node>? notFound = null)
    {
        table = () => RouteTables.Read(routes);
        RouteTables.Enable();
        this.notFound = notFound;
    }

    /// <summary>Renders the children declared on the route whose page this is in.</summary>
    private Routes(Func<Node>? notFound) => this.notFound = notFound;

    /// <summary>Limits the pages kept out of the DOM (<see cref="Route.KeepAlive"/>) across all routes of this table.</summary>
    /// <returns>This outlet.</returns>
    public Routes KeepAtMost(int pages)
    {
        MaxKeptPages = pages;
        return this;
    }

    /// <summary><c>Routes()</c> with no routes: the current route's declared children.</summary>
    internal static Routes ChildrenOfCurrent(Func<Node>? notFound) => new(notFound);

    /// <inheritdoc/>
    protected internal override IReadOnlyList<Route> GetRoutes() => routes ?? (table is not null ? table() : parent!.Children!);

    // Only a table function can return other routes later.
    internal override void FollowTable(IReadOnlyList<Route> table, bool stays)
    {
        if (RouteTables.InUse is not null)
        {
            base.FollowTable(table, stays);
        }
    }

    /// <inheritdoc/>
    protected internal override void Attached()
    {
        if (routes is null && table is null)
        {
            // A page put aside (a lazy one whose code arrived) still shows its own route's children.
            var around = KeptHooks.Pages is not null && KeptContent.In(Outer, Place) is { } page ? page.Route : Outer?.ShownRoute;
            parent = around is { Children: not null } shown
                ? shown
                : throw new InvalidOperationException("Routes() without routes must be in the page of a route declared with children.");
        }
    }

    /// <inheritdoc/>
    protected internal override Node? BuildPage(Route? route, RouteParams parameters) =>
        route is not null ? route.Render(parameters) : notFound?.Invoke();
}
