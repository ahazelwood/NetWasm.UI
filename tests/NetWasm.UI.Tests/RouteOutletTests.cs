using System.Threading.Tasks;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>A custom <see cref="RouteOutlet"/>: each lifecycle step can be overridden, and the router treats it like Routes.</summary>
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

    // Matches paths ignoring case, wraps each page in a section, keeps every page, and logs each step. The tests see the
    // library's internals, so overrides here say "protected internal"; in other assemblies they're "protected override".
    private sealed class TabOutlet : RouteOutlet
    {
        private readonly IReadOnlyList<Route> routes;

        public TabOutlet(List<string> log, bool keepAll, params Route[] routes)
        {
            Log = log;
            this.routes = routes;
            if (keepAll)
            {
                EnableKeptPages();
                MaxKeptPages = 2;
            }

            KeepAll = keepAll;
        }

        public List<string> Log { get; }

        public bool KeepAll { get; }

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

        protected internal override bool ShouldKeep(Route route) => KeepAll || base.ShouldKeep(route);
    }

    [Fact]
    public void A_custom_outlet_builds_inserts_and_removes_pages_through_its_overrides()
    {
        var log = new List<string>();
        App.Mount(new Lambda(() => Div(new TabOutlet(log, false, Route("/inbox", () => H1("Inbox")), Route("/sent", () => H1("Sent"))))), "#app");
        Assert.Contains("<section class=\"tab\"><h1>Inbox</h1></section>", Dom.Html);

        router.Navigate("/SENT");

        Assert.Contains("<section class=\"tab\"><h1>Sent</h1></section>", Dom.Html);
        Assert.Equal(["build /inbox", "insert", "remove", "build /sent", "insert"], log);
        Assert.Equal("/sent", Assert.Single(router.Match.Value).Route.Pattern.Pattern);
    }

    [Fact]
    public void Guards_see_the_custom_match()
    {
        var log = new List<string>();
        IReadOnlyList<RouteMatch>? seen = null;
        router.BeforeNavigate(request =>
        {
            seen = request.ToMatch;
            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(new TabOutlet(log, false, Route("/inbox", () => H1("Inbox")), Route("/sent", () => H1("Sent"))))), "#app");

        router.Navigate("/Sent");

        Assert.Equal("/sent", Assert.Single(seen!).Route.Pattern.Pattern);
    }

    [Fact]
    public void Routes_nest_in_a_custom_outlet_and_leave_guards_find_its_page()
    {
        var log = new List<string>();
        var asked = 0;
        TabOutlet? tabs = null;
        Routes? inner = null;
        App.Mount(new Lambda(() => Div(tabs = new TabOutlet(log, false,
            Route("/inbox", () =>
            {
                router.BeforeLeave(_ => { asked++; return new ValueTask<bool>(true); });
                return Div(inner = Routes(() => P("inner 404"), Route("/inbox", () => P("inner inbox"))));
            }),
            Route("/sent", () => H1("Sent"))))), "#app");

        Assert.Contains("<p>inner inbox</p>", Dom.Html);
        Assert.Same(tabs, inner!.Outer);
        Assert.Equal("/inbox", tabs!.ShownRoute!.Pattern.Pattern);
        Assert.NotNull(tabs.Page);

        router.Navigate("/sent");
        Assert.Equal(1, asked);
    }

    [Fact]
    public void A_custom_outlet_can_keep_every_page_up_to_its_limit()
    {
        var log = new List<string>();
        var shown = new List<string>();
        Node Tab(string name)
        {
            OnActivated(() => shown.Add(name));
            return H1(name);
        }

        App.Mount(new Lambda(() => Div(new TabOutlet(log, true,
            Route("/inbox", () => Tab("inbox")),
            Route("/a", () => Tab("a")),
            Route("/b", () => Tab("b")),
            Route("/c", () => Tab("c"))))), "#app");

        router.Navigate("/a");
        router.Navigate("/inbox");                // comes back
        router.Navigate("/b");
        router.Navigate("/c");                    // three put aside past a limit of two: a goes
        router.Navigate("/a");

        Assert.Equal(["build /inbox", "build /a", "build /b", "build /c", "build /a"], log.Where(l => l.StartsWith("build", StringComparison.Ordinal)));
        Assert.Equal(["inbox", "a", "inbox", "b", "c", "a"], shown);
    }

    [Fact]
    public void Reload_rebuilds_a_custom_outlet_page()
    {
        var log = new List<string>();
        App.Mount(new Lambda(() => Div(new TabOutlet(log, true, Route("/inbox", () => H1("Inbox"))))), "#app");

        router.Reload();

        Assert.Equal(["build /inbox", "insert", "remove", "build /inbox", "insert"], log);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
