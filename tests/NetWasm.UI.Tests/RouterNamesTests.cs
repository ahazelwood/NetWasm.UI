using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route names: PathFor and HasRoute.</summary>
public class RouterNamesTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterNamesTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        DevWarnings.Handler = null;
        base.Dispose();
    }

    private Route[] Table() =>
    [
        Route("/", () => H1("Home"), name: "t-home"),
        Route("/users/{id}", p => H1("User " + p.Get("id")), name: "t-user"),
        Route("/files/{*path}", p => H1("File " + p.Get("path")), name: "t-file"),
        Route("/org/{org}/*", () => Section(Routes()), name: "t-org", children:
        [
            Route("/", () => P("Org home")),
            Route("/repos/{repo}", p => P("Repo " + p.Get("repo")), name: "t-repo"),
        ]),
        Route("/settings", () => Section(Routes()), name: "t-settings", children:
        [
            Route("/", () => P("Overview")),
            Route("/profile", () => P("Profile"), name: "t-profile"),
        ]),
    ];

    [Fact]
    public void PathFor_builds_paths_before_any_Routes_is_built()
    {
        _ = Table();

        Assert.Equal("/", router.PathFor("t-home"));
        Assert.Equal("/users/42", router.PathFor("t-user", ("id", "42")));
        Assert.Equal("/users/Ada%20L", router.PathFor("t-user", ("id", "Ada L")));
        Assert.Equal("/files/a/b%20c", router.PathFor("t-file", ("path", "a/b c")));
        Assert.Equal("/org/acme", router.PathFor("t-org", ("org", "acme")));
        Assert.Equal("/org/acme/repos/ui", router.PathFor("t-repo", ("org", "acme"), ("repo", "ui")));
        Assert.Equal("/settings", router.PathFor("t-settings"));            // children: a prefix without the /*
        Assert.Equal("/settings/profile", router.PathFor("t-profile"));
    }

    [Fact]
    public void PathFor_reports_missing_and_extra_values_and_unknown_names()
    {
        _ = Table();

        Assert.Throws<ArgumentException>(() => router.PathFor("t-user"));
        Assert.Throws<ArgumentException>(() => router.PathFor("t-user", ("id", "1"), ("page", "2")));
        Assert.Throws<InvalidOperationException>(() => router.PathFor("t-nope"));
    }

    [Theory]
    [InlineData("a/b", "/users/a%2Fb")]
    [InlineData("a?x=1", "/users/a%3Fx%3D1")]
    [InlineData("a#top", "/users/a%23top")]
    [InlineData("%2F", "/users/%252F")]
    [InlineData("100%", "/users/100%25")]
    [InlineData("Zoë 日本", "/users/Zo%C3%AB%20%E6%97%A5%E6%9C%AC")]
    [InlineData("...", "/users/...")]
    [InlineData(".hidden", "/users/.hidden")]
    public void PathFor_encodes_values_so_they_stay_in_their_segment(string value, string expected)
    {
        _ = Table();

        var path = router.PathFor("t-user", ("id", value));

        Assert.Equal(expected, path);
        router.Navigate(path);
        App.Mount(new Lambda(() => Div(Routes(Table()))), "#app");
        Assert.Contains("User " + value.Replace("&", "&amp;"), Dom.Html);   // round-trips to the same route and value
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public void PathFor_rejects_values_the_browser_would_resolve_elsewhere(string value)
    {
        _ = Table();

        // "/users/.." would resolve to "/", and browsers treat %2E%2E as ".." too, so encoding can't help.
        Assert.Throws<ArgumentException>(() => router.PathFor("t-user", ("id", value)));
    }

    [Theory]
    [InlineData("a/../../admin")]
    [InlineData("../admin")]
    [InlineData("a/./b")]
    public void A_catch_all_keeps_its_slashes_but_not_dot_segments(string value)
    {
        _ = Table();

        Assert.Throws<ArgumentException>(() => router.PathFor("t-file", ("path", value)));
    }

    [Fact]
    public void A_catch_all_encodes_each_segment_and_drops_empty_ones()
    {
        _ = Table();

        Assert.Equal("/files/a/b%3Fc/d%23e", router.PathFor("t-file", ("path", "/a//b?c/d#e/")));
    }

    [Fact]
    public void A_route_in_a_layouts_own_Routes_learns_its_parent_when_the_layout_is_shown()
    {
        var inner = Route("/edit", () => P("Edit"), name: "t-own-edit");
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/docs/*", () => Section(Routes(Route("/", () => P("Docs")), inner)))))), "#app");

        var warnings = new List<string>();
        DevWarnings.Handler = warnings.Add;

        Assert.Equal("/edit", router.PathFor("t-own-edit"));          // not known yet: taken as top-level
        Assert.Single(warnings);                                     // debug builds say so
        Assert.Contains("children:", warnings[0]);
        Assert.False(router.HasRoute("t-own-edit"));

        router.Navigate("/docs");
        Assert.Equal("/docs/edit", router.PathFor("t-own-edit"));
        Assert.Single(warnings);
        Assert.True(router.HasRoute("t-own-edit"));
    }

    [Fact]
    public void HasRoute_is_true_for_named_routes_in_a_table()
    {
        App.Mount(new Lambda(() => Div(Routes(Table()))), "#app");

        Assert.True(router.HasRoute("t-home"));
        Assert.True(router.HasRoute("t-repo"));                       // through declared children
        Assert.False(router.HasRoute("t-nope"));

        _ = Route("/elsewhere", () => P("x"), name: "t-loose");      // named, but in no table
        Assert.False(router.HasRoute("t-loose"));
    }

    [Fact]
    public void HasRoute_sees_every_branch_side_by_side()
    {
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/", () => H1("Home")))),
            El("aside", Routes(Route("/", () => P("Help"), name: "sb-help"))))), "#app");

        Assert.True(router.HasRoute("sb-help"));                      // in the second outermost table
    }

    [Fact]
    public void A_branch_that_is_gone_no_longer_counts()
    {
        var showSide = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            Main(Routes(Route("/", () => H1("Home")))),
            new Show(() => showSide.Value, () => El("aside", Routes(Route("/", () => P("Help"), name: "gone-help")))))), "#app");
        Assert.True(router.HasRoute("gone-help"));

        showSide.Value = false;

        Assert.False(router.HasRoute("gone-help"));
    }

    [Fact]
    public void The_latest_route_with_a_name_owns_it()
    {
        _ = Route("/old", () => P("Old"), name: "t-dup");
        _ = Route("/new", () => P("New"), name: "t-dup");

        Assert.Equal("/new", router.PathFor("t-dup"));
    }

    [Fact]
    public void Without_a_handler_PathFor_warns_nobody()
    {
        _ = Route("/x", () => P("x"), name: "t-quiet");
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"))))), "#app");

        Assert.Equal("/x", router.PathFor("t-quiet"));               // release builds: no handler, no warning code run
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
