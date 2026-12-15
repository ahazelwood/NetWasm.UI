using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A route's parent, which <see cref="Router.PathFor"/> follows: declared with <c>children:</c>, or learned when a
/// layout's own Routes shows it. A route can't be declared in two places.
/// </summary>
public class RouterParentTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterParentTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void A_route_declared_under_parents_in_two_places_throws()
    {
        var profile = Route("/profile", () => P("Profile"), name: "pt-profile");
        _ = Route("/settings", () => Section(Routes()), children: [profile]);

        var error = Assert.Throws<ArgumentException>(() => Route("/admin", () => Section(Routes()), children: [profile]));

        Assert.Equal("children", error.ParamName);
        Assert.Contains("'/profile' is already declared under '/settings/*'", error.Message);
        Assert.Contains("declared under '/admin/*'", error.Message);
        Assert.Equal("/settings/profile", router.PathFor("pt-profile"));   // the first parent stays
    }

    [Fact]
    public void A_parent_built_again_around_shared_children_takes_them_over()
    {
        Route[] shared = [Route("/", () => P("Overview")), Route("/profile", () => P("Profile"), name: "pt-shared")];
        var first = Route("/settings", () => Section(Routes()), children: shared);

        var again = Route("/settings", () => Section(Routes()), children: shared);   // a page rebuilding its table

        Assert.Same(again, shared[1].Parent);
        Assert.NotSame(first, shared[1].Parent);
        Assert.Equal("/settings/profile", router.PathFor("pt-shared"));
    }

    [Fact]
    public void A_page_that_rebuilds_its_table_around_shared_children_keeps_showing_them()
    {
        Route[] shared = [Route("/", () => P("Overview")), Route("/profile", () => P("Profile"))];
        var orgBuilds = 0;
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Route("/org/{org}/*", p =>
        {
            orgBuilds++;
            return Section(H2("Org " + p.Get("org")), Routes(Route("/settings", () => Div(Routes()), children: shared)));
        })))), "#app");

        router.Navigate("/org/a/settings/profile");
        router.Navigate("/org/b/settings/profile");                       // the org page and its table are built again

        Assert.Equal(2, orgBuilds);
        Assert.Contains("<h2>Org b</h2>", Dom.Html);
        Assert.Contains("<p>Profile</p>", Dom.Html);
    }

    [Fact]
    public void A_route_listed_twice_under_one_parent_is_fine()
    {
        var profile = Route("/profile", () => P("Profile"), name: "pt-twice");

        var settings = Route("/settings", () => Section(Routes()), children: [profile, profile]);

        Assert.Same(settings, profile.Parent);
        Assert.Equal("/settings/profile", router.PathFor("pt-twice"));
    }

    [Fact]
    public void A_declared_parent_replaces_one_learned_from_a_layouts_own_Routes()
    {
        var keys = Route("/keys", () => P("Keys"), name: "pt-keys");
        App.Mount(new Lambda(() => Div(Routes(Route("/old/*", () => Section(Routes(keys)))))), "#app");
        router.Navigate("/old/keys");
        Assert.Equal("/old/keys", router.PathFor("pt-keys"));            // learned from the layout

        var account = Route("/account", () => Section(Routes()), children: [keys]);

        Assert.Same(account, keys.Parent);
        Assert.Equal("/account/keys", router.PathFor("pt-keys"));
    }

    [Fact]
    public void A_layouts_own_Routes_never_replaces_a_declared_parent()
    {
        var keys = Route("/keys", () => P("Keys"), name: "pt-declared");
        var account = Route("/account", () => Section(Routes()), children: [keys]);
        App.Mount(new Lambda(() => Div(Routes(account, Route("/other/*", () => Section(Routes(keys)))))), "#app");

        router.Navigate("/other/keys");                                   // shown by another layout's own Routes

        Assert.Contains("<p>Keys</p>", Dom.Html);
        Assert.Same(account, keys.Parent);
        Assert.Equal("/account/keys", router.PathFor("pt-declared"));
    }

    [Fact]
    public void The_first_layout_to_show_a_route_is_its_learned_parent()
    {
        var keys = Route("/keys", () => P("Keys"), name: "pt-learned");
        App.Mount(new Lambda(() => Div(Routes(
            Route("/a/*", () => Section(Routes(keys))),
            Route("/b/*", () => Section(Routes(keys)))))), "#app");

        router.Navigate("/a/keys");
        router.Navigate("/b/keys");

        Assert.Contains("<p>Keys</p>", Dom.Html);
        Assert.Equal("/a/keys", router.PathFor("pt-learned"));
    }
}
