using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NetWasm.UI.Data.Tests;

internal sealed class Lambda(Func<Node> build) : Component
{
    protected override Node Build() => build();
}

/// <summary>Hands out loads the test completes by hand (synchronously, on the test thread).</summary>
internal sealed class Loads
{
    public List<(string Key, TaskCompletionSource<string> Tcs, CancellationToken Token)> Started { get; } = new();

    public Task<string> Fetch(string key, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>();
        Started.Add((key, tcs, ct));
        return tcs.Task;
    }

    public void Resolve(int i, string value) => Started[i].Tcs.SetResult(value);

    public void Fail(int i, string message) => Started[i].Tcs.SetException(new InvalidOperationException(message));
}

public class QueryKeyTests
{
    [Fact]
    public void Keys_are_length_prefixed_and_typed()
    {
        var key = QueryKey.Create("weather.forecast.v1").With("a:b;").With((string?)null).With("").With(5).With(-3L).With(true).With((bool?)null);

        Assert.Equal("1.19:weather.forecast.v1s4:a:b;ns0:i5;l-3;tn", key.ToString());
        Assert.Equal("l-9223372036854775808;", QueryKey.Create("x").With(long.MinValue).ToString()[5..]);
    }

    [Fact]
    public void Different_arguments_give_different_keys()
    {
        var op = QueryKey.Create("op.v1");
        QueryKey[] keys =
        [
            op, op.With(""), op.With((string?)null), op.With("1"), op.With(1), op.With(1L), op.With(true), op.With("t"),
            op.With("ab").With("c"), op.With("a").With("bc"), op.With("a").With(1), op.With(1).With("a"), QueryKey.Create("op.v2"),
            op.With("s1:a"), op.With("s1:").With("a"),
        ];

        Assert.Equal(keys.Length, keys.Select(k => k.ToString()).Distinct(StringComparer.Ordinal).Count());
        Assert.True(op.With("a") == QueryKey.Create("op.v1").With("a"));
        Assert.True(op.With("a") != op.With("A"));
    }

    [Fact]
    public void A_key_needs_an_operation()
    {
        Assert.Throws<ArgumentException>(() => QueryKey.Create(""));
        Assert.False(default(QueryKey).IsValid);
        Assert.Equal("", default(QueryKey).ToString());
        Assert.Throws<ArgumentException>(() => new QueryRequest<int>(default, _ => Task.FromResult(1)));
    }
}

public class QueryTests
{
    private static readonly QueryTransfer<string> Text = new("v1", static s => s, static s => s);

    private static QueryKey Key(string arg) => QueryKey.Create("items.v1").With(arg);

    private static QueryRequest<string> Request(Loads loads, string arg, object? source = null) =>
        new(Key(arg), ct => loads.Fetch(arg, ct), source, Text);

    private static Node Reader(QueryRequest<string> request, Func<Node, Node> tag)
    {
        var query = Query.Create(request);
        return tag(Text(() => query.Value ?? "…"));
    }

    private static TestRenderer Render(Func<Node> build, QueryClient client) =>
        TestRenderer.Render(new Lambda(build), new Services().Add(client));

    [Fact]
    public void Readers_of_one_key_share_one_load_until_the_last_leaves()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        var show = new Signal<int>(2);
        using var r = Render(() => Div(
            When(() => show.Value >= 1, () => Reader(Request(loads, "a"), static t => P(t))),
            When(() => show.Value >= 2, () => Reader(Request(loads, "a"), static t => Span(t)))), client);

        Assert.Single(loads.Started);
        loads.Resolve(0, "A");
        Assert.Equal("A", r.Find("p").Text);
        Assert.Equal("A", r.Find("span").Text);

