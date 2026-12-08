using System.Threading.Tasks;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Reload with several Routes side by side and with a custom outlet, and edge cases.</summary>
public class RouterReloadBranchTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private int mainBuilds;
    private int sideBuilds;
    private int layoutBuilds;

    public RouterReloadBranchTests()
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
            Route("/", () => { mainBuilds++; return H1("Home"); }),
            Route("/mail/*", MailLayout))),
        El("aside", Routes(
            () => P("No help"),
            Route("/", () => { sideBuilds++; return P("Help: home"); }),
            Route("/mail/*", () => { sideBuilds++; return P("Help: mail"); }))));

    private Node MailLayout()
    {
        layoutBuilds++;
        return Section(Routes(
            Route("/", () => P("Inbox")),
            Route("/{id}", p => P("Message " + p.Get("id")), sameLink: SameLink.Reload)));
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
    public void Reload_rebuilds_a_custom_outlet_page()
    {
        var log = new List<string>();
        App.Mount(new Lambda(() => Div(new LoggingOutlet(log, Route("/", () => H1("Home"))))), "#app");

        router.Reload();

        Assert.Equal(["build /", "insert", "remove", "build /", "insert"], log);
    }

    [Fact]
    public void Reload_rebuilds_the_not_found_page()
    {
        var builds = 0;
        App.Mount(new Lambda(() => Div(Routes(() => { builds++; return P("404"); }, Route("/", () => H1("Home"))))), "#app");
        router.Navigate("/nope");

        router.Reload();

        Assert.Equal(2, builds);
        Assert.Equal("/nope", history.Path);
    }

    [Fact]
    public void Reload_without_any_Routes_does_nothing()
    {
        router.Reload();
        router.Reload(RouteLevel.All);

        Assert.Equal("/", history.Path);
    }

    [Fact]
    public void A_refused_reload_keeps_the_page()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.BeforeNavigate(nav => new ValueTask<bool>(nav.Kind != NavigationKind.Reload));

        router.Reload();

        Assert.Equal(1, mainBuilds);
        Assert.Equal(0, history.ScrollsToTop);
    }

    [Fact]
    public async Task NavigateAsync_to_a_same_link_reload_page_reloads_it()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/mail/7");
        var before = sideBuilds;

        Assert.True(await router.NavigateAsync("/mail/7"));

        Assert.Equal(before + 1, sideBuilds);
    }

    [Fact]
    public void Same_link_without_reload_does_nothing()
    {
        App.Mount(new Lambda(Shell), "#app");

        router.Navigate("/");                              // the home page has no sameLink

        Assert.Equal(1, mainBuilds);
        Assert.Equal(0, history.ScrollsToTop);
    }

    // Logs each step. The tests see the library's internals, so overrides here say "protected internal".
    private sealed class LoggingOutlet : RouteOutlet
    {
        private readonly List<string> log;
        private readonly IReadOnlyList<Route> routes;

        public LoggingOutlet(List<string> log, params Route[] routes)
        {
            this.log = log;
            this.routes = routes;
        }

        protected internal override IReadOnlyList<Route> GetRoutes() => routes;

        protected internal override Node? BuildPage(Route? route, RouteParams parameters)
        {
            log.Add("build " + route?.Pattern.Pattern);
            return base.BuildPage(route, parameters);
        }

        protected internal override void InsertPage(Node page)
        {
            log.Add("insert");
            base.InsertPage(page);
        }

        protected internal override void RemovePage(Node page)
        {
            log.Add("remove");
            base.RemovePage(page);
        }
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
