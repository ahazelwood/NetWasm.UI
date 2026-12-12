using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Three Routes side by side that come and go in any order, the same outlets shown again, and titles once the router is
/// gone.
/// </summary>
public class RouterMetaEdgeTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterMetaEdgeTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private static Node Panel(string name) =>
        El("aside", Routes(Route("/", () => P(name), title: name)));

    [Fact]
    public void Three_side_by_side_come_and_go_in_any_order()
    {
        var a = new Signal<bool>(true);
        var b = new Signal<bool>(true);
        var c = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            new Show(() => a.Value, () => Panel("A")),
            new Show(() => b.Value, () => Panel("B")),
            new Show(() => c.Value, () => Panel("C")))), "#app");
        Assert.Equal(["A", "B", "C"], router.Match.Value.Select(m => m.Route.Title));
        Assert.Equal("A", history.Title);                // the first built wins at the same depth

        b.Value = false;                                  // the middle one goes
        b.Value = true;                                   // and comes back: built last, so listed last
        Assert.Equal(["A", "C", "B"], router.Match.Value.Select(m => m.Route.Title));

        a.Value = false;                                  // the first one goes
        Assert.Equal(["C", "B"], router.Match.Value.Select(m => m.Route.Title));
        Assert.Equal("C", history.Title);

        a.Value = true;                                   // a new outlet skips the gone first one
        Assert.Equal(["C", "B", "A"], router.Match.Value.Select(m => m.Route.Title));
        Assert.Equal("C", history.Title);
    }

    [Fact]
    public void A_branch_that_goes_after_the_router_is_reset_sets_no_title()
    {
        var side = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/", () => H1("Home"), title: "Home"))),
            new Show(() => side.Value, () => Panel("Help")))), "#app");
        Assert.Equal("Home", history.Title);
        Router.Reset();

        side.Value = false;                               // the branch goes with no router to tell

        Assert.Equal("Home", history.Title);
        Assert.Null(Router.Current);
    }

    [Fact]
    public void The_same_outlets_shown_again_side_by_side_are_listed_once()
    {
        Routes Outlet(string name) => Routes(Route("/", () => P(name), title: name));
        var (ra, rb, rc) = (Outlet("A"), Outlet("B"), Outlet("C"));
        var a = new Signal<bool>(true);
        var b = new Signal<bool>(true);
        var c = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            new Show(() => a.Value, () => El("aside", ra)),
            new Show(() => b.Value, () => El("aside", rb)),
            new Show(() => c.Value, () => El("aside", rc)))), "#app");

        a.Value = false;
        a.Value = true;                                   // the first in the list, shown again: listed last
        Assert.Equal(["B", "C", "A"], router.Match.Value.Select(m => m.Route.Title));

        c.Value = false;
        c.Value = true;                                   // one in the middle, shown again
        Assert.Equal(["B", "A", "C"], router.Match.Value.Select(m => m.Route.Title));

        c.Value = false;
        c.Value = true;                                   // the last, found after walking past the others
        Assert.Equal(["B", "A", "C"], router.Match.Value.Select(m => m.Route.Title));
        Assert.Equal("B", history.Title);
        Assert.Equal(3, Dom.QueryAll("p").Count);
    }

    [Fact]
    public void An_inner_outlet_shown_again_at_the_top_is_no_longer_counted_by_the_page_it_left()
    {
        router.Navigate("/s/a");
        var inner = Routes(Route("/a", () => P("inner"), title: "Inner"), Route("/s/a", () => P("top"), title: "Top"));
        var inPage = new Signal<bool>(true);
        var atTop = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(
            Routes(Route("/s/*", () => Div(new Show(() => inPage.Value, () => Div(inner))), title: "Outer")),
            new Show(() => atTop.Value, () => Div(inner)))), "#app");
        Assert.Equal(["Outer", "Inner"], router.Match.Value.Select(m => m.Route.Title));

        inPage.Value = false;                             // its place in the page goes; the page stays
        atTop.Value = true;                               // and it's shown at the top, matching the whole path

        Assert.Null(inner.Outer);
        Assert.Equal(["Outer", "Top"], router.Match.Value.Select(m => m.Route.Title));
        Assert.Equal("Outer", history.Title);
    }

    private static List<RouteOutlet> Reachable(RouteOutlet? first, List<RouteOutlet>? found = null)
    {
        found ??= [];
        for (var level = first; level is not null; level = level.Next)
        {
            found.Add(level);
            Reachable(level.FirstInner, found);
        }

        return found;
    }

    [Fact]
    public void An_outlet_hidden_without_a_navigation_is_no_longer_reachable_from_the_router()
    {
        var side = new Signal<bool>(true);
        var main = Routes(Route("/", () => H1("Home"), title: "Home"));
        var help = Routes(Route("/", () => P("Help")));
        App.Mount(new Lambda(() => Div(
            Main(main),
            new Show(() => side.Value, () => El("aside", help)))), "#app");
        Assert.Equal([main, help], Reachable(router.FirstRoot));

        side.Value = false;                               // nothing else is added at the top level afterwards

        Assert.Equal([main], Reachable(router.FirstRoot));
        Assert.Null(main.Next);
    }

    [Fact]
    public void A_nested_outlet_hidden_without_a_navigation_is_no_longer_reachable_from_the_page_around_it()
    {
        router.Navigate("/s/a");
        var shown = new Signal<bool>(true);
        var inner = Routes(Route("/a", () => P("inner"), title: "Inner"));
        var outer = Routes(Route("/s/*", () => Div(new Show(() => shown.Value, () => Div(inner))), title: "Outer"));
        App.Mount(new Lambda(() => Div(outer)), "#app");
        Assert.Equal([outer, inner], Reachable(router.FirstRoot));
        Assert.Equal("Inner", history.Title);

        shown.Value = false;                              // the page stays; only the nested outlet goes

        Assert.Null(outer.FirstInner);
        Assert.Equal([outer], Reachable(router.FirstRoot));
        Assert.Equal("Outer", history.Title);
    }
}
