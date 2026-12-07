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
    /// <param name="title">
    /// The document title while this route's page is shown. The innermost shown route with a title wins.
    /// </param>
    /// <param name="meta">Any object the app chooses, for example an access rule a guard reads from <see cref="Router.Match"/>.</param>
    /// <param name="sameLink">What a navigation to the current path does while this route is the deepest one shown.</param>
    public Route(string pattern, Func<RouteParams, Node> render, string? title = null, object? meta = null, SameLink sameLink = SameLink.Ignore)
        : this(pattern, render)
    {
        Title = title;
        Meta = meta;
        SameLink = sameLink;

        // Only apps that use these options reach the code behind them.
        if (title is not null)
        {
            Routes.TitleChanged ??= Router.UpdateTitle;
        }

        if (sameLink == SameLink.Reload)
        {
            Router.SameLinkNavigated ??= Router.ReloadIfSameLink;
        }
    }

    public RoutePattern Pattern { get; }
    public Func<RouteParams, Node> Render { get; }

    /// <summary>The document title while this route's page is shown, or null.</summary>
    public string? Title { get; }

    /// <summary>The app's metadata for this route, or null.</summary>
    public object? Meta { get; }

    /// <summary>What a navigation to the current path does while this route is the deepest one shown.</summary>
    public SameLink SameLink { get; }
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

    /// <summary>Set by the first <see cref="Route"/> with a title; called before a page is built.</summary>
    internal static Action<Routes>? TitleChanged;

    private readonly IReadOnlyList<Route> routes;
    private readonly Func<Node>? notFound;
    private IReadOnlySignal<string>? outer;
    private Signal<string>? remainder;
    private Router? router;
    private Scope? owner;
    private Scope? pageScope;
    private Node? page;
    private Anchor? anchor;
    private string shownRest = string.Empty;

    public Routes(IReadOnlyList<Route> routes, Func<Node>? notFound = null)
    {
        this.routes = routes;
        this.notFound = notFound;
    }

    /// <summary>The Routes whose page this one is nested in, or null at the top level.</summary>
    internal Routes? Outer { get; private set; }

    /// <summary>The Routes built last in this one's page, or null. Check <see cref="IsLive"/> before use.</summary>
    internal Routes? Inner { get; private set; }

    /// <summary>False once the component or page that built this Routes is gone.</summary>
    internal bool IsLive => owner is null || !owner.IsDisposed;

    /// <summary>The shown route's index: -1 for the not-found page, -2 before the first match.</summary>
    internal int ShownIndex { get; private set; } = -2;

    internal RouteParams? ShownParams { get; private set; }

    /// <summary>The shown route, or null for the not-found page.</summary>
    internal Route? ShownRoute => ShownIndex >= 0 ? routes[ShownIndex] : null;

    /// <summary>True when the shown route is a prefix route, whose nested Routes match the rest of the path.</summary>
    internal bool ShowsPrefix => remainder is not null;

    /// <summary>The index of the first route matching <paramref name="path"/>, or -1.</summary>
    internal int Match(string path, out RouteParams parameters, out string rest)
    {
        for (var i = 0; i < routes.Count; i++)
        {
            if (routes[i].Pattern.TryMatch(path, out parameters, out rest))
            {
                return i;
            }
        }

        parameters = RouteParams.Empty;
        rest = string.Empty;
        return -1;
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
        }

        if (Outer is null)
        {
            router.Root = this;
        }
        else
        {
            Outer.Inner = this;
        }

        anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);

        _ = new Effect(() =>
        {
            var path = outer is null ? router.Path.Value : outer.Value;
            var index = Match(path, out var parameters, out var rest);
            shownRest = rest;

            if (index == ShownIndex && (index < 0 || parameters.SameAs(ShownParams!)))
            {
                if (remainder is not null)
                {
                    remainder.Value = rest;
                }

                return;
            }

            ShownIndex = index;
            ShownParams = parameters;
            Tracker.Untracked(Show);
        });
    }

    /// <summary>Disposes the shown page and builds the shown route's page again.</summary>
    internal void Rebuild() => Tracker.Untracked(Show);

    private void Show()
    {
        if (page is not null)
        {
            page.Remove();
            pageScope!.Dispose();
            page = null;
            pageScope = null;
        }

        var index = ShownIndex;
        var parameters = ShownParams!;
        pageScope = new Scope(owner);
        remainder = index >= 0 && routes[index].Pattern.IsPrefix ? new Signal<string>(shownRest) : null;
        pageScope.SetContext(PageKey, this);
        Inner = null;
        TitleChanged?.Invoke(this);
        router!.LevelChanged?.Invoke();

        page = pageScope.Run(() => index >= 0 ? routes[index].Render(parameters) : notFound?.Invoke());
        if (page is null)
        {
            pageScope.Dispose();
            pageScope = null;
            return;
        }

        Renderer.InsertBefore(anchor!.Id, page.Id);
    }
}
