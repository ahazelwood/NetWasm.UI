using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Routes declared with <c>children:</c>, rendered by <c>Routes()</c> in the parent's page.</summary>
public class RouterChildrenTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private int layoutBuilds;

    public RouterChildrenTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private Node SettingsLayout()
    {
        layoutBuilds++;
        return Section(Routes(() => P("No such setting")));
    }

    private Route[] Table() =>
    [
        Route("/", () => H1("Home")),
        Route("/org/{org}/*", p => Section(H2("Org " + p.Get("org")), Routes()), children:
        [
            Route("/", () => P("Org home")),
            Route("/repos/{repo}", p => P("Repo " + p.Get("repo"))),
        ]),
        Route("/settings/*", SettingsLayout, children:
        [
            Route("/", () => P("Overview")),
            Route("/profile", () => P("Profile")),
            Route("/billing", () => P("Billing")),
        ]),
    ];

    [Fact]
    public void Declared_children_render_with_Routes_and_keep_the_layout()
    {
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Table()))), "#app");

        router.Navigate("/settings");
        Assert.Contains("<p>Overview</p>", Dom.Html);
        router.Navigate("/settings/profile");
        Assert.Contains("<p>Profile</p>", Dom.Html);
        router.Navigate("/settings/nope");
        Assert.Contains("<p>No such setting</p>", Dom.Html);   // the not-found page inside the children
        Assert.Equal(1, layoutBuilds);
    }

    [Fact]
    public void Children_see_the_rest_of_a_parent_pattern_with_parameters()
    {
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Table()))), "#app");

        router.Navigate("/org/acme/repos/ui");
        Assert.Contains("<h2>Org acme</h2>", Dom.Html);
        Assert.Contains("<p>Repo ui</p>", Dom.Html);

        router.Navigate("/org/acme");
        Assert.Contains("<p>Org home</p>", Dom.Html);

        router.Navigate("/org/other/repos/ui");                    // the parent's parameter changes: a new layout
        Assert.Contains("<h2>Org other</h2>", Dom.Html);
        Assert.DoesNotContain("Org acme", Dom.Html);
    }

    [Fact]
    public void Without_children_not_found_nothing_is_shown()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/a", () => Section(Id("a"), Routes()), children: [Route("/b", () => P("B"))])))), "#app");

        router.Navigate("/a/zz");

        Assert.Contains("<section id=\"a\">", Dom.Html);
        Assert.DoesNotContain("<p>", Dom.Html);
    }

    [Fact]
    public void Routes_without_routes_outside_a_route_with_children_throws()
    {
        Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(Routes())), "#app"));
    }

    [Fact]
    public void Routes_without_routes_in_a_route_without_children_throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => Div(Routes(() => P("404"))))))), "#app"));
    }

    [Theory]
    [InlineData("/account")]
    [InlineData("/account/")]
    [InlineData("/account/*")]
    public void A_route_with_children_is_a_prefix_with_or_without_the_star(string pattern)
    {
        var account = Route(pattern, () => Section(Routes()), children:
        [
            Route("/", () => P("Account")),
            Route("/keys", () => P("Keys")),
        ]);
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Route("/", () => H1("Home")), account))), "#app");

        Assert.Equal("/account/*", account.Pattern.Pattern);
        router.Navigate("/account");
        Assert.Contains("<p>Account</p>", Dom.Html);
        router.Navigate("/account/keys");
        Assert.Contains("<p>Keys</p>", Dom.Html);
        router.Navigate("/accounts");                               // only whole segments
        Assert.Contains("<p>404</p>", Dom.Html);
    }

    [Fact]
    public void Children_nest_two_levels()
    {
        App.Mount(new Lambda(() => Div(Routes(() => P("404"),
            Route("/a", () => Section(Id("a"), Routes()), children:
            [
                Route("/b", () => Section(Id("b"), Routes(() => P("b 404"))), children:
                [
                    Route("/", () => P("B home")),
                    Route("/c/{id}", p => P("C " + p.Get("id"))),
                ]),
            ])))), "#app");

        router.Navigate("/a/b");
        Assert.Contains("<p>B home</p>", Dom.Html);
        router.Navigate("/a/b/c/7");
        Assert.Contains("<p>C 7</p>", Dom.Html);
        router.Navigate("/a/b/x");
        Assert.Contains("<p>b 404</p>", Dom.Html);
    }

    [Fact]
    public void A_layouts_own_Routes_keeps_working_beside_declared_children()
    {
        App.Mount(new Lambda(() => Div(Routes(
            Route("/docs/*", () => Section(Routes(Route("/", () => P("Docs")), Route("/edit", () => P("Edit")))))))), "#app");

        router.Navigate("/docs/edit");

        Assert.Contains("<p>Edit</p>", Dom.Html);
    }

    [Fact]
    public void Children_know_their_parent()
    {
        var child = Route("/b", () => P("B"));
        var parent = Route("/a", () => Div(Routes()), children: [child]);

        Assert.Same(parent, child.Parent);
        Assert.Null(parent.Parent);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
