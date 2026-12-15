using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>A pattern paired with the page builder it renders, with an optional name, title, metadata, same-link behaviour and nested routes.</summary>
public sealed class Route
{
    public Route(string pattern, Func<RouteParams, Node> render)
    {
        Pattern = new RoutePattern(pattern);
        Render = render;
    }

    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>.</param>
    /// <param name="render">Builds the page.</param>
    /// <param name="name">A name for <see cref="Router.PathFor"/> and <see cref="Router.HasRoute"/>. The latest route created with a name owns it.</param>
    /// <param name="title">
    /// The document title while this route's page is shown. The innermost shown route with a title wins; with several
    /// <see cref="Routes"/> side by side at the same depth, the one built first. Prerendered pages get it too.
    /// </param>
    /// <param name="meta">Any object the app chooses, for example an access rule, read back from <see cref="Router.Match"/>.</param>
    /// <param name="sameLink">What a navigation to the current path does while this route is the deepest one shown in its branch.</param>
    /// <param name="children">
    /// The routes nested under this one. A route with children is a prefix: <c>/settings</c> matches <c>/settings</c>
    /// and the paths below it, as <c>/settings/*</c> does. The page renders them with <c>Routes()</c>. Declared here,
    /// the whole table is known before any page is built.
    /// </param>
    public Route(string pattern, Func<RouteParams, Node> render, string? name = null, string? title = null, object? meta = null, SameLink sameLink = SameLink.Ignore, IReadOnlyList<Route>? children = null)
        : this(children is null ? pattern : AsPrefix(pattern), render)
    {
        Name = name;
        Title = title;
        Meta = meta;
        SameLink = sameLink;

        if (sameLink == SameLink.Reload)
        {
            Router.SameLinkNavigated ??= Router.ReloadIfSameLink;
        }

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

        // Only apps that name a route reach the name lookup and PathFor's parent learning.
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

    /// <summary>
    /// The document title while this route's page is shown, or null. For one from the route's parameters or from
    /// loaded data, put a <see cref="Html.PageTitle(Func{string?})"/> in the page.
    /// </summary>
    public string? Title { get; }

    /// <summary>The app's metadata for this route, or null.</summary>
    public object? Meta { get; }

    /// <summary>What a navigation to the current path does while this route is the deepest one shown.</summary>
    public SameLink SameLink { get; }

    /// <summary>The name given to the constructor, or null.</summary>
    public string? Name { get; }

    private readonly Func<IReadOnlyList<Route>>? childTable;

    /// <summary>
    /// The routes declared under this one with <c>children</c>, or null. A custom <see cref="RouteOutlet"/> in this
    /// route's page can return them from <see cref="RouteOutlet.GetRoutes"/>, as <c>Routes()</c> does:
    /// <c>Outer?.ShownRoute?.Children</c>.
    /// </summary>
    public IReadOnlyList<Route>? Children => childTable?.Invoke();

    /// <summary>The route this one is nested under, once known: from <c>children</c>, or when a layout's own Routes first shows it.</summary>
    internal Route? Parent { get; private set; }

    // True once Parent comes from a children: list rather than from a layout's Routes. A flag rather than a search of
    // the earlier parent's children: Adopt checks every child, and a search would scan that list once per child.
    private bool parentDeclared;

    /// <summary>
    /// Makes this route the declared parent of <paramref name="routes"/>. A route declared under a parent with the
    /// same pattern takes the newer one: that's the same parent built again (a page that rebuilds its table around
    /// a shared children array). Under a parent with another pattern it throws: <see cref="Router.PathFor"/> could
    /// give only one of its paths.
    /// </summary>
    internal void Adopt(IReadOnlyList<Route> routes)
    {
        for (var i = 0; i < routes.Count; i++)
        {
            var child = routes[i];
            if (child.parentDeclared && child.Parent is { } earlier && earlier != this && earlier.Pattern.Pattern != Pattern.Pattern)
            {
                throw new ArgumentException(
                    $"The route '{child.Pattern.Pattern}' is already declared under '{earlier.Pattern.Pattern}', so it can't also be " +
                    $"declared under '{Pattern.Pattern}'. A route has one parent: create a separate Route for each place.",
                    "children");
            }

            child.Parent = this;
            child.parentDeclared = true;
        }
    }

    /// <summary>
    /// Links routes shown in this route's page by a layout's own Routes to this route, unless they already have a
    /// parent (declared, or learned first).
    /// </summary>
    internal void Learn(IReadOnlyList<Route> routes)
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
    // Pages build their route tables, so the names belong to the render that built them: a server keeps one set
    // per render (see RenderState), and the browser one for the app.
#if NWUI_ISOLATED
    private static Dictionary<string, Route>? Named
    {
        get => RenderState.Current.RouteNames;
        set => RenderState.Current.RouteNames = value;
    }
#else
    private static Dictionary<string, Route>? Named;
#endif

    public static void Add(string name, Route route)
    {
        RouteOutlet.LearnParents ??= (parent, table) => parent.Learn(table);
        (Named ??= new Dictionary<string, Route>())[name] = route;
    }

    public static Route? Find(string name) => Named is { } named && named.TryGetValue(name, out var route) ? route : null;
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
    private Route? parent;
    private readonly Func<Node>? notFound;

    public Routes(IReadOnlyList<Route> routes, Func<Node>? notFound = null)
    {
        this.routes = routes;
        this.notFound = notFound;
    }

    /// <summary>Renders the children declared on the route whose page this is in.</summary>
    private Routes(Func<Node>? notFound) => this.notFound = notFound;

    /// <summary><c>Routes()</c> with no routes: the current route's declared children.</summary>
    internal static Routes ChildrenOfCurrent(Func<Node>? notFound) => new(notFound);

    /// <inheritdoc/>
    protected internal override IReadOnlyList<Route> GetRoutes() => routes ?? parent!.Children!;

    /// <inheritdoc/>
    protected internal override void Attached()
    {
        if (routes is null)
        {
            parent = Outer?.ShownRoute is { Children: not null } shown
                ? shown
                : throw new InvalidOperationException("Routes() without routes must be in the page of a route declared with children.");
        }
    }

    /// <inheritdoc/>
    protected internal override Node? BuildPage(Route? route, RouteParams parameters) =>
        route is not null ? route.Render(parameters) : notFound?.Invoke();
}
