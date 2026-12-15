using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Routes() without routes where the outer outlet shows no route.</summary>
public class RouterChildrenEdgeTests : RendererTest
{
    public RouterChildrenEdgeTests()
    {
        Router.Install(new MemoryHistory("/nowhere"));
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void Routes_without_routes_in_a_not_found_page_throws()
    {
        // The outer outlet shows its not-found page, so there's no current route whose children it could render.
        var ex = Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(Routes(
            () => Div(Routes()),
            Route("/settings", () => Section(Routes()), children: [Route("/", () => P("Overview"))])))), "#app"));

        Assert.Contains("route declared with children", ex.Message);
    }
}
