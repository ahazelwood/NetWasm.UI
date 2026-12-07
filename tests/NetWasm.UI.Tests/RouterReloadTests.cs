using System.Threading.Tasks;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Router.Reload, SameLink, Link/NavLink with reload, titles, Router.Match and BeforeUnload.</summary>
public class RouterReloadTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private int layoutBuilds;
    private int pageBuilds;

    public RouterReloadTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    private static ValueTask<bool> Allow(bool allowed) => new(allowed);

    private Node Shell() =>
        Div(Routes(
            () => P("404"),
            Route("/", () => H1("Home"), title: "Home"),
            Route("/alerts", () => { pageBuilds++; return H1("Alerts " + pageBuilds); }, title: "Alerts", sameLink: SameLink.Reload),
            Route("/todos", () => { pageBuilds++; return H1("Todos " + pageBuilds); }),
            Route("/settings/*", Settings, title: "Settings")));

    private Node Settings()
    {
        layoutBuilds++;
        return Section(Routes(
            Route("/", () => P("Overview")),
            Route("/profile", () => { pageBuilds++; return P("Profile " + pageBuilds); }, title: "Profile"),
            Route("/security", () => P("Security"))));
    }

    [Fact]
    public void Reload_rebuilds_the_deepest_page_and_keeps_the_layout()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/settings/profile");
        Assert.Contains("Profile 1", Dom.Html);

        router.Reload();

        Assert.Contains("Profile 2", Dom.Html);
        Assert.Equal(1, layoutBuilds);
        Assert.Equal("/settings/profile", history.Path);
        Assert.Equal(1, ((IBrowserHistory)history).Position);   // no history entry
    }

    [Fact]
    public void Reload_all_rebuilds_from_the_outermost_routes()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/settings/profile");

        router.Reload(RouteLevel.All);

        Assert.Equal(2, layoutBuilds);
        Assert.Contains("Profile 2", Dom.Html);
    }

    [Fact]
    public void Reload_scrolls_to_the_top_unless_the_path_has_a_fragment()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        router.Reload();
        Assert.Equal(1, history.ScrollsToTop);

        router.Navigate("/todos#notes");
        router.Reload();
        Assert.Equal(1, history.ScrollsToTop);
        Assert.Contains("Todos 3", Dom.Html);
    }

    [Fact]
    public void Reload_goes_through_the_guards()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/todos");
        var seen = new List<string>();
        var refuse = true;
        router.BeforeNavigate((nav, _) =>
        {
            seen.Add($"{nav.Kind} {nav.From} -> {nav.To}");
            return Allow(!refuse);
        });

        router.Reload();
        Assert.Contains("Todos 1", Dom.Html);

        refuse = false;
        router.Reload();
        Assert.Contains("Todos 2", Dom.Html);
        Assert.Equal(["Reload /todos -> /todos", "Reload /todos -> /todos"], seen);
    }

    [Fact]
    public void Reload_runs_the_leave_guards_of_the_pages_it_rebuilds_only()
    {
        var asked = new List<string>();
        App.Mount(new Lambda(() => Div(Routes(
            Route("/settings/*", () =>
            {
                router.BeforeLeave((_, _) => { asked.Add("layout"); return Allow(true); });
                return Section(Routes(Route("/profile", () =>
                {
                    router.BeforeLeave((nav, _) => { asked.Add("profile " + nav.Kind); return Allow(true); });
                    return P("Profile");
                })));
            })))), "#app");
        router.Navigate("/settings/profile");

        router.Reload();
        Assert.Equal(["profile Reload"], asked);

        asked.Clear();
        router.Reload(RouteLevel.All);
        Assert.Equal(["profile Reload", "layout"], asked);
    }

    [Fact]
    public void Same_link_reload_route_rebuilds_on_a_navigation_to_the_current_path()
    {
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/alerts");
        router.Navigate("/alerts");
        Assert.Contains("Alerts 2", Dom.Html);

        router.Navigate("/todos");
        router.Navigate("/todos");                  // SameLink.Ignore: nothing happens
        Assert.Contains("Todos 3", Dom.Html);
    }

    [Fact]
    public void Same_link_reload_also_works_with_guards()
    {
        App.Mount(new Lambda(Shell), "#app");
        var kinds = new List<NavigationKind>();
        router.BeforeNavigate((nav, _) => { kinds.Add(nav.Kind); return Allow(true); });
        router.Navigate("/alerts");

        router.Navigate("/alerts");

        Assert.Contains("Alerts 2", Dom.Html);
        Assert.Equal([NavigationKind.Push, NavigationKind.Reload], kinds);
    }

    [Fact]
    public void Link_with_reload_rebuilds_the_page_it_points_at_and_navigates_from_elsewhere()
    {
        App.Mount(new Lambda(() => Div(Link("/todos", true, Id("again"), "Todos"), NavLink("/todos", "on", true, Id("nav"), "Todos"), Shell())), "#app");

        Fire(Dom.Query("a", a => a.Attributes.GetValueOrDefault("id") == "again")!, new DomEvent("click"));
        Assert.Equal("/todos", history.Path);
        Assert.Contains("Todos 1", Dom.Html);

        Fire(Dom.Query("a", a => a.Attributes.GetValueOrDefault("id") == "again")!, new DomEvent("click"));
        Assert.Contains("Todos 2", Dom.Html);

        var nav = Dom.Query("a", a => a.Attributes.GetValueOrDefault("id") == "nav")!;
        Assert.Equal("on", nav.Attributes.GetValueOrDefault("class"));
        Fire(nav, new DomEvent("click"));
        Assert.Contains("Todos 3", Dom.Html);
        Assert.Equal(1, ((IBrowserHistory)history).Position);
    }

    [Fact]
    public void Link_without_reload_is_a_plain_link()
    {
        App.Mount(new Lambda(() => Div(Link("/todos", false, "Todos"), Shell())), "#app");
        router.Navigate("/todos");

        Fire(Dom.Query("a")!, new DomEvent("click"));

        Assert.Contains("Todos 1", Dom.Html);
    }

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
    public void Match_lists_the_shown_routes_outermost_first_and_follows_navigation()
    {
        App.Mount(new Lambda(Shell), "#app");
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(string.Join(" | ", router.Match.Value.Select(m => m.Route.Pattern.Pattern + " " + m.Params.Count))));

        router.Navigate("/settings/profile");
        router.Navigate("/settings/profile?x=1");    // query only: no change
        router.Navigate("/nope");

        Assert.Equal(["/ 0", "/settings/* 0 | /profile 0", ""], seen.Distinct());
        Assert.Empty(router.Match.Value);
    }

    [Fact]
    public void Match_carries_meta()
    {
        var access = new object();
        App.Mount(new Lambda(() => Div(Routes(Route("/admin", () => P("Admin"), meta: access)))), "#app");
        router.Navigate("/admin");

        Assert.Same(access, Assert.Single(router.Match.Value).Route.Meta);
    }

    [Fact]
    public void BeforeUnload_follows_its_condition_and_goes_with_the_component()
    {
        var dirty = new Signal<bool>(false);
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(new Show(() => show.Value, () => new Lambda(() =>
        {
            router.BeforeUnload(() => dirty.Value);
            return P("form");
        }).Render()))), "#app");
        var other = router.BeforeUnload(() => true);
        Assert.True(history.UnloadWarning);

        other.Dispose();
        Assert.False(history.UnloadWarning);

        dirty.Value = true;
        Assert.True(history.UnloadWarning);

        show.Value = false;
        Assert.False(history.UnloadWarning);
    }

    [Fact]
    public void Generator_passes_reload_to_Link_and_NavLink()
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\Links.nwui",
            "<nav><Link href=\"/a\" reload>A</Link><NavLink href=\"/b\" reload=\"@Again\">B</NavLink><Link href=\"/c\" reload=\"false\">C</Link></nav>\n@code { bool Again => true; }",
            "App",
            "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("Link(\"/a\", true", result.Source);
        Assert.Contains("NavLink(\"/b\", \"active\", ", result.Source);
        Assert.Contains("Again", result.Source);
        Assert.Contains("Link(\"/c\", false", result.Source);
    }

    [Fact]
    public void Generator_rejects_a_reload_that_is_not_a_bool()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Links.nwui", "<nav><Link href=\"/a\" reload=\"yes\">A</Link></nav>", "App", "C:\\p\\");

        Assert.Contains("'reload' must be true, false or a C# expression", result.Diagnostic!.Message);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
