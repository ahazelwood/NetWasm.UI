using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A route outlet without a router, moving between paths that match no route, an outlet shown again after the place
/// it was shown in went, and the error-boundary outlet from docs/routing.md.
/// </summary>
public class RouteOutletEdgeTests : RendererTest
{
    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void An_outlet_without_an_installed_router_says_to_install_one()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"))))), "#app"));

        Assert.Contains("Router.Install", ex.Message);
    }

    [Fact]
    public void Moving_between_two_unmatched_paths_keeps_the_not_found_page()
    {
        var router = Router.Install(new MemoryHistory("/nowhere"));
        var builds = 0;
        App.Mount(new Lambda(() => Div(Routes(
            () => { builds++; return P("404 #" + builds); },
            Route("/", () => H1("Home"))))), "#app");
        Assert.Contains("<p>404 #1</p>", Dom.Html);

        router.Navigate("/elsewhere");                 // still no route: the same not-found page stays

        Assert.Contains("<p>404 #1</p>", Dom.Html);
        Assert.Equal(1, builds);

        router.Navigate("/");
        router.Navigate("/gone");                       // after a real page, not-found is built again

        Assert.Contains("<p>404 #2</p>", Dom.Html);
    }

    [Fact]
    public void The_same_routes_shown_again_builds_its_page_again()
    {
        var router = Router.Install(new MemoryHistory("/"));
        var builds = 0;
        var routes = Routes(Route("/", () => { builds++; return H1("Home " + builds); }), Route("/b", () => H1("B")));
        var shown = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => shown.Value, () => Div(routes)), P("stay"))), "#app");
        Assert.Contains("<h1>Home 1</h1>", Dom.Html);

        shown.Value = false;
        Assert.DoesNotContain("<h1>", Dom.Html);
        shown.Value = true;                               // the same match as before, but its page went with the branch

        Assert.Contains("<h1>Home 2</h1>", Dom.Html);
        Assert.Equal(2, builds);
        Assert.NotNull(routes.Page);

        router.Navigate("/b");                            // removes the new page, not a node the first one released

        Assert.Contains("<h1>B</h1>", Dom.Html);
        Assert.DoesNotContain("Home", Dom.Html);
        Assert.Contains("<p>stay</p>", Dom.Html);
    }

    [Fact]
    public void An_outlet_shown_again_elsewhere_forgets_the_outlet_it_was_nested_in()
    {
        var router = Router.Install(new MemoryHistory("/s/a"));
        var inner = Routes(() => P("none"), Route("/a", () => H1("A")));
        var outer = Routes(Route("/s/*", () => Div(inner)));
        var atTop = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(Div(outer), When(() => atTop.Value, () => Div(inner)))), "#app");
        Assert.Same(outer, inner.Outer);
        Assert.Contains("<h1>A</h1>", Dom.Html);

        router.Navigate("/a");                            // the prefix route's page goes, and the inner outlet with it
        atTop.Value = true;

        Assert.Null(inner.Outer);
        Assert.Contains("<h1>A</h1>", Dom.Html);         // matched against the whole path now
        Assert.DoesNotContain("none", Dom.Html);
    }

    [Fact]
    public void An_outlet_shown_in_two_places_at_once_says_to_create_one_for_each()
    {
        Router.Install(new MemoryHistory("/"));
        var routes = Routes(Route("/", () => H1("Home")));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Div(Div(routes), Div(routes))), "#app"));

        Assert.Contains("shown elsewhere", ex.Message);
    }

    [Fact]
    public void The_documented_error_boundary_outlet_shows_a_failing_page_s_error_and_keeps_working()
    {
        var router = Router.Install(new MemoryHistory("/broken"));
        App.Mount(new Lambda(() => Div(new SafeRoutes(
            Route("/", () => H1("Home")),
            Route("/broken", () => throw new InvalidOperationException("no data"))))), "#app");

        Assert.Contains("<div class=\"page\"><p>This page failed: no data</p>", Dom.Html);

        router.Navigate("/");

        Assert.Contains("<div class=\"page\"><h1>Home</h1>", Dom.Html);
        router.Navigate("/missing");
        Assert.Contains("<div class=\"page\"><p>Not found</p>", Dom.Html);
    }

    // The example in docs/routing.md ("Custom outlets"). This project sees the library's internals, so its overrides say
    // "protected internal"; an app writes "protected", as the docs do.
    private sealed class SafeRoutes : RouteOutlet
    {
        private readonly Route[] routes;

        public SafeRoutes(params Route[] routes) => this.routes = routes;

        protected internal override IReadOnlyList<Route> GetRoutes() => routes;

        protected internal override Node? BuildPage(Route? route, RouteParams p) =>
            Div(Class("page"), ErrorBoundary(
                () => base.BuildPage(route, p) ?? P("Not found"),
                error => P("This page failed: " + error.Message)));
    }
}
