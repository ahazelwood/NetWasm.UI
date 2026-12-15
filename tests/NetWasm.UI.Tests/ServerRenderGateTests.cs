using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The admission gate of the direct <see cref="ServerRenderer.RenderAsync"/> path, which stays serial: one render at a
/// time per process, held while a page awaits data. Each render gets its own user and its own barrier through its
/// services, so the tests control every load without sleeps or a shared loader. The ASP.NET Core path renders
/// concurrently behind a per-app limiter (designs/0002); <see cref="AspNetCoreRenderTests"/> covers it, including B
/// completing full SSR while A is still held.
/// </summary>
public class ServerRenderGateTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    /// <summary>One request's user and the barrier its load awaits.</summary>
    private sealed class UserLoad(string name)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => name;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool RootCreated { get; set; }

        public void Release() => release.TrySetResult();

        public async Task<string> LoadAsync(CancellationToken ct)
        {
            Entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return name;
        }
    }

    private static Func<Component> Page(UserLoad user, List<string>? log = null) => () =>
    {
        user.RootCreated = true;
        Record(log, user.Name + ":root");
        return new Lambda(() =>
        {
            var load = Inject<UserLoad>();
            var data = Resource.Create("user", load.LoadAsync, s => s, s => s);
            return P(Class("user"), Text(() => data.Value ?? "loading"));
        });
    };

    private static ServerRenderOptions For(UserLoad user, TimeSpan? queueTimeout = null, TimeSpan? timeout = null) => new()
    {
        Path = "/users/" + user.Name,
        Services = new Services().Add(user),
        QueueTimeout = queueTimeout ?? Guard,
        Timeout = timeout ?? Guard,
    };

    private static void Record(List<string>? log, string entry)
    {
        if (log is not null)
        {
            lock (log)
            {
                log.Add(entry);
            }
        }
    }

    private static void AssertFull(ServerRenderResult result, string user, string other)
    {
        Assert.True(result.Rendered);
        Assert.False(result.TimedOut);
        Assert.Equal("<p class=\"user\">" + user + "</p>", result.Html);
        Assert.Equal("{\"user\":\"" + user + "\"}", result.State);
        Assert.DoesNotContain(other, result.Html);
    }

    [Fact]
    public async Task While_A_awaits_data_B_gets_the_client_shell_when_its_queue_timeout_passes()
    {
        var a = new UserLoad("ada");
        var b = new UserLoad("bob");
        var renderA = ServerRenderer.RenderAsync(Page(a), For(a));
        await a.Entered.Task.WaitAsync(Guard);

        var resultB = await ServerRenderer.RenderAsync(Page(b), For(b, queueTimeout: TimeSpan.FromMilliseconds(50))).WaitAsync(Guard);

        // Fallback: nothing rendered, no root, no data. InjectIntoPage leaves the shell untouched.
        Assert.False(resultB.Rendered);
        Assert.Equal("", resultB.Html);
        Assert.Null(resultB.State);
        Assert.False(b.RootCreated);
        Assert.False(b.Entered.Task.IsCompleted);
        Assert.False(renderA.IsCompleted);

        a.Release();
        AssertFull(await renderA.WaitAsync(Guard), "ada", "bob");
    }

    [Fact]
    public async Task While_A_awaits_data_B_waits_and_renders_only_after_A_finishes()
    {
        var log = new List<string>();
        var a = new UserLoad("ada");
        var b = new UserLoad("bob");
        var renderA = ServerRenderer.RenderAsync(Page(a, log), For(a));
        await a.Entered.Task.WaitAsync(Guard);

        var renderB = ServerRenderer.RenderAsync(Page(b, log), For(b));
        b.Release();

        // B's own data is ready, but B cannot start: A holds the only permit while it awaits its data.
        Assert.False(renderB.IsCompleted);
        Assert.False(b.RootCreated);

        Record(log, "ada:release");
        a.Release();
        AssertFull(await renderA.WaitAsync(Guard), "ada", "bob");
        AssertFull(await renderB.WaitAsync(Guard), "bob", "ada");
        Assert.Equal(["ada:root", "ada:release", "bob:root"], log);
    }

    [Fact]
    public async Task Partial_renders_aborts_and_errors_are_told_apart_and_release_the_gate()
    {
        // Partial: admitted, but the load outlives the resource timeout. The loading state is written, no data.
        var slow = new UserLoad("sam");
        var partial = await ServerRenderer.RenderAsync(Page(slow), For(slow, timeout: TimeSpan.FromMilliseconds(30))).WaitAsync(Guard);
        Assert.True(partial.Rendered);
        Assert.True(partial.TimedOut);
        Assert.Equal("<p class=\"user\">loading</p>", partial.Html);
        Assert.Null(partial.State);

        // Abort while loading: the request's token is cancelled after admission.
        var held = new UserLoad("hal");
        using (var abort = new CancellationTokenSource())
        {
            var aborted = ServerRenderer.RenderAsync(Page(held), For(held), abort.Token);
            await held.Entered.Task.WaitAsync(Guard);

            // Abort while queued behind it.
            var queued = new UserLoad("quinn");
            using var abortQueued = new CancellationTokenSource();
            var abortedInQueue = ServerRenderer.RenderAsync(Page(queued), For(queued), abortQueued.Token);
            abortQueued.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abortedInQueue.WaitAsync(Guard));
            Assert.False(queued.RootCreated);

            abort.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => aborted.WaitAsync(Guard));
        }

        // Error: the application throws. It surfaces as the exception, never as a fallback.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ServerRenderer.RenderAsync(() => throw new InvalidOperationException("boom"), For(new UserLoad("eve"))).WaitAsync(Guard));
        Assert.Equal("boom", error.Message);

        // Every outcome released its permit: the next render is admitted and completes with its own data.
        var next = new UserLoad("ned");
        next.Release();
        AssertFull(await ServerRenderer.RenderAsync(Page(next), For(next, queueTimeout: TimeSpan.FromMilliseconds(50))).WaitAsync(Guard), "ned", "hal");
    }
}
