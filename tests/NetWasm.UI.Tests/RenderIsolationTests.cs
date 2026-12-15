using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Per-render runtime state on .NET (issue #194, designs/0002). The public gate still runs renders one at a time, so
/// these tests run renders through <see cref="ServerRenderer.RenderIsolatedAsync"/>, which has no gate: two renders
/// interleave (each awaiting its own data) and their continuations run on different threads.
/// </summary>
public class RenderIsolationTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    // One static template for every render: label, input, button, then the user and the path as text.
    private static readonly Template Form = new("<form><label $>Name</label><input $><button $>Save</button><p class=\"user\"><!--$--></p><p class=\"path\"><!--$--></p></form>");

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    /// <summary>One request's user, the barrier its load awaits, and what its render saw.</summary>
    private sealed class UserLoad(string name)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => name;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Renderer.State? Renderer { get; set; }

        public int Clicks { get; set; }

        public void Release() => release.TrySetResult();

        public async Task<string> LoadAsync(CancellationToken ct)
        {
            Entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return name;
        }
    }

    private static Component Page() => new Lambda(() =>
    {
        var user = Inject<UserLoad>();
        user.Renderer = RenderState.Current.Renderer;
        var id = UseId("f");
        var data = Resource.Create("user", user.LoadAsync, s => s, s => s);
        return Form.Clone()
            .With(1, Attr("for", id))
            .With(2, Attr("id", id), Attr("name", user.Name))
            .With(3, OnClick(() => user.Clicks++))
            .Text(4, () => data.Value ?? "loading")
            .Text(5, () => Router.Current?.PathName ?? "")
            .Root;
    });

    private static ServerRenderOptions For(UserLoad user) => new()
    {
        Path = "/users/" + user.Name,
        Services = new Services().Add(user),
        Timeout = Guard,
    };

    private static async Task<ServerRenderResult> Serial(string name)
    {
        var user = new UserLoad(name);
        user.Release();
        return await ServerRenderer.RenderIsolatedAsync(Page, For(user)).WaitAsync(Guard);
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

    private static void AssertCrossRender(Action action) =>
        Assert.Contains("State ownership", Assert.Throws<InvalidOperationException>(action).Message);

    [Fact]
    public async Task Two_interleaved_renders_share_a_static_template_and_nothing_else()
    {
        var referenceA = await Serial("ada");
        var referenceB = await Serial("bob");
        Assert.Contains("for=\"f1\"", referenceA.Html);
        Assert.Contains("<p class=\"path\">/users/ada</p>", referenceA.Html);
        var standaloneHost = RenderState.Standalone.Renderer.Host;

        var a = new UserLoad("ada");
        var b = new UserLoad("bob");
        var renderA = ServerRenderer.RenderIsolatedAsync(Page, For(a));
        await a.Entered.Task.WaitAsync(Guard);
        var renderB = ServerRenderer.RenderIsolatedAsync(Page, For(b));
        await b.Entered.Task.WaitAsync(Guard);

        // Both are mounted and awaiting their data: separate renderers, each with only its own handler.
        Assert.NotSame(a.Renderer, b.Renderer);
        Assert.NotEmpty(a.Renderer!.Handlers);
        Assert.Equal(a.Renderer.Handlers.Count, b.Renderer!.Handlers.Count);
        Assert.Empty(a.Renderer.Handlers.Values.Intersect(b.Renderer.Handlers.Values));

        // B finishes first, while A still awaits.
        b.Release();
        var resultB = await renderB.WaitAsync(Guard);
        Assert.False(renderA.IsCompleted);
        a.Release();
        var resultA = await renderA.WaitAsync(Guard);

        // Each matches its serial reference: its own data, route and ids (both start at f1).
        Assert.Equal(referenceA.Html, resultA.Html);
        Assert.Equal(referenceA.State, resultA.State);
        Assert.Equal(referenceB.Html, resultB.Html);
        Assert.Equal(referenceB.State, resultB.State);
        Assert.Equal("{\"user\":\"bob\"}", resultB.State);
        Assert.DoesNotContain("ada", resultB.Html);
        Assert.Equal(0, a.Clicks + b.Clicks);

        // The state outside renders was never touched.
        Assert.Same(RenderState.Standalone, RenderState.Current);
        Assert.Same(standaloneHost, RenderState.Standalone.Renderer.Host);
    }

    [Fact]
    public void A_signal_used_by_another_render_throws_before_reading_writing_comparing_or_updating()
    {
        var comparer = new CountingComparer();
        var shared = new Signal<int>(1, comparer);
        var a = new RenderState();
        InRender(a, () =>
        {
            shared.Value = 2;
            Assert.Equal(2, shared.Value);
        });
        var compares = comparer.Calls;
        var updated = false;

        InRender(new RenderState(), () =>
        {
            AssertCrossRender(() => _ = shared.Value);
            AssertCrossRender(() => shared.Value = 3);
            AssertCrossRender(() => shared.Peek());
            AssertCrossRender(() => shared.Update(v =>
            {
                updated = true;
                return v + 1;
            }));
            AssertCrossRender(shared.Touch);
        });

        Assert.False(updated);
        Assert.Equal(compares, comparer.Calls);
        Assert.Equal(2, shared.Peek());
        InRender(a, () => Assert.Equal(2, shared.Value));
    }

    [Fact]
    public void A_signal_created_in_a_render_belongs_to_it()
    {
        var a = new RenderState();
        Signal<string> own = null!;
        InRender(a, () => own = new Signal<string>("ada"));

        InRender(new RenderState(), () => AssertCrossRender(() => _ = own.Value));
        InRender(a, () => Assert.Equal("ada", own.Value));
        Assert.Equal("ada", own.Value);
    }

    [Fact]
    public async Task A_shared_signal_fails_the_second_server_render_with_guidance()
    {
        var shared = new Signal<string>("ada");
        Component Shared() => new Lambda(() => P(Text(() => shared.Value)));

        Assert.Equal("<p>ada</p>", (await ServerRenderer.RenderAsync(Shared).WaitAsync(Guard)).Html);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ServerRenderer.RenderAsync(Shared).WaitAsync(Guard));
        Assert.Contains("State ownership", error.Message);
    }

    [Fact]
    public async Task A_signal_that_outlives_its_render_does_not_keep_the_render_alive()
    {
        var holder = new Holder();
        var result = await ServerRenderer.RenderIsolatedAsync(() => holder.Page(), new ServerRenderOptions { Timeout = Guard }).WaitAsync(Guard);
        Assert.Equal("<p>kept</p>", result.Html);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(holder.State!.IsAlive);
        InRender(new RenderState(), () => AssertCrossRender(() => _ = holder.Signal!.Value));
    }

    [Fact]
    public void A_render_local_has_one_value_per_render_and_one_outside_renders()
    {
        var local = new RenderLocal<List<string>>(() => []);
        var a = new RenderState();
        List<string>? inA = null, againInA = null, inB = null;

        InRender(a, () => inA = local.Value);
        InRender(new RenderState(), () => inB = local.Value);
        InRender(a, () => againInA = local.Value);

        Assert.Same(inA, againInA);
        Assert.NotSame(inA, inB);
        Assert.Same(local.Value, local.Value);
        Assert.NotSame(inA, local.Value);
        Assert.Throws<ArgumentNullException>(() => new RenderLocal<string>(null!));
        Assert.Throws<InvalidOperationException>(() => new RenderLocal<string>(() => null!).Value);
    }

    private sealed class Holder
    {
        public Signal<string>? Signal { get; private set; }

        public WeakReference? State { get; private set; }

        public Component Page() => new Lambda(() =>
        {
            Signal = new Signal<string>("kept");
            State = new WeakReference(RenderState.Current);
            return P(Text(() => Signal.Value));
        });
    }

    private sealed class CountingComparer : IEqualityComparer<int>
    {
        public int Calls { get; private set; }

        public bool Equals(int x, int y)
        {
            Calls++;
            return x == y;
        }

        public int GetHashCode(int obj) => obj;
    }
}
