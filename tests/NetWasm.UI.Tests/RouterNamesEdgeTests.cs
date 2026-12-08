using System.Reflection;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route names in an app that names no route, and a null value passed to PathFor.</summary>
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
        // The list of names lives for the whole process, and other tests have named routes already: empty it for
        // this test, as it is in an app that never names one, and put it back afterwards.
        var field = typeof(Router).Assembly.GetType("NetWasm.UI.Routing.RouteNames")!
            .GetField("named", BindingFlags.NonPublic | BindingFlags.Static)!;
        var saved = field.GetValue(null);
        field.SetValue(null, null);
        try
        {
            App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"))))), "#app");

            Assert.False(router.HasRoute("home"));
            var ex = Assert.Throws<InvalidOperationException>(() => router.PathFor("home"));
            Assert.Contains("No route is named 'home'", ex.Message);
        }
        finally
        {
            field.SetValue(null, saved);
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