        show.Value = 1;
        Assert.False(loads.Started[0].Token.IsCancellationRequested);
        show.Value = 0;
        show.Value = 2;
        Assert.Equal(2, loads.Started.Count);
    }

    [Fact]
    public void The_last_reader_leaving_cancels_the_load_and_ignores_its_result()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        var shown = new Signal<bool>(true);
        using var r = Render(() => Div(When(() => shown.Value, () => Reader(Request(loads, "a"), static t => P(t)))), client);

        shown.Value = false;
        Assert.True(loads.Started[0].Token.IsCancellationRequested);
        loads.Resolve(0, "late");

        shown.Value = true;
        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("…", r.Find("p").Text);
    }

    [Fact]
    public void Readers_from_different_sources_do_not_share()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        object tenantA = new(), tenantB = new();
        using var r = Render(() => Div(
            Reader(Request(loads, "a", tenantA), static t => P(t)),
            Reader(Request(loads, "a", tenantB), static t => P(t)),
            Reader(Request(loads, "a", tenantA), static t => P(t))), client);

        Assert.Equal(2, loads.Started.Count);
    }

    [Fact]
    public void A_reactive_query_follows_its_arguments_and_ignores_late_results()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        var id = new Signal<string?>("1");
        Query<string>? query = null;
        using var r = Render(() =>
        {
            query = Query.Create<string>(() => id.Value is { } v ? Request(loads, v) : null);
            return P(Text(() => query.State + ":" + query.Latest));
        }, client);

        id.Value = "2";
        id.Value = "3";
        Assert.True(loads.Started[0].Token.IsCancellationRequested);
        Assert.True(loads.Started[1].Token.IsCancellationRequested);
        loads.Resolve(1, "two");
        loads.Resolve(2, "three");
        loads.Resolve(0, "one");
        Assert.Equal("Ready:three", r.Find("p").Text);

        id.Value = "3";
        Assert.Equal(3, loads.Started.Count);
        id.Value = null;
        Assert.Equal("Unresolved:", r.Find("p").Text);
    }

    [Fact]
    public void An_error_reaches_every_reader_and_refetch_loads_again_once()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        Query<string>? first = null, second = null;
        using var r = Render(() =>
        {
            first = Query.Create(Request(loads, "a"));
            second = Query.Create(Request(loads, "a"));
            return P(Text(() => first.State + ":" + second.Error?.Message));
        }, client);

        loads.Fail(0, "boom");
        Assert.Equal("Errored:boom", r.Find("p").Text);
        Assert.Throws<ResourceException>(() => second!.Value);

        first!.Refetch();
        second!.Refetch();
        Assert.Equal(2, loads.Started.Count);
        loads.Resolve(1, "ok");
        Assert.Equal("ok", second.Value);
        Assert.Equal("Ready:", r.Find("p").Text);
    }

    [Fact]
    public void Clear_reloads_each_active_entry_once()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        using var r = Render(() => Div(
            Reader(Request(loads, "a"), static t => P(t)),
            Reader(Request(loads, "a"), static t => Span(t))), client);
        loads.Resolve(0, "A");

        client.Clear();

        Assert.Equal(2, loads.Started.Count);
        Assert.Equal("…", r.Find("p").Text);
        loads.Resolve(1, "B");
        Assert.Equal("B", r.Find("p").Text);
        Assert.Equal("B", r.Find("span").Text);
    }

    [Fact]
    public void Loads_count_toward_the_nearest_suspense()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        using var r = Render(() => Div(Suspense(() => Reader(Request(loads, "a"), static t => P(t)), () => Span("wait"))), client);

        Assert.Equal("wait", r.Find("span").Text);
        loads.Resolve(0, "A");
        Assert.Equal("A", r.Find("p").Text);
    }

    [Fact]
    public void A_key_read_as_two_types_or_without_a_client_throws()
    {
        using var client = new QueryClient();
        var key = QueryKey.Create("op.v1");
        Assert.Throws<InvalidOperationException>(() => Render(() =>
        {
            _ = Query.Create(new QueryRequest<string>(key, _ => Task.FromResult("a")));
            _ = Query.Create<int>(new QueryRequest<int>(key, _ => Task.FromResult(1)));
            return P("x");
        }, client));

        var error = Assert.Throws<InvalidOperationException>(() => TestRenderer.Render(new Lambda(() =>
        {
            _ = Query.Create<int>(new QueryRequest<int>(key, _ => Task.FromResult(1)));
            return P("x");
        })));
        Assert.Contains("AddQueries", error.Message);
    }

    [Fact]
    public async Task A_server_render_loads_a_shared_query_once_and_transfers_it_once()
    {
        var calls = 0;
        QueryRequest<string> Shared() => new(Key("a:b"), async _ =>
        {
            calls++;
            await Task.Yield();
            return "A";
        }, null, Text);

        var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
            Reader(Shared(), static t => P(t)),
            Reader(Shared(), static t => Span(t)))));

        Assert.Equal("<div><p>A</p><span>A</span></div>", result.Html);
        Assert.Equal(1, calls);
        Assert.Equal("{\"$:1.8:items.v1s3:a:b\":\"2:v1A\"}", result.State);

        // Hydration takes the value: no call, and the reader is ready at once.
        using var client = new QueryClient();
        using var r = TestRenderer.Hydrate(new Lambda(() => Div(
            Reader(Shared(), static t => P(t)),
            Reader(Shared(), static t => Span(t)))), result.State, new Services().Add(client));
        Assert.Equal("A", r.Find("p").Text);
        Assert.Equal("A", r.Find("span").Text);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Each_server_render_gets_its_own_client_and_a_shared_client_throws()
    {
        var calls = 0;
        Component Page() => new Lambda(() => Reader(new QueryRequest<string>(Key("a"), _ =>
        {
            calls++;
            return Task.FromResult<string>("A");
        }), static t => P(t)));

        Assert.Equal("<p>A</p>", (await ServerRenderer.RenderAsync(Page)).Html);
        Assert.Equal("<p>A</p>", (await ServerRenderer.RenderAsync(Page)).Html);
        Assert.Equal(2, calls);

        using var singleton = new QueryClient();
        var services = new Services().Add(singleton);
        await ServerRenderer.RenderAsync(Page, new ServerRenderOptions { Services = services });
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => ServerRenderer.RenderAsync(Page, new ServerRenderOptions { Services = services }));
        Assert.Contains("singleton", error.Message);
    }

    [Theory]
    [InlineData("{\"$:1.8:items.v1s1:a\":\"2:v0A\"}", "another version")]
    [InlineData("{\"$:1.8:items.v1s1:a\":\"2:v1A\"}", "could not be read")]
    public void Unreadable_server_data_is_reported_by_operation_and_loaded_once(string state, string diagnostic)
    {
        var loads = new Loads();
        var messages = new List<string>();
        using var client = new QueryClient { OnDiagnostic = messages.Add };
        var transfer = new QueryTransfer<string>("v1", static s => s, s => s == "A" && diagnostic == "could not be read" ? throw new FormatException() : s);
        using var r = TestRenderer.Hydrate(new Lambda(() =>
            Reader(new QueryRequest<string>(Key("a"), ct => loads.Fetch("a", ct), null, transfer), static t => P(t))),
            state, new Services().Add(client));

        Assert.Single(loads.Started);
        var message = Assert.Single(messages);
        Assert.Contains("'items.v1'", message);
        Assert.Contains(diagnostic, message);
        Assert.DoesNotContain("s1:a", message);
    }

    [Fact]
    public void Server_data_is_only_used_while_the_page_hydrates()
    {
        var loads = new Loads();
        using var client = new QueryClient();
        var later = new Signal<bool>(false);
        using var r = TestRenderer.Hydrate(new Lambda(() => Div(
            When(() => later.Value, () => Reader(Request(loads, "a"), static t => P(t))))),
            "{\"$:1.8:items.v1s1:a\":\"2:v1A\"}", new Services().Add(client));

        later.Value = true;
        Assert.Single(loads.Started);
        Assert.Equal("…", r.Find("p").Text);
    }
}
