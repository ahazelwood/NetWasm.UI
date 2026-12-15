using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route names in an app that names no route, in separate server renders, and a null value passed to PathFor.</summary>
public class RouterNamesEdgeTests : RendererTest
{
    private readonly Router router;

    public RouterNamesEdgeTests()
    {
        router = Router.Install(new MemoryHistory("/"));
    }

    public override void Dispose()
    {
        Router.Reset();
        base.Dispose();
    }

    [Fact]
    public void An_app_that_names_no_route_has_none_to_find()
    {
        // Outside a server render the names live as long as the standalone state, and other tests have named routes
        // already: empty them for this test, as in an app that never names one, and put them back afterwards.
        var state = RenderState.Current;
        var saved = state.RouteNames;
        state.RouteNames = null;
        try
        {
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"))))), "#app");

            Assert.False(router.HasRoute("home"));
            var ex = Assert.Throws<InvalidOperationException>(() => router.PathFor("home"));
            Assert.Contains("No route is named 'home'", ex.Message);
        }
        finally
        {
            state.RouteNames = saved;
        }
    }

    [Fact]
    public void Each_server_render_keeps_its_own_route_names()
    {
        // Concurrent server renders build their own tables: a name from one must not reach another's PathFor.
        Route? inA = null, inB = null, foundInA = null;
        var a = new RenderState();
        var b = new RenderState();

        InRender(a, () => inA = Route("/a/{id}", p => H1("A"), name: "per-render"));
        InRender(b, () => inB = Route("/b/{id}", p => H1("B"), name: "per-render"));
        InRender(a, () => foundInA = RouteNames.Find("per-render"));

        Assert.Same(inA, foundInA);
        InRender(b, () => Assert.Same(inB, RouteNames.Find("per-render")));
        InRender(new RenderState(), () => Assert.Null(RouteNames.Find("per-render")));
        Assert.NotSame(inA, RouteNames.Find("per-render"));
    }

    private static void InRender(RenderState state, Action action)
    {
        var previous = RenderState.Enter(state);
        try
        {
            action();
        }
        finally
        {
            RenderState.Exit(previous);
        }
    }

    [Fact]
    public void A_null_value_is_rejected_like_an_empty_one()
    {
        _ = Route("/users/{id}", p => H1("User " + p.Get("id")), name: "edge-user");

        Assert.Throws<ArgumentException>(() => router.PathFor("edge-user", ("id", null!)));
        Assert.Throws<ArgumentException>(() => router.PathFor("edge-user", ("id", "")));
        Assert.Equal("/users/7", router.PathFor("edge-user", ("id", "7")));
    }
}
