using NetWasm.UI.Generator;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Reload with outlets that are gone, links with reload outside the usual path, and reload="…" in templates.</summary>
public class RouterReloadEdgeTests : RendererTest
{
    private readonly MemoryHistory history = new("/");
    private readonly Router router;
    private int homeBuilds;
    private int sideBuilds;
    private int layoutBuilds;
    private int notFoundBuilds;

    public RouterReloadEdgeTests()
    {
        router = Router.Install(history);
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void Reload_skips_a_side_by_side_outlet_that_is_gone()
    {
        var side = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(
            new Show(() => side.Value, () => El("aside", Routes(Route("/", () => { sideBuilds++; return P("Help"); })))),
            Main(Routes(Route("/", () => { homeBuilds++; return H1("Home"); }))))), "#app");
        side.Value = false;

        router.Reload();

        Assert.Equal(2, homeBuilds);
        Assert.Equal(1, sideBuilds);
        Assert.DoesNotContain("Help", Dom.Html);
    }

    [Fact]
    public void Reload_rebuilds_a_layout_whose_inner_outlet_is_gone()
    {
        var inner = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(Routes(Route("/*", () =>
        {
            layoutBuilds++;
            return Section(new Show(() => inner.Value, () => Div(Routes(Route("/", () => P("Inner"))))));
        })))), "#app");
        inner.Value = false;                               // the layout now shows no inner outlet

        router.Reload();

        Assert.Equal(2, layoutBuilds);                     // so the layout is the deepest page
    }

    [Fact]
    public void Same_link_on_a_not_found_page_does_nothing()
    {
        _ = Route("/never", () => H1("Never"), sameLink: SameLink.Reload);   // a same-link handler exists
        var lost = new MemoryHistory("/nowhere");
        var onLost = Router.Install(lost);
        App.Mount(new Lambda(() => Div(Routes(
            () => { notFoundBuilds++; return P("404"); },
            Route("/", () => H1("Home"))))), "#app");
        Assert.Contains("<p>404</p>", Dom.Html);

        onLost.Navigate("/nowhere");

        Assert.Equal(1, notFoundBuilds);
        Assert.Equal(0, lost.ScrollsToTop);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Same_link_in_an_app_without_reload_routes_does_nothing(bool withGuard)
    {
        var saved = Router.SameLinkNavigated;
        Router.SameLinkNavigated = null;                   // as in an app that never declares sameLink: Reload
        try
        {
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => { homeBuilds++; return H1("Home"); })))), "#app");
            if (withGuard)
            {
                router.BeforeNavigate(_ => new System.Threading.Tasks.ValueTask<bool>(true));
            }

            router.Navigate("/");

            Assert.Equal(1, homeBuilds);
            Assert.Equal("/", history.Path);
        }
        finally
        {
            Router.SameLinkNavigated = saved;
        }
    }

    [Fact]
    public void Generator_passes_reload_true_as_is()
    {
        var result = TemplateCompiler.Compile("C:\\p\\Links.nwui", "<nav><Link href=\"/a\" reload=\"true\">A</Link></nav>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("Link(\"/a\", true", result.Source);
    }

    [Fact]
    public void A_reload_link_built_before_a_router_is_installed_keeps_its_href()
    {
        Router.Reset();

        var link = Link("/docs", reload: true, "Docs");

        Router.Install(history);
        App.Mount(new Lambda(() => Div(link)), "#app");
        Assert.Contains("href=\"/docs\"", Dom.Html);
    }

    [Fact]
    public void A_reload_link_leaves_modified_and_middle_clicks_to_the_browser()
    {
        App.Mount(new Lambda(() => Div(
            Link("/", reload: true, "Home"),
            Routes(Route("/", () => { homeBuilds++; return H1("Home"); })))), "#app");
        var a = Dom.Query("a", _ => true)!;

        Fire(a, new DomEvent("click", modifiers: EventModifiers.Ctrl));
        Fire(a, new DomEvent("click", button: 1));

        Assert.Equal(1, homeBuilds);                       // no reload: a new tab is the browser's job

        Fire(a, new DomEvent("click"));

        Assert.Equal(2, homeBuilds);
    }

    [Theory]
    [InlineData("t@Again")]
    [InlineData("@Again@Again")]
    public void Generator_rejects_a_reload_that_mixes_text_and_code(string value)
    {
        var result = TemplateCompiler.Compile(
            "C:\\p\\Links.nwui",
            $"<nav><Link href=\"/a\" reload=\"{value}\">A</Link></nav>\n@code {{ bool Again => true; }}",
            "App",
            "C:\\p\\");

        Assert.Contains("'reload' must be true, false or a C# expression", result.Diagnostic!.Message);
    }
}
