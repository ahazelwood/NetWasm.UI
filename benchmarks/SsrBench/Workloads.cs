using System.Collections.Concurrent;
using System.Diagnostics;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace SsrBench;

/// <summary>The pages the harness renders. Every request has its own user; the rendered page carries it.</summary>
internal static class Workloads
{
    public static readonly string[] All = ["sync", "list", "form", "io", "nested", "mixed"];

    /// <summary>Workloads whose page waits for keyed resources (and so writes transfer state).</summary>
    public static bool Loads(string workload) => workload is "io" or "nested" or "mixed";

    public static Component Root() => new BenchRoot();
}

/// <summary>
/// One render's request: its user, its page and the barriers its loads wait on. It reaches the page as a service
/// (<c>ServerRenderOptions.Services</c>), so nothing about a request is static.
/// </summary>
public sealed class BenchRequest(string user, string workload)
{
    private readonly ConcurrentDictionary<string, Stage> stages = new();

    public string User { get; } = user;

    public string Workload { get; } = workload;

    public int Rows { get; init; } = 1000;

    /// <summary>How long each load is held before the I/O clock releases it; ignored when <see cref="Manual"/>.</summary>
    public double DelayMs { get; init; }

    /// <summary>Loads wait until the harness calls <see cref="Release"/>, instead of the I/O clock.</summary>
    public bool Manual { get; init; }

    /// <summary>The page throws while rendering (the error outcome).</summary>
    public bool Fail { get; init; }

    public long Arrived { get; } = Stopwatch.GetTimestamp();

    /// <summary>When the render was admitted (its root built); 0 while it waits for its turn or if it never got one.</summary>
    public long Admitted => Volatile.Read(ref admitted);

    private long admitted;

    public TaskCompletionSource AdmittedSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<string> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public double QueueMs => Admitted == 0 ? double.NaN : Stopwatch.GetElapsedTime(Arrived, Admitted).TotalMilliseconds;

    internal void Admit()
    {
        Volatile.Write(ref admitted, Stopwatch.GetTimestamp());
        AdmittedSignal.TrySetResult();
    }

    /// <summary>Completes when the page has started the load named <paramref name="stage"/> (manual requests).</summary>
    public Task WhenEntered(string stage) => GetStage(stage).Entered.Task;

    /// <summary>Lets the load named <paramref name="stage"/> complete (manual requests).</summary>
    public void Release(string stage) => GetStage(stage).Release.TrySetResult(Value(stage));

    public string Value(string stage) => User + "." + stage;

    /// <summary>The page's data source: suspends until the stage's barrier is released.</summary>
    public Task<string> LoadAsync(string stage, CancellationToken cancellationToken)
    {
        if (!Manual)
        {
            var load = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            IoClock.Shared.Release(load, Value(stage), DelayMs);
            return load.Task;
        }

        var s = GetStage(stage);
        s.Entered.TrySetResult();
        return s.Release.Task.WaitAsync(cancellationToken);
    }

    private Stage GetStage(string stage) => stages.GetOrAdd(stage, static _ => new Stage());

    private sealed class Stage
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<string> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

public sealed record Row(int Id, string Label, int Score)
{
    public static Row[] For(string user, int count)
    {
        var rows = new Row[count];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = new Row(i, user + " row " + i, (i * 37 + user.Length) % 100);
        }

        return rows;
    }
}

/// <summary>An order on the "form" page; its fields are bound to the controls.</summary>
public sealed class Card(int id, string user)
{
    public int Id { get; } = id;

    public string Label { get; } = user + " order " + id;

    public int Score { get; } = id * 37 % 30;

    public bool Late => Score > 15;

    public Signal<string> Note { get; } = new("Leave at the \"back\" door <" + id + ">");

    public Signal<bool> Paid { get; } = new(id % 3 == 0);

    public Signal<string> State { get; } = new(id % 2 == 0 ? "sent" : "new");

    public Signal<string> Address { get; } = new(user + "\n" + id + " Größe Street");

    public static Card[] For(string user)
    {
        var cards = new Card[100];
        for (var i = 0; i < cards.Length; i++)
        {
            cards[i] = new Card(i, user);
        }

        return cards;
    }
}

internal sealed class BenchRoot : Component
{
    protected override Node Build()
    {
        var request = Inject<BenchRequest>();
        request.Admit();
        if (request.Fail)
        {
            throw new InvalidOperationException("The page failed for " + request.User + ".");
        }

        return request.Workload switch
        {
            "sync" => SyncPage(request),
            "list" => Div(new Pages.ListPage()),
            "form" => Div(new Pages.FormPage()),
            "io" or "mixed" => Div(new LoadPage()),
            "nested" => Div(new NestedPage()),
            _ => throw new InvalidOperationException("Unknown workload " + request.Workload + "."),
        };
    }

    private static Node SyncPage(BenchRequest request) =>
        Section(Class("sync"),
            H1("Hello " + request.User),
            Ul(Li("one"), Li("two"), Li("three")),
            P(Class("done"), Attr("data-user", request.User), "ready"));
}

/// <summary>One keyed load that suspends; the page shows its value once it completes.</summary>
internal sealed class LoadPage : Component
{
    protected override Node Build()
    {
        var request = Inject<BenchRequest>();
        var data = Resource.Create("io", ct => request.LoadAsync("io", ct), static s => s, static s => s);
        return Section(Class("io"),
            When(() => data.Value is not null,
                () => P(Class("done"), Attr("data-user", request.User), Text(() => data.Value ?? "")),
                () => P(Class("loading"), "Loading…")));
    }
}

/// <summary>A parent load whose completion mounts a child that starts a load of its own.</summary>
internal sealed class NestedPage : Component
{
    protected override Node Build()
    {
        var request = Inject<BenchRequest>();
        var parent = Resource.Create("parent", ct => request.LoadAsync("parent", ct), static s => s, static s => s);
        return Section(Class("nested"),
            When(() => parent.Value is not null,
                () => Div(new NestedChild(parent.Value!)),
                () => P(Class("loading"), "Loading…")));
    }
}

internal sealed class NestedChild(string parent) : Component
{
    protected override Node Build()
    {
        var request = Inject<BenchRequest>();
        var child = Resource.Create("child", ct => request.LoadAsync("child", ct), static s => s, static s => s);
        return Div(Class("child"),
            P(Class("parent"), parent),
            When(() => child.Value is not null,
                () => P(Class("done"), Attr("data-user", request.User), Text(() => child.Value ?? "")),
                () => P(Class("loading"), "Loading…")));
    }
}
