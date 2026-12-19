using System.Threading.Tasks;
using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Router.Reload, Route.ReloadOnSameLink, and Link/NavLink with reload, also in templates.</summary>
public class RouterReloadTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private int layoutBuilds;
    private int pageBuilds;
    private int leaves;
    private bool watchLeaves;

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
            Route("/alerts", Alerts, title: "Alerts").ReloadOnSameLink(),
            Route("/todos", () => { pageBuilds++; return H1("Todos " + pageBuilds); }),
            Route("/settings/*", Settings, title: "Settings")));

    private Node Alerts()
    {
        pageBuilds++;
        if (watchLeaves)
        {
            // Only where asked: a leave guard sends every navigation through the guard pipeline.
            router.BeforeLeave(_ => { leaves++; return Allow(true); });
        }

        return H1("Alerts " + pageBuilds);
    }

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
        router.BeforeNavigate(nav =>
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
                router.BeforeLeave(_ => { asked.Add("layout"); return Allow(true); });
                return Section(Routes(Route("/profile", () =>
                {
                    router.BeforeLeave(nav => { asked.Add("profile " + nav.Kind); return Allow(true); });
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
        router.Navigate("/todos");                  // no ReloadOnSameLink: nothing happens
        Assert.Contains("Todos 3", Dom.Html);
    }

    [Fact]
    public void Same_link_reload_also_works_with_guards()
    {
        App.Mount(new Lambda(Shell), "#app");
        var kinds = new List<NavigationKind>();
        router.BeforeNavigate(nav => { kinds.Add(nav.Kind); return Allow(true); });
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

    [Fact]
    public void Routes_declared_positionally_as_in_0_22_still_work_and_ReloadOnSameLink_chains_on_them()
    {
        // Name, title, meta and children by position, as the shipped signature takes them.
        var child = new Route("/inner", _ => P("Inner " + ++pageBuilds), "inner", "Inner", null, null).ReloadOnSameLink();
        App.Mount(new Lambda(() => Div(Routes(
            Route("/", () => H1("Home")),
            Route("/outer", () => Section(Routes()), "outer", "Outer", "meta", new[] { child })))), "#app");

        router.Navigate("/outer/inner");
        Assert.Contains("<p>Inner 1</p>", Dom.Html);
        Assert.Equal("meta", router.Match.Value[0].Route.Meta);
        Assert.False(router.Match.Value[0].Route.ReloadsOnSameLink);
        Assert.True(child.ReloadsOnSameLink);

        router.Navigate("/outer/inner");                   // the deepest route reloads on a link to itself
        Assert.Contains("<p>Inner 2</p>", Dom.Html);
    }

    [Fact]
    public void The_route_signatures_shipped_in_0_22_are_still_there_unchanged()
    {
        // Code compiled against 0.22.0 binds to these exact signatures; a new parameter, even an optional one,
        // would make it fail with MissingMethodException.
        Type[] full = [typeof(string), typeof(Func<RouteParams, Node>), typeof(string), typeof(string), typeof(object), typeof(IReadOnlyList<Route>)];
        Assert.NotNull(typeof(Route).GetConstructor(full));
        Assert.Equal(typeof(Route), typeof(Html).GetMethod(nameof(Html.Route), full)!.ReturnType);
        full[1] = typeof(Func<Node>);
        Assert.Equal(typeof(Route), typeof(Html).GetMethod(nameof(Html.Route), full)!.ReturnType);

        var shortCtor = typeof(Route).GetConstructor([typeof(string), typeof(Func<RouteParams, Node>)]);
        Assert.NotNull(shortCtor);
        Assert.Equal(6, typeof(Route).GetConstructors().Max(c => c.GetParameters().Length));
    }

    [Fact]
    public void A_guard_that_redirects_a_link_back_to_From_on_a_same_link_route_leaves_the_page_alone()
    {
        watchLeaves = true;
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/alerts");
        var kinds = new List<NavigationKind>();
        router.BeforeNavigate(nav =>
        {
            kinds.Add(nav.Kind);
            if (nav.Kind == NavigationKind.Push && nav.To == "/todos")
            {
                nav.Redirect(nav.From);                     // "stay here"
            }

            return Allow(true);
        });

        router.Navigate("/todos");

        Assert.Equal("/alerts", history.Path);
        Assert.Contains("Alerts 1", Dom.Html);              // not rebuilt
        Assert.Equal(1, leaves);                            // its leave guard ran for /todos only, not for a reload
        Assert.Equal([NavigationKind.Push], kinds);         // no reload was started
    }

    [Fact]
    public void A_guard_that_redirects_a_reload_back_to_From_ends_the_reload()
    {
        watchLeaves = true;
        App.Mount(new Lambda(Shell), "#app");
        router.Navigate("/alerts");
        var asked = 0;
        router.BeforeNavigate(nav =>
        {
            // Bounded so the test fails instead of overflowing the stack if each redirect starts a new reload.
            if (nav.Kind == NavigationKind.Reload && ++asked < 50)
            {
                nav.Redirect(nav.From);
            }

            return Allow(true);
        });

        router.Reload();
        router.Navigate("/alerts");                         // a same-link reload, with the same guard

        Assert.Equal(2, asked);                             // once per reload, not again for its redirect
        Assert.Contains("Alerts 1", Dom.Html);
        Assert.Equal(2, leaves);                            // asked once per reload, before the guard redirected it
        Assert.Equal("/alerts", history.Path);
    }

    private sealed class Lambda : Component
    {
        private readonly Func<Node> build;
        public Lambda(Func<Node> build) => this.build = build;
        protected override Node Build() => build();
    }
}
