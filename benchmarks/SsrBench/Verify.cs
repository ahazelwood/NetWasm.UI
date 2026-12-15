using System.Diagnostics;
using NetWasm.UI;
using NetWasm.UI.Server;

namespace SsrBench;

/// <summary>
/// <c>SsrBench verify</c>: the deterministic half of the harness, run in CI. Every load waits on a barrier the
/// harness releases explicitly, so the checks do not depend on timing. It shows the admission of both paths: the
/// serial gate of <c>ServerRenderer.RenderAsync</c> (while A awaits data, B waits or gets the client shell) and the
/// concurrent <c>MapNetWasmUI</c> endpoint (B renders while A awaits data; past the app's limit B queues or gets the
/// shell), and tells full, partial, fallback, aborted and failed renders apart on both.
/// </summary>
internal sealed class Verify
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);
    private static readonly Func<Component> Root = Workloads.Root;
    private readonly List<string> failures = [];
    private long users = 1_000_000;

    public static async Task<int> RunAsync()
    {
        var verify = new Verify();
        verify.Classifier();
        await verify.DirectAsync();
        await verify.HttpAsync();
        if (verify.failures.Count == 0)
        {
            Console.WriteLine("SsrBench verify: all checks passed.");
            return 0;
        }

        foreach (var failure in verify.failures)
        {
            Console.Error.WriteLine("FAIL " + failure);
        }

        return 1;
    }

    private void Expect(bool condition, string what)
    {
        Console.WriteLine((condition ? "  ok   " : "  FAIL ") + what);
        if (!condition)
        {
            failures.Add(what);
        }
    }

    private void Expect(Outcome actual, Outcome expected, string what) => Expect(actual == expected, $"{what}: {actual} (expected {expected})");

    private string NextUser() => Classify.UserId(Interlocked.Increment(ref users));

    private static string[] Stages(string workload) => workload switch
    {
        "io" or "mixed" => ["io"],
        "nested" => ["parent", "child"],
        _ => [],
    };

    private void Classifier()
    {
        Console.WriteLine("classifier");
        Expect(Classify.Render("u1x", "sync", true, false, "<p class=\"done\" data-user=\"u2x\">u2x</p>", null), Outcome.Foreign, "another user's markup");
        Expect(Classify.Render("u1x", "io", true, false, "<p class=\"done\" data-user=\"u1x\">u1x.io</p>", "{\"io\":\"u2x.io\"}"), Outcome.Foreign, "another user's state");
        Expect(Classify.Render("u1x", "io", true, false, "<p class=\"done\" data-user=\"u1x\">u1x.io</p>", null), Outcome.Partial, "markup without state");
        Expect(Classify.Page("u1x", "sync", 200, "<div id=\"app\"></div>"), Outcome.Fallback, "untouched shell");
        Expect(Classify.Page("u1x", "sync", 500, ""), Outcome.Error, "server error");
    }

    // ---- ServerRenderer.RenderAsync -------------------------------------------------------------------------------

    private static ServerRenderOptions Options(BenchRequest request, double? queueMs = null, double? timeoutMs = null)
    {
        var options = new ServerRenderOptions { Path = "/" + request.Workload, Services = new Services().Add(request) };
        options.QueueTimeout = queueMs is { } q ? TimeSpan.FromMilliseconds(q) : Guard;
        options.Timeout = timeoutMs is { } t ? TimeSpan.FromMilliseconds(t) : Guard;
        return options;
    }

    private static async Task<Outcome> Direct(BenchRequest request, Task<ServerRenderResult> render)
    {
        try
        {
            var result = await render.WaitAsync(Guard);
            return Classify.Render(request.User, request.Workload, result.Rendered, result.TimedOut, result.Html, result.State);
        }
        catch (OperationCanceledException)
        {
            return Outcome.Abort;
        }
        catch (TimeoutException)
        {
            throw;
        }
        catch (Exception)
        {
            return Outcome.Error;
        }
    }

    private BenchRequest Manual(string workload, bool fail = false) => new(NextUser(), workload) { Manual = true, Rows = 50, Fail = fail };

    private async Task DirectAsync()
    {
        Console.WriteLine("ServerRenderer.RenderAsync");
        foreach (var workload in Workloads.All)
        {
            var request = Manual(workload);
            var render = ServerRenderer.RenderAsync(Root, Options(request));
            foreach (var stage in Stages(workload))
            {
                await request.WhenEntered(stage).WaitAsync(Guard);
                if (stage == "parent")
                {
                    Expect(!request.WhenEntered("child").IsCompleted, "nested: the child's load starts only when the parent's completes");
                }

                request.Release(stage);
            }

            Expect(await Direct(request, render), Outcome.Full, workload + " with its own user's data");
        }

        // Today's gate: one render per process, held while it awaits data.
        var a = Manual("io");
        var renderA = ServerRenderer.RenderAsync(Root, Options(a));
        await a.WhenEntered("io").WaitAsync(Guard);

        var b = Manual("sync");
        Expect(await Direct(b, ServerRenderer.RenderAsync(Root, Options(b, queueMs: 50))), Outcome.Fallback, "gate: B gets the client shell while A awaits data");
        Expect(b.Admitted == 0, "gate: B's root was never built");

        var waiting = Manual("sync");
        var renderWaiting = ServerRenderer.RenderAsync(Root, Options(waiting));
        Expect(!renderWaiting.IsCompleted && waiting.Admitted == 0, "gate: B with a longer queue timeout waits, not admitted");

        var aborted = Manual("sync");
        using (var cancel = new CancellationTokenSource())
        {
            var renderAborted = ServerRenderer.RenderAsync(Root, Options(aborted), cancel.Token);
            cancel.Cancel();
            Expect(await Direct(aborted, renderAborted), Outcome.Abort, "abort while queued");
            Expect(aborted.Admitted == 0, "abort while queued: never admitted");
        }

        var released = Stopwatch.GetTimestamp();
        a.Release("io");
        Expect(await Direct(a, renderA), Outcome.Full, "gate: A completes");
        Expect(await Direct(waiting, renderWaiting), Outcome.Full, "gate: B completes after A");
        Expect(waiting.Admitted >= released, "gate: B was admitted only after A's data arrived");

        var partial = Manual("io");
        Expect(await Direct(partial, ServerRenderer.RenderAsync(Root, Options(partial, timeoutMs: 30))), Outcome.Partial, "load outlives the render timeout");

        var loading = Manual("nested");
        using (var cancel = new CancellationTokenSource())
        {
            var render = ServerRenderer.RenderAsync(Root, Options(loading), cancel.Token);
            await loading.WhenEntered("parent").WaitAsync(Guard);
            cancel.Cancel();
            Expect(await Direct(loading, render), Outcome.Abort, "abort while loading");
        }

        var failing = Manual("sync", fail: true);
        Expect(await Direct(failing, ServerRenderer.RenderAsync(Root, Options(failing))), Outcome.Error, "the page throws");

        var after = Manual("sync");
        Expect(await Direct(after, ServerRenderer.RenderAsync(Root, Options(after, queueMs: 50))), Outcome.Full, "every outcome released the gate");
    }

    // ---- MapNetWasmUI on Kestrel ----------------------------------------------------------------------------------

    private async Task HttpAsync()
    {
        Console.WriteLine("MapNetWasmUI endpoint");
        var (app, server) = await BenchServer.StartAsync();
        try
        {
            using var client = LoadRunner.Client(16);
            var settings = new LoadSettings { Rows = 50 };

            Task<LoadRunner.Page> Get(string workload, string user, string extra = "", CancellationToken ct = default, Uri? at = null)
            {
                settings.Workload = workload;
                // Barriers, not limits, decide these renders: generous limits unless a check sets its own.
                if (!extra.Contains("&queue=", StringComparison.Ordinal))
                {
                    extra += "&queue=30000";
                }

                if (!extra.Contains("&timeout=", StringComparison.Ordinal))
                {
                    extra += "&timeout=30000";
                }

                return LoadRunner.GetAsync(client, LoadRunner.Url(at ?? server, settings, user, 0, "&manual=1" + extra), Stopwatch.GetTimestamp(), ct);
            }

            async Task<Outcome> Page(string workload, string user, Task<LoadRunner.Page> get)
            {
                var page = await get.WaitAsync(Guard);
                return page.Status == 0 ? Outcome.Error : Classify.Page(user, workload, page.Status, page.Body);
            }

            foreach (var workload in Workloads.All)
            {
                var user = NextUser();
                var get = Get(workload, user);
                var request = await BenchServer.Arrival(user).WaitAsync(Guard);
                foreach (var stage in Stages(workload))
                {
                    await request.WhenEntered(stage).WaitAsync(Guard);
                    request.Release(stage);
                }

                Expect(await Page(workload, user, get), Outcome.Full, "http " + workload + " with its own user's data and state");
            }

            var a = NextUser();
            var getA = Get("io", a);
            var requestA = await BenchServer.Arrival(a).WaitAsync(Guard);
            await requestA.WhenEntered("io").WaitAsync(Guard);

            // Concurrent renders (designs/0002): while A awaits data, B renders in full without queueing.
            var b = NextUser();
            var getB = Get("sync", b, "&queue=0");
            Expect(await Page("sync", b, getB), Outcome.Full, "http: B renders in full while A awaits data");
            Expect(!getA.IsCompleted, "http: A still awaits its data");
            Expect(!double.IsNaN((await getB).QueueMs), "http: queue time reported in Server-Timing");
            requestA.Release("io");
            Expect(await Page("io", a, getA), Outcome.Full, "http: A completes after B");

            // The app's limiter: one permit, one queue slot.
            var (limited, limitedServer) = await BenchServer.StartAsync(o => (o.PermitLimit, o.QueueLimit) = (1, 1));
            try
            {
                var holder = NextUser();
                var getHolder = Get("io", holder, at: limitedServer);
                var requestHolder = await BenchServer.Arrival(holder).WaitAsync(Guard);
                await requestHolder.WhenEntered("io").WaitAsync(Guard);

                var shellUser = NextUser();
                var shell = await Get("sync", shellUser, "&queue=0", at: limitedServer).WaitAsync(Guard);
                Expect(Classify.Page(shellUser, "sync", shell.Status, shell.Body), Outcome.Fallback, "http limit: with no permit free, B gets the client shell");
                Expect(shell.Status == 200 && shell.Body.Contains("<div id=\"app\"></div>", StringComparison.Ordinal), "http limit: the shell is the unrendered page");

                var waiting = NextUser();
                var getWaiting = Get("sync", waiting, "&queue=30000", at: limitedServer);
                var requestWaiting = await BenchServer.Arrival(waiting).WaitAsync(Guard);
                Expect(!getWaiting.IsCompleted && requestWaiting.Admitted == 0, "http limit: C with a longer queue timeout waits, not admitted");

                var released = Stopwatch.GetTimestamp();
                requestHolder.Release("io");
                Expect(await Page("io", holder, getHolder), Outcome.Full, "http limit: A completes");
                Expect(await Page("sync", waiting, getWaiting), Outcome.Full, "http limit: C completes after A");
                Expect(requestWaiting.Admitted >= released, "http limit: C was admitted only after A's data arrived");
            }
            finally
            {
                await limited.StopAsync();
                await limited.DisposeAsync();
            }

            var partial = NextUser();
            Expect(await Page("io", partial, Get("io", partial, "&timeout=30")), Outcome.Partial, "http: load outlives the render timeout");

            var gone = NextUser();
            using (var cancel = new CancellationTokenSource())
            {
                var get = Get("nested", gone, ct: cancel.Token);
                var request = await BenchServer.Arrival(gone).WaitAsync(Guard);
                await request.WhenEntered("parent").WaitAsync(Guard);
                cancel.Cancel();
                Expect(await get.ContinueWith(t => t.IsCanceled), "http abort: the client gave up");
                Expect(await request.Finished.Task.WaitAsync(Guard) == "abort", "http abort: the server saw the request aborted");
            }

            var failing = NextUser();
            var getFailing = Get("sync", failing, "&fail=1");
            Expect(await Page("sync", failing, getFailing), Outcome.Error, "http: the page throws (500)");
            Expect(await (await BenchServer.Arrival(failing)).Finished.Task.WaitAsync(Guard) == "error", "http: the server counted the error");

            // Many users at once through the endpoint: every page carries only its own user's data.
            foreach (var workload in Workloads.All)
            {
                settings.Workload = workload;
                var outcomes = new Outcome[32];
                await Parallel.ForAsync(0, outcomes.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
                {
                    var user = NextUser();
                    var page = await LoadRunner.GetAsync(client, LoadRunner.Url(server, settings, user, 1), Stopwatch.GetTimestamp(), CancellationToken.None);
                    outcomes[i] = page.Status == 0 ? Outcome.Error : Classify.Page(user, workload, page.Status, page.Body);
                });
                var summary = string.Join(", ", outcomes.GroupBy(o => o).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count()));
                Expect(!outcomes.Contains(Outcome.Foreign) && !outcomes.Contains(Outcome.Error) && outcomes.Contains(Outcome.Full),
                    $"http {workload}, 32 users 8 at a time: no foreign data, no errors ({summary})");
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
