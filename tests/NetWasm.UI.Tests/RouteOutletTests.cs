using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>A custom <see cref="RouteOutlet"/>: each lifecycle step can be overridden, and it nests like Routes.</summary>
public class RouteOutletTests : RendererTest
{
    private readonly MemoryHistory history = new("/inbox");
    private readonly Router router;

    public RouteOutletTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    // Matches paths ignoring case, wraps each page in a section and logs each step. The tests see the library's
    // internals, so overrides here say "protected internal"; in other assemblies they're "protected override".
    private sealed class TabOutlet : RouteOutlet
    {
        private readonly IReadOnlyList<Route> routes;

        public TabOutlet(List<string> log, params Route[] routes)
        {
            Log = log;
            this.routes = routes;
        }

        public List<string> Log { get; }

        protected internal override IReadOnlyList<Route> GetRoutes() => routes;

        protected internal override Route? Match(IReadOnlyList<Route> table, string path, out RouteParams parameters, out string rest) =>
            base.Match(table, path.ToLowerInvariant(), out parameters, out rest);

        protected internal override Node? BuildPage(Route? route, RouteParams parameters)
        {
            Log.Add("build " + (route?.Pattern.Pattern ?? "none"));
            return Section(Class("tab"), route is not null ? route.Render(parameters) : P("No tab"));
        }

        protected internal override void InsertPage(Node page)
        {
            Log.Add("insert");
            base.InsertPage(page);
        }

        protected internal override void RemovePage(Node page)
        {
            Log.Add("remove");
            base.RemovePage(page);
        }
    }

    // Shows nothing for a route that matches nothing, and never inserts.
    private sealed class EmptyOutlet : RouteOutlet
    {
        protected internal override IReadOnlyList<Route> GetRoutes() => [];

        protected internal override Node? BuildPage(Route? route, RouteParams parameters) => null;
    }

    [Fact]
    public void A_custom_outlet_builds_inserts_and_removes_pages_through_its_overrides()
    {
        var log = new List<string>();
        TabOutlet? tabs = null;
        App.Mount(new Lambda(() => Div(tabs = new TabOutlet(log, Route("/inbox", () => H1("Inbox")), Route("/sent", () => H1("Sent"))))), "#app");
        Assert.Contains("<section class=\"tab\"><h1>Inbox</h1></section>", Dom.Html);

        router.Navigate("/SENT");

        Assert.Contains("<section class=\"tab\"><h1>Sent</h1></section>", Dom.Html);
        Assert.DoesNotContain("Inbox", Dom.Html);
        Assert.Equal(["build /inbox", "insert", "remove", "build /sent", "insert"], log);
        Assert.Equal("/sent", tabs!.ShownRoute!.Pattern.Pattern);
        Assert.Null(tabs.Outer);
    }

    [Fact]
    public void The_same_match_keeps_the_page()
    {
        var log = new List<string>();
        App.Mount(new Lambda(() => Div(new TabOutlet(log, Route("/inbox", () => H1("Inbox"))))), "#app");

        router.Navigate("/INBOX");             // matches the same route with the same parameters

        Assert.Equal(["build /inbox", "insert"], log);
    }

    [Fact]
    public void No_match_builds_the_not_found_page_through_BuildPage()
    {
        var log = new List<string>();
        TabOutlet? tabs = null;
        App.Mount(new Lambda(() => Div(tabs = new TabOutlet(log, Route("/inbox", () => H1("Inbox"))))), "#app");

        router.Navigate("/nowhere");

        Assert.Contains("<p>No tab</p>", Dom.Html);
        Assert.Null(tabs!.ShownRoute);
        Assert.Equal(["build /inbox", "insert", "remove", "build none", "insert"], log);
    }

    [Fact]
    public void A_null_page_shows_nothing()
    {
        EmptyOutlet? outlet = null;
        App.Mount(new Lambda(() => Div(Id("box"), outlet = new EmptyOutlet())), "#app");

        Assert.Null(outlet!.Page);
        Assert.DoesNotContain("<p", Dom.Html);
    }

    [Fact]
    public void A_page_scope_is_disposed_when_the_page_goes()
    {
        var cleanups = 0;
        App.Mount(new Lambda(() => Div(new TabOutlet(new List<string>(),
            Route("/inbox", () =>
            {
                OnCleanup(() => cleanups++);
                return H1("Inbox");
            }),
            Route("/sent", () => H1("Sent"))))), "#app");

        router.Navigate("/sent");

        Assert.Equal(1, cleanups);
    }

    [Fact]
    public void Routes_nest_in_a_custom_outlet()
    {
        var log = new List<string>();
        TabOutlet? tabs = null;
        Routes? inner = null;
        App.Mount(new Lambda(() => Div(tabs = new TabOutlet(log,
            Route("/mail/*", () => Div(inner = Routes(() => P("inner 404"), Route("/inbox", () => P("inner inbox")), Route("/sent", () => P("inner sent"))))),
            Route("/other", () => H1("Other"))))), "#app");
        router.Navigate("/mail/inbox");

        Assert.Contains("<p>inner inbox</p>", Dom.Html);
        Assert.Same(tabs, inner!.Outer);
        Assert.Equal("/mail/*", tabs!.ShownRoute!.Pattern.Pattern);
        Assert.NotNull(tabs.Page);

        log.Clear();
        router.Navigate("/mail/sent");          // only the nested part changes: the custom outlet keeps its page

        Assert.Contains("<p>inner sent</p>", Dom.Html);
        Assert.Empty(log);
        Assert.Equal("/sent", inner.ShownRoute!.Pattern.Pattern);
    }

    [Fact]
    public void Routes_is_a_route_outlet()
    {
        Routes? routes = null;
        App.Mount(new Lambda(() => Div(routes = Routes(Route("/inbox", () => H1("Inbox"))))), "#app");

        RouteOutlet outlet = routes!;
        Assert.Equal("/inbox", outlet.ShownRoute!.Pattern.Pattern);
        Assert.NotNull(outlet.Page);
        Assert.Equal(0, outlet.ShownParams!.Count);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
