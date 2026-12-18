using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Route names in an app that names no route, in concurrent server renders, and a null value passed to PathFor.</summary>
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
        App.Mount(new Lambda(() => Div(Routes(Route("/", () => H1("Home"))))), "#app");

        Assert.False(router.HasRoute("home"));
        var ex = Assert.Throws<InvalidOperationException>(() => router.PathFor("home"));
        Assert.Contains("No route named 'home'", ex.Message);
    }

    // One table for every render, built by whichever render first asks for it (the first request), as an app's
    // static readonly table would be. Its routes hold no render's state, so renders can share them.
    private static readonly Lazy<Route[]> SharedTable = new(() =>
    [
        Route("/", () => P("Home"), name: "shared-home"),
        Route("/users/{id}", p => Div(new Lambda(() =>
        {
            var user = Inject<UserLoad>();
            var data = Resource.Create("user", user.LoadAsync, s => s, s => s);
            return P(Text(() => data.Value is { } loaded ? Router.Current!.PathFor("shared-user", ("id", loaded + "-next")) : "loading"));
        })), name: "shared-user"),
    ]);

    /// <summary>One request's user, and the barrier its load awaits.</summary>
    private sealed class UserLoad(string name)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => release.TrySetResult();

        public async Task<string> LoadAsync(CancellationToken ct)
        {
            Entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return name;
        }
    }

    private static ServerRenderOptions For(string path, UserLoad user) => new()
    {
        Path = path,
        Services = new Services().Add(user),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [Fact]
    public async Task Two_concurrent_server_renders_share_a_static_route_table()
    {
        var guard = TimeSpan.FromSeconds(30);
        Component Page() => new Lambda(() => Div(Routes(SharedTable.Value)));
        var ada = new UserLoad("ada");
        var bob = new UserLoad("bob");

        // A builds the table, then both wait for their data, then each builds a path with it after the other has run.
        var renderA = ServerRenderer.RenderIsolatedAsync(Page, For("/users/ada", ada));
        await ada.Entered.Task.WaitAsync(guard);
        var renderB = ServerRenderer.RenderIsolatedAsync(Page, For("/users/bob", bob));
        await bob.Entered.Task.WaitAsync(guard);
        bob.Release();
        var b = await renderB.WaitAsync(guard);
        ada.Release();
        var a = await renderA.WaitAsync(guard);

        Assert.Contains("/users/ada-next</p>", a.Html);
        Assert.Contains("/users/bob-next</p>", b.Html);

        // A third render, after both went back to the pool, finds the names too.
        var carol = new UserLoad("carol");
        carol.Release();
        var c = await ServerRenderer.RenderIsolatedAsync(Page, For("/users/carol", carol)).WaitAsync(guard);
        Assert.Contains("/users/carol-next</p>", c.Html);
    }

    [Fact]
    public void A_null_value_is_rejected_like_an_empty_one()
    {
        App.Mount(new Lambda(() => Div(Routes(Route("/users/{id}", p => H1("User " + p.Get("id")), name: "edge-user")))), "#app");

        Assert.Throws<ArgumentException>(() => router.PathFor("edge-user", ("id", null!)));
        Assert.Throws<ArgumentException>(() => router.PathFor("edge-user", ("id", "")));
        Assert.Equal("/users/7", router.PathFor("edge-user", ("id", "7")));
    }
}
