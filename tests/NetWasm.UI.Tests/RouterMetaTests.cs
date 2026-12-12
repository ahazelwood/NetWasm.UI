using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route titles and meta, Router.Match, and several Routes side by side.</summary>
public class RouterMetaTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterMetaTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Node Shell() =>
        Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home"), title: "Home"),
            Route("/alerts", () => H1("Alerts"), title: "Alerts"),
            Route("/plain", () => H1("Plain")),
            Route("/settings/*", Settings, title: "Settings")));

    private static Node Settings() =>
        Section(Routes(
            Route("/", () => P("Overview")),
            Route("/profile", () => P("Profile"), title: "Profile"),
            Route("/security", () => P("Security"))));

    [Fact]
    public void The_innermost_shown_title_wins()
    {
        App.Mount(new Lambda(Shell), "#app");
        Assert.Equal("Home", history.Title);

        router.Navigate("/settings/profile");
        Assert.Equal("Profile", history.Title);

        router.Navigate("/settings/security");      // no title of its own: the layout's
        Assert.Equal("Settings", history.Title);

        router.Navigate("/alerts");
        Assert.Equal("Alerts", history.Title);
    }

    [Fact]
    public void Without_a_shown_title_the_document_gets_its_own_back()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/alerts");
        Assert.Equal("Alerts", history.Title);

        router.Navigate("/plain");                  // as if /plain were opened directly: the document's own title
        Assert.Null(history.Title);
        var sets = history.TitleSets;

        router.Navigate("/nope");                   // the not-found page too, with no second call
        Assert.Null(history.Title);
        Assert.Equal(sets, history.TitleSets);

        router.Navigate("/alerts");
        Assert.Equal("Alerts", history.Title);
    }

    [Fact]
    public void A_navigation_sets_the_title_once_and_only_when_it_changes()
    {
        App.Mount(new Lambda(Shell), "#app");
        Assert.Equal(1, history.TitleSets);

        router.Navigate("/settings/profile");       // the layout and its child both change: one call, the final title
        Assert.Equal(("Profile", 2), (history.Title, history.TitleSets));

        router.Navigate("/settings/security");      // falls back to the layout's title
        Assert.Equal(("Settings", 3), (history.Title, history.TitleSets));

        router.Navigate("/settings/");              // another untitled child: the same title, no call
        Assert.Contains("<p>Overview</p>", Dom.Html);
        Assert.Equal(("Settings", 3), (history.Title, history.TitleSets));
    }

    [Fact]
    public void Without_titles_the_router_never_sets_one()
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home")), Route("/b", () => H1("B"))))), "#app");
        router.Navigate("/b");

        Assert.Null(history.Title);
    }

    [Fact]
    public void A_custom_history_without_the_browser_bridge_skips_titles()
    {
        Router.Install(new PlainHistory("/"));
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"), title: "Home")))), "#app");

        Assert.Contains("<h1>Home</h1>", Dom.Html);
    }

    [Fact]
    public void Match_lists_the_shown_routes_outermost_first_and_follows_navigation()
    {
        App.Mount(new Lambda(Shell), "#app");
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(string.Join(" | ", router.Match.Value.Select(m => m.Route.Pattern.Pattern + " " + m.Params.Count))));

        router.Navigate("/settings/profile");
        router.Navigate("/nope");

        Assert.Equal(["/ 0", "/settings/* 0 | /profile 0", ""], seen.Distinct());
        Assert.Empty(router.Match.Value);
    }

    [Fact]
    public void Match_carries_meta_and_parameters()
    {
        var access = new object();
        App.Mount(new Lambda(() => Div(Routes(Route("/users/{id}", p => P("User " + p.Get("id")), meta: access)))), "#app");
        router.Navigate("/users/42");

        var match = Assert.Single(router.Match.Value);
        Assert.Same(access, match.Route.Meta);
        Assert.Equal("42", match.Params.Get("id"));
    }

    [Fact]
    public void Match_first_read_while_a_page_builds_outlives_the_page()
    {
        IReadOnlySignal<IReadOnlyList<RouteMatch>>? match = null;
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => { match = router.Match; return H1("Home"); }),
            Route("/b", () => H1("B"))))), "#app");

        router.Navigate("/b");                      // the page that first read Match is disposed

        Assert.Equal("/b", Assert.Single(match!.Value).Route.Pattern.Pattern);
    }

    [Fact]
    public void Side_by_side_both_show_and_the_first_built_title_wins_at_the_same_depth()
    {
        App.Mount(new Lambda(() => Div(
            Main(Routes(
                () => P("404"),
                Route("/", () => H1("Home"), title: "Home"),
                Route("/mail/*", () => Section(Routes(Route("/{id}", p => P("Message " + p.Get("id")), title: "Message"))), title: "Mail"))),
            El("aside", Routes(
                () => P("No help"),
                Route("/", () => P("Help: home"), title: "Help"),
                Route("/mail/*", () => P("Help: mail")))))), "#app");
        Assert.Contains("<h1>Home</h1>", Dom.Html);
        Assert.Contains("<p>Help: home</p>", Dom.Html);
        Assert.Equal("Home", history.Title);             // the sidebar's "Help" is built later at the same depth

        router.Navigate("/mail/7");
        Assert.Equal("Message", history.Title);           // the innermost title, wherever it is
        Assert.Equal(["/mail/*", "/{id}", "/mail/*"], router.Match.Value.Select(m => m.Route.Pattern.Pattern));
    }

    [Fact]
    public void A_branch_that_is_gone_drops_out()
    {
        var showSide = new Signal<bool>(true);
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

    [Fact]
    public void A_title_is_plain_text()
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"), title: "<b>Tom & Jerry</b>")))), "#app");

        Assert.Equal("<b>Tom & Jerry</b>", history.Title);   // handed to document.title as is, never parsed as HTML
    }

    private sealed class PlainHistory : IHistory
    {
        public PlainHistory(string path) => Path = path;

        public string Path { get; private set; }

        public event Action<string>? Changed { add { } remove { } }

        public void Navigate(string path, bool replace) => Path = path;
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
