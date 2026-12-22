using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Data.Tests;

/// <summary>A fake clock and timers for the query cache, advanced by hand.</summary>
internal sealed class FakeClock : IDisposable
{
    public FakeClock()
    {
        QueryCacheState.Now = () => Now;
        QueryCacheState.Schedule = (milliseconds, callback) => Timers.Add((Now + milliseconds, callback));
    }

    public long Now { get; private set; }

    public List<(long At, Action Callback)> Timers { get; } = new();

    public void Advance(TimeSpan by)
    {
        var end = Now + (long)by.TotalMilliseconds;
        while (Timers.Where(t => t.At <= end).OrderBy(t => t.At).FirstOrDefault() is { Callback: not null } next)
        {
            Timers.Remove(next);
            Now = next.At;
            next.Callback();
        }

        Now = end;
    }

    public void Dispose() => QueryCacheState.Reset();
}

public sealed class QueryCacheTests : IDisposable
{
    private static readonly QueryCache Kept = new() { StaleTime = TimeSpan.FromSeconds(10), CacheTime = TimeSpan.FromSeconds(60) };

    private readonly FakeClock clock = new();
    private readonly Loads loads = new();

    public void Dispose() => clock.Dispose();

    private static QueryKey Key(string arg) => QueryKey.Create("items.v1").With(arg);

    private QueryRequest<string> Request(string arg, QueryCache? cache = null) =>
        new(Key(arg), ct => loads.Fetch(arg, ct)) { Cache = cache ?? Kept };

    private static Node Reader(QueryRequest<string> request, Func<Node, Node> tag)
    {
        var query = Query.Create(request);
        return tag(Text(() => query.Value ?? "…"));
    }

    private static TestRenderer Render(Func<Node> build, QueryClient client) =>
        TestRenderer.Render(new Lambda(build), new Services().Add(client));

    private TestRenderer Toggle(Signal<bool> shown, QueryClient client, Func<QueryRequest<string>>? request = null) =>
        Render(() => Div(When(() => shown.Value, () => Reader(request?.Invoke() ?? Request("a"), static t => P(t)))), client);

    [Fact]
    public void A_kept_value_comes_back_without_a_request_while_fresh()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Toggle(shown, client);
        loads.Resolve(0, "A");

        shown.Value = false;
        Assert.False(loads.Started[0].Token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(5));
        shown.Value = true;

