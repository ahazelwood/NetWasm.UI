using System.Threading.Tasks;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Several Routes side by side (a main area and a sidebar): reload, Match, ToMatch, titles and HasRoute see them all.</summary>
public class RouterSideBySideTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private int mainBuilds;
    private int sideBuilds;
    private int layoutBuilds;

    public RouterSideBySideTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Node Shell() => Div(
        Main(Routes(
            () => P("404"),
            Route("/", () => { mainBuilds++; return H1("Home"); }, title: "Home"),
            Route("/mail/*", MailLayout, title: "Mail", children:
            [
                Route("/", () => P("Inbox")),
                Route("/{id}", p => P("Message " + p.Get("id")), title: "Message", sameLink: SameLink.Reload),
            ]))),
        El("aside", Routes(
            () => P("No help"),
            Route("/", () => { sideBuilds++; return P("Help: home"); }, title: "Help", name: "sb-help-home"),
            Route("/mail/*", () => { sideBuilds++; return P("Help: mail"); }))));

    private Node MailLayout()
    {
        layoutBuilds++;
        return Section(Routes());
    }

    [Fact]
    public void Both_show_their_match_and_the_first_built_title_wins_at_the_same_depth()
    {
        App.Mount(new Lambda(Shell), "#app");
        Assert.Contains("<h1>Home</h1>", Dom.Html);
        Assert.Contains("<p>Help: home</p>", Dom.Html);
        Assert.Equal("Home", history.Title);             // the sidebar's "Help" is built later at the same depth

        router.Navigate("/mail/7");
        Assert.Equal("Message", history.Title);           // the innermost title, wherever it is
        Assert.Equal(["/mail/*", "/{id}", "/mail/*"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void Reload_rebuilds_the_innermost_page_of_each_branch()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Reload();
        Assert.Equal(2, mainBuilds);
        Assert.Equal(2, sideBuilds);

        router.Navigate("/mail/7");
        Assert.Equal(1, layoutBuilds);
        router.Reload();
        Assert.Equal(1, layoutBuilds);                     // the layout stays; its child page and the sidebar rebuild
        Assert.Equal(4, sideBuilds);

        router.Reload(RouteLevel.All);
        Assert.Equal(2, layoutBuilds);
        Assert.Equal(5, sideBuilds);
    }

    [Fact]
    public void SameLink_reload_in_one_branch_works_beside_another()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/mail/7");
        var before = sideBuilds;

        router.Navigate("/mail/7");                        // the main area's page asks for a reload

        Assert.Equal(before + 1, sideBuilds);
    }

    [Fact]
    public void ToMatch_and_HasRoute_see_every_branch()
    {
        IReadOnlyList<RouteMatch>? seen = null;
        router.BeforeNavigate(nav => { seen = nav.ToMatch; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(Shell), "#app");

        router.Navigate("/mail/7");

        Assert.Equal(["/mail/*", "/{id}", "/mail/*"], seen!.Select(m => m.Route.Pattern.Pattern));
        Assert.True(router.HasRoute("sb-help-home"));      // in the second outermost table
    }

    [Fact]
    public void A_branch_that_is_gone_drops_out()
    {
        var showSide = new NetWasm.UI.Reactive.Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/", () => H1("Home"), title: "Home"))),
            new Show(() => showSide.Value, () => El("aside", Routes(
                Route("/*", () => Div(Routes(Route("/", () => P("Help"), title: "Help"))))))))), "#app");
        Assert.Equal(3, router.Match.Value.Count);
        Assert.Equal("Help", history.Title);              // deeper than Home

        showSide.Value = false;                           // not a navigation: Match and the title still follow

        Assert.Single(router.Match.Value);
        Assert.Equal("Home", history.Title);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
