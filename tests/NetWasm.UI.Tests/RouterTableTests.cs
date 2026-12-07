using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Declared children, route names (PathFor, HasRoute), reactive route tables and NavigationRequest.ToMatch.</summary>
public class RouterTableTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;

    public RouterTableTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private sealed record Access(string Role);

    private int layoutBuilds;

    private Node SettingsLayout()
    {
        layoutBuilds++;
        return Section(Routes(() => P("No such setting")));
    }

    private Route[] Table() =>
    [
        Route("/", () => H1("Home"), name: "t-home"),
        Route("/users/{id}", p => H1("User " + p.Get("id")), name: "t-user"),
        Route("/files/{*path}", p => H1("File " + p.Get("path")), name: "t-file"),
        Route("/org/{org}/*", OrgLayout, name: "t-org", children:
        [
            Route("/", () => P("Org home")),
            Route("/repos/{repo}", p => P("Repo " + p.Get("repo")), name: "t-repo", meta: new Access("member")),
        ]),
        Route("/settings/*", SettingsLayout, children:
        [
            Route("/", () => P("Overview")),
            Route("/profile", () => P("Profile"), name: "t-profile"),
            Route("/billing", () => P("Billing"), name: "t-billing", meta: new Access("owner")),
        ]),
    ];

    private static Node OrgLayout() => Section(Routes());

    [Fact]
    public void Declared_children_render_with_Routes_and_keep_the_layout()
    {
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Table()))), "#app");

        router.Navigate("/settings");
        Assert.Contains("<p>Overview</p>", Dom.Html);
        router.Navigate("/settings/profile");
        Assert.Contains("<p>Profile</p>", Dom.Html);
        router.Navigate("/settings/nope");
        Assert.Contains("<p>No such setting</p>", Dom.Html);
        Assert.Equal(1, layoutBuilds);

        router.Navigate("/org/acme/repos/ui");
        Assert.Contains("<p>Repo ui</p>", Dom.Html);
    }

    [Fact]
    public void Routes_without_routes_outside_a_route_with_children_throws()
    {
        Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(Routes())), "#app"));
    }

    [Fact]
    public void A_route_with_children_is_a_prefix_without_the_star()
    {
        App.Mount(new Lambda(() => Div(Routes(() => P("404"),
            Route("/", () => H1("Home")),
            Route("/account", () => Section(Routes()), name: "t-account", children:
            [
                Route("/", () => P("Account")),
                Route("/keys", () => P("Keys"), name: "t-keys"),
            ])))), "#app");

        router.Navigate("/account");
        Assert.Contains("<p>Account</p>", Dom.Html);
        router.Navigate("/account/keys");
        Assert.Contains("<p>Keys</p>", Dom.Html);
        Assert.Equal("/account/keys", router.PathFor("t-keys"));
        Assert.Equal("/account", router.PathFor("t-account"));
    }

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

    [Fact]
    public void A_route_in_a_layouts_own_Routes_learns_its_parent_when_the_layout_is_shown()
    {
        var inner = Route("/edit", () => P("Edit"), name: "t-own-edit");
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/docs/*", () => Section(Routes(Route("/", () => P("Docs")), inner)))))), "#app");

        var warnings = new List<string>();
        DevWarnings.Handler = warnings.Add;
        try
        {
            Assert.Equal("/edit", router.PathFor("t-own-edit"));          // not known yet: taken as top-level
            Assert.Single(warnings);                                     // debug builds say so
            Assert.Contains("children:", warnings[0]);

            router.Navigate("/docs");
            Assert.Equal("/docs/edit", router.PathFor("t-own-edit"));
            Assert.Single(warnings);
        }
        finally
        {
            DevWarnings.Handler = null;
        }
    }

    [Fact]
    public void A_reactive_table_follows_permissions_and_keeps_pages_that_stay()
    {
        var isAdmin = new Signal<bool>(false);
        var home = Route("/", () => H1("Home"));
        var admin = Route("/admin", () => H1("Admin"), name: "t-admin");
        var guardRuns = 0;
        router.BeforeNavigate(_ => { guardRuns++; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(() => Div(Routes(
            () => isAdmin.Value ? new[] { home, admin } : new[] { home },
            () => P("404")))), "#app");

        router.Navigate("/admin");               // before the permission arrives
        Assert.Contains("<p>404</p>", Dom.Html);

        isAdmin.Value = true;
        Assert.Contains("<h1>Admin</h1>", Dom.Html);
        var page = Dom.Query("h1");

        isAdmin.Value = true;
        Assert.Same(page, Dom.Query("h1"));

        isAdmin.Value = false;
        Assert.Contains("<p>404</p>", Dom.Html);
        Assert.Equal(1, guardRuns);              // only the Navigate; table changes aren't navigations
    }

    [Fact]
    public void Reactive_children_and_HasRoute()
    {
        var isOwner = new Signal<bool>(false);
        var profile = Route("/profile", () => P("Profile"), name: "t-rc-profile");
        var billing = Route("/billing", () => P("Billing"), name: "t-rc-billing");
        var settings = Route("/settings/*", () => Section(Routes(() => P("No such setting"))), name: "t-rc-settings",
            children: () => isOwner.Value ? new[] { profile, billing } : new[] { profile });
        App.Mount(new Lambda(() => Div(
            Text(() => router.HasRoute("t-rc-billing") ? "billing" : "-"),
            Routes(Route("/", () => H1("Home")), settings))), "#app");

        Assert.False(router.HasRoute("t-rc-billing"));
        Assert.Contains("-", Dom.Html);

        router.Navigate("/settings/billing");
        Assert.Contains("<p>No such setting</p>", Dom.Html);

        isOwner.Value = true;
        Assert.Contains("<p>Billing</p>", Dom.Html);
        Assert.Contains("billing", Dom.Html);
        Assert.Equal("/settings/billing", router.PathFor("t-rc-billing"));
        Assert.True(router.HasRoute("t-rc-profile"));
        Assert.False(router.HasRoute("t-rc-nope"));
    }

    [Fact]
    public void A_guard_reads_the_targets_meta_before_the_page_is_built()
    {
        var role = "member";
        router.BeforeNavigate(nav =>
        {
            foreach (var m in nav.ToMatch)
            {
                if (m.Route.Meta is Access access && access.Role != role)
                {
                    nav.Redirect("/");
                }
            }

            return new ValueTask<bool>(true);
        });
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Table()))), "#app");

        router.Navigate("/org/acme/repos/ui");
        Assert.Contains("<p>Repo ui</p>", Dom.Html);

        router.Navigate("/settings/billing");      // the settings layout hasn't been built: its children are declared
        Assert.Equal("/", router.Path.Value);
        Assert.Contains("<h1>Home</h1>", Dom.Html);

        role = "owner";
        router.Navigate("/settings/billing");
        Assert.Contains("<p>Billing</p>", Dom.Html);
    }

    [Fact]
    public void ToMatch_lists_the_matched_chain()
    {
        IReadOnlyList<RouteMatch>? seen = null;
        router.BeforeNavigate(nav => { seen = nav.ToMatch; return new ValueTask<bool>(true); });
        App.Mount(new Lambda(() => Div(Routes(() => P("404"), Table()))), "#app");

        router.Navigate("/org/acme/repos/ui?tab=1");

        Assert.Equal(["/org/{org}/*", "/repos/{repo}"], seen!.Select(m => m.Route.Pattern.Pattern));
        Assert.Equal("acme", seen![0].Params.Get("org"));
        Assert.Equal("ui", seen![1].Params.Get("repo"));

        router.Navigate("/nowhere");
        Assert.Empty(seen!);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
