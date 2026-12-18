using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// A route's parents, which <see cref="Router.PathFor"/> follows: declared with <c>children:</c>, or the layout whose
/// own Routes shows it. A <c>children:</c> array can be shared; only a name that then leads to two paths throws, and
/// only from PathFor.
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

    private void Mount(params Route[] table) => App.Mount(new Lambda(() => Div(Routes(table))), "#app");

    [Fact]
    public void A_children_array_shared_by_two_parents_matches_under_each()
    {
        Route[] tabs = [Route("/", () => P("Overview")), Route("/activity", () => P("Activity"))];

        Mount(
            Route("/users/{id}", p => Section(H2("User " + p.Get("id")), Routes()), children: tabs),
            Route("/teams/{id}", p => Section(H2("Team " + p.Get("id")), Routes()), children: tabs));

        router.Navigate("/users/1/activity");
        Assert.Contains("<h2>User 1</h2>", Dom.Html);
        Assert.Contains("<p>Activity</p>", Dom.Html);

        router.Navigate("/teams/2/activity");
        Assert.Contains("<h2>Team 2</h2>", Dom.Html);
        Assert.Contains("<p>Activity</p>", Dom.Html);
    }

    [Fact]
    public void A_name_in_shared_children_throws_only_from_its_PathFor()
    {
        Route[] tabs = [Route("/", () => P("Overview")), Route("/activity", () => P("Activity"), name: "pt-activity")];
        Mount(
            Route("/", () => H1("Home"), name: "pt-home"),
            Route("/users/{id}", () => Section(Routes()), children: tabs),
            Route("/teams/{id}", () => Section(Routes()), children: tabs));

        var error = Assert.Throws<InvalidOperationException>(() => router.PathFor("pt-activity", ("id", "1")));

        Assert.Contains("'/users/{id}/*' > '/activity'", error.Message);
        Assert.Contains("'/teams/{id}/*' > '/activity'", error.Message);
        Assert.True(router.HasRoute("pt-activity"));
        Assert.Equal("/", router.PathFor("pt-home"));                     // other names are unaffected
    }

    [Fact]
    public void A_route_shared_one_level_up_is_ambiguous_too()
    {
        // /x has one declared parent pattern in both places (/x/*), but its full paths differ: /a/x/p and /b/x/p.
        var x = Route("/x", () => Section(Routes()), children: [Route("/p", () => P("P"), name: "pt-deep")]);
        Mount(
            Route("/a", () => Section(Routes()), children: [x]),
            Route("/b", () => Section(Routes()), children: [x]));

        var error = Assert.Throws<InvalidOperationException>(() => router.PathFor("pt-deep"));

        Assert.Contains("'/a/*' > '/x/*' > '/p'", error.Message);
        Assert.Contains("'/b/*' > '/x/*' > '/p'", error.Message);

        router.Navigate("/b/x/p");                                         // matching works under both
        Assert.Contains("<p>P</p>", Dom.Html);
    }

    [Fact]
    public void A_page_that_rebuilds_its_table_around_shared_children_keeps_one_path()
    {
        Route[] shared = [Route("/", () => P("Overview")), Route("/profile", () => P("Profile"), name: "pt-shared")];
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
        Assert.Equal("/org/c/settings/profile", router.PathFor("pt-shared", ("org", "c")));
    }

    [Fact]
    public void A_route_listed_twice_under_one_parent_is_fine()
    {
        var profile = Route("/profile", () => P("Profile"), name: "pt-twice");

        Mount(Route("/settings", () => Section(Routes()), children: [profile, profile]));

        Assert.Equal("/settings/profile", router.PathFor("pt-twice"));
    }

    [Fact]
    public void A_declared_route_also_shown_by_another_layout_has_two_paths_while_that_layout_is_shown()
    {
        var keys = Route("/keys", () => P("Keys"), name: "pt-declared");
        Mount(
            Route("/", () => H1("Home")),
            Route("/account", () => Section(Routes()), children: [keys]),
            Route("/other/*", () => Section(Routes(keys))));
        Assert.Equal("/account/keys", router.PathFor("pt-declared"));

        router.Navigate("/other/keys");                                   // shown by another layout's own Routes
        Assert.Contains("<p>Keys</p>", Dom.Html);
        Assert.Throws<InvalidOperationException>(() => router.PathFor("pt-declared"));

        router.Navigate("/");
        Assert.Equal("/account/keys", router.PathFor("pt-declared"));
    }

    [Fact]
    public void The_layout_shown_now_gives_a_route_its_parent()
    {
        var keys = Route("/keys", () => P("Keys"), name: "pt-learned");
        Mount(
            Route("/a/*", () => Section(Routes(keys))),
            Route("/b/*", () => Section(Routes(keys))));

        router.Navigate("/a/keys");
        Assert.Equal("/a/keys", router.PathFor("pt-learned"));

        router.Navigate("/b/keys");
        Assert.Contains("<p>Keys</p>", Dom.Html);
        Assert.Equal("/b/keys", router.PathFor("pt-learned"));
    }

    [Fact]
    public void Routes_in_a_page_that_is_not_a_prefix_take_no_parent()
    {
        // A non-prefix route's page matches its nested Routes against the same path, so the route adds no pattern.
        Mount(Route("/", () => Section(Routes(Route("/", () => P("Inner")), Route("/help", () => P("Help"), name: "pt-same-path")))));

        Assert.Equal("/help", router.PathFor("pt-same-path"));
    }
}
