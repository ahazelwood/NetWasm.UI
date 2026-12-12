using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>A pattern paired with the page builder it renders, with an optional title and metadata.</summary>
public sealed class Route
{
    public Route(string pattern, Func<RouteParams, Node> render)
    {
        Pattern = new RoutePattern(pattern);
        Render = render;
    }

    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>.</param>
    /// <param name="render">Builds the page.</param>
    /// <param name="title">
    /// The document title while this route's page is shown. The innermost shown route with a title wins; with several
    /// <see cref="Routes"/> side by side at the same depth, the one built first. Prerendered pages get it too.
    /// </param>
    /// <param name="meta">Any object the app chooses, for example an access rule, read back from <see cref="Router.Match"/>.</param>
    public Route(string pattern, Func<RouteParams, Node> render, string? title = null, object? meta = null)
        : this(pattern, render)
    {
        Title = title;
        Meta = meta;

        // Only apps that use titles reach the code behind them.
        if (title is not null)
        {
            RouteOutlet.TitleChanged ??= Router.UpdateTitle;
        }
    }

    /// <param name="pattern">The path pattern, as in <see cref="RoutePattern"/>.</param>
    /// <param name="render">Builds the page.</param>
    /// <param name="title">
    /// The document title while this route's page is shown, from its parameters (<c>p =&gt; "User " + p.Get("id")</c>),
    /// or null for none. Worked out when the page is shown, as a fixed title would be; for a title from loaded data,
    /// which changes while the page is shown, put a <see cref="Html.PageTitle(Func{string?})"/> in the page.
    /// </param>
    /// <param name="meta">Any object the app chooses, read back from <see cref="Router.Match"/>.</param>
    public Route(string pattern, Func<RouteParams, Node> render, Func<RouteParams, string?> title, object? meta = null)
        : this(pattern, render)
    {
        titleOf = title;
        Meta = meta;
        RouteOutlet.TitleChanged ??= Router.UpdateTitle;
    }

    private readonly Func<RouteParams, string?>? titleOf;

    public RoutePattern Pattern { get; }
    public Func<RouteParams, Node> Render { get; }

    /// <summary>The fixed document title while this route's page is shown, or null (also for a title from parameters).</summary>
    public string? Title { get; }

    /// <summary>The title for a page shown with <paramref name="parameters"/>: the fixed one, or the one from parameters.</summary>
    internal string? TitleFor(RouteParams parameters) => Title ?? titleOf?.Invoke(parameters);

    /// <summary>The app's metadata for this route, or null.</summary>
    public object? Meta { get; }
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
/// </remarks>
public sealed class Routes : RouteOutlet
{
    private readonly IReadOnlyList<Route> routes;
    private readonly Func<Node>? notFound;

    public Routes(IReadOnlyList<Route> routes, Func<Node>? notFound = null)
    {
        this.routes = routes;
        this.notFound = notFound;
    }

    /// <inheritdoc/>
    protected internal override IReadOnlyList<Route> GetRoutes() => routes;

    /// <inheritdoc/>
    protected internal override Node? BuildPage(Route? route, RouteParams parameters) =>
        route is not null ? route.Render(parameters) : notFound?.Invoke();
}