        Assert.Single(loads.Started);
        Assert.Equal("A", r.Find("p").Text);
    }

    [Fact]
    public void A_stale_kept_value_shows_while_one_shared_load_runs()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Render(() => Div(When(() => shown.Value, () => Div(
            Reader(Request("a"), static t => P(t)),
            Reader(Request("a"), static t => Span(t))))), client);
        loads.Resolve(0, "A");

        shown.Value = false;
        clock.Advance(TimeSpan.FromSeconds(20));
        shown.Value = true;

        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("A", r.Find("p").Text);
        Assert.Equal("A", r.Find("span").Text);
        loads.Resolve(1, "B");
        Assert.Equal("B", r.Find("p").Text);
        Assert.Equal("B", r.Find("span").Text);
    }

    [Fact]
    public void Cache_time_drops_the_entry_and_a_reader_coming_back_restarts_it()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        var fresh = new QueryCache { StaleTime = TimeSpan.FromHours(1), CacheTime = TimeSpan.FromSeconds(60) };
        using var r = Toggle(shown, client, () => Request("a", fresh));
        loads.Resolve(0, "A");

        shown.Value = false;
        Assert.Single(clock.Timers);
        clock.Advance(TimeSpan.FromSeconds(30));
        shown.Value = true;
        Assert.Single(loads.Started);
        shown.Value = false;

        // The first timer finds the entry left again 30 s ago and waits for the rest: one timer at a time.
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Single(clock.Timers);
        shown.Value = true;
        Assert.Single(loads.Started);
        Assert.Equal("A", r.Find("p").Text);

        shown.Value = false;
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Empty(clock.Timers);
        shown.Value = true;
        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("…", r.Find("p").Text);
    }

    [Fact]
    public void Without_a_cache_nothing_is_kept_and_no_timer_runs()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Render(() => Div(When(() => shown.Value, () => Reader(
            new QueryRequest<string>(Key("a"), ct => loads.Fetch("a", ct)), static t => P(t)))), client);
        loads.Resolve(0, "A");

        shown.Value = false;
        shown.Value = true;

        Assert.Empty(clock.Timers);
        Assert.Equal(2, loads.Started.Count);
    }

    [Fact]
    public void Invalidate_marks_kept_entries_stale_and_their_next_reader_loads_again()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Toggle(shown, client);
        loads.Resolve(0, "A");
        shown.Value = false;

        client.Invalidate("items.v1");
        Assert.Single(loads.Started);

        shown.Value = true;
        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("A", r.Find("p").Text);
        loads.Resolve(1, "B");
        Assert.Equal("B", r.Find("p").Text);
    }

    [Fact]
    public void Clear_drops_kept_entries()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Toggle(shown, client);
        loads.Resolve(0, "A");
        shown.Value = false;

        client.Clear();
        clock.Advance(TimeSpan.FromSeconds(60));
        shown.Value = true;

        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("…", r.Find("p").Text);
    }

    [Fact]
    public void A_shared_entry_uses_the_shortest_stale_time_and_the_longest_cache_time()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        var shortKeep = new QueryCache { StaleTime = TimeSpan.FromHours(1), CacheTime = TimeSpan.FromSeconds(60) };
        var alwaysStale = new QueryCache { CacheTime = TimeSpan.FromHours(1) };
        using var r = Render(() => Div(When(() => shown.Value, () => Div(
            Reader(Request("a", shortKeep), static t => P(t)),
            Reader(Request("a", alwaysStale), static t => Span(t))))), client);
        loads.Resolve(0, "A");

        shown.Value = false;
        clock.Advance(TimeSpan.FromMinutes(30));
        shown.Value = true;

        // Kept for the longest CacheTime, stale after the shortest StaleTime.
        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("A", r.Find("p").Text);
    }

    [Fact]
    public void A_load_running_when_the_last_reader_leaves_is_cancelled_and_the_kept_value_is_stale()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Toggle(shown, client);
        loads.Resolve(0, "A");
        client.Invalidate("items.v1");

        shown.Value = false;
        Assert.True(loads.Started[1].Token.IsCancellationRequested);
        shown.Value = true;

        Assert.Equal(3, loads.Started.Count);
        Assert.Equal("A", r.Find("p").Text);
    }

    [Fact]
    public void A_failed_first_load_is_not_kept()
    {
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Render(() => Div(When(() => shown.Value, () =>
        {
            var query = Query.Create(Request("a"));
            return P(Text(() => query.State.ToString()));
        })), client);
        loads.Fail(0, "boom");
        Assert.Equal("Errored", r.Find("p").Text);

        shown.Value = false;
        Assert.Empty(clock.Timers);
        shown.Value = true;
        Assert.Equal(2, loads.Started.Count);
    }

    [Fact]
    public async Task A_server_render_ignores_the_cache()
    {
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() =>
            Reader(new QueryRequest<string>(Key("a"), _ => Task.FromResult("A")) { Cache = Kept }, static t => P(t))));

        Assert.Equal("<p>A</p>", result.Html);
        Assert.Empty(clock.Timers);
    }

    [Fact]
    public void Negative_times_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new QueryCache { StaleTime = TimeSpan.FromSeconds(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new QueryCache { CacheTime = TimeSpan.FromSeconds(-1) });
    }

    [Fact]
    public void Source_and_cache_survive_any_initializer_order()
    {
        var source = new object();
        var other = new object();
        var first = new QueryRequest<string>(Key("a"), _ => Task.FromResult("A")) { Cache = Kept, Source = source };
        var second = new QueryRequest<string>(Key("a"), _ => Task.FromResult("A")) { Source = source, Cache = Kept };

        Assert.Same(source, first.Source);
        Assert.Same(Kept, first.Cache);
        Assert.Same(source, second.Source);
        Assert.Same(Kept, second.Cache);
        Assert.Same(other, (first with { Source = other }).Source);
        Assert.Same(Kept, (first with { Source = other }).Cache);
        Assert.Same(source, (first with { Cache = null }).Source);
        Assert.Null((first with { Cache = null }).Cache);
    }
}
