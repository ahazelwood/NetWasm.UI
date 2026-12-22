using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace NetWasm.UI.ServerFunctions.Tests;

internal sealed record FeedItem(int Id, string Text);

/// <summary>A streaming query.</summary>
internal interface IFeedApi : IServerContract
{
    [Query]
    IAsyncEnumerable<FeedItem> TailAsync(int count, string? fail, CancellationToken cancellationToken);
}

internal sealed class FeedApi : IFeedApi
{
    /// <summary>When set, the stream waits for it after the first item.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Calls { get; private set; }

    public IAsyncEnumerable<FeedItem> TailAsync(int count, string? fail, CancellationToken cancellationToken)
    {
        Calls++;
        return fail == "before" ? throw new ServerFunctionException(ServerFunctionError.NotFound, "No feed.") : Items(count, fail, cancellationToken);
    }

    private async IAsyncEnumerable<FeedItem> Items(int count, string? fail, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            for (var i = 1; i <= count; i++)
            {
                // A line break inside an item must not end its NDJSON line.
                yield return new FeedItem(i, $"Item {i}\nnext line");
                if (i == 1 && Hold is { } hold)
                {
                    try
                    {
                        await hold.Task.WaitAsync(cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        Cancelled.TrySetResult();
                        throw;
                    }
                }
                else
                {
                    await Task.Yield();
                }
            }

            switch (fail)
            {
                case "gone":
                    throw new ServerFunctionException(ServerFunctionError.NotFound, "The feed is gone.");
                case "crash":
                    throw new InvalidOperationException("A secret.");
            }
        }
        finally
        {
            Ended.TrySetResult();
        }
    }
}

/// <summary>Streaming queries: framed items in both formats on both hosts, errors, cancellation and retries.</summary>
public sealed class ServerStreamTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    public static TheoryData<bool, bool> Hosts => new() { { false, false }, { false, true }, { true, false }, { true, true } };

    private static async Task<(IFeedApi Api, IAsyncDisposable? Server, ServerFunctionHost? Host)> Start(FeedApi feed, bool wasi, bool messagePack, IServerFunctionFilter? filter = null)
    {
        void Options(ServerServiceOptions o)
        {
            o.AllowAnonymous();
            if (messagePack)
            {
                o.UseMessagePack();
            }

            if (filter is not null)
            {
                o.AddFilter(filter);
            }
        }

        if (wasi)
        {
            var host = new ServerFunctionHost();
            host.Add<IFeedApi, FeedApi>(() => feed, Options);
            return (Client(new HttpClient(new HostHandler(host)), messagePack), null, host);
        }

        var server = await TestApp.StartAsync(configure: s =>
        {
            s.AddSingleton(feed);
            s.AddServerService<IFeedApi, FeedApi>(Options);
        });
        return (Client(server.Http(), messagePack), server, null);
    }

    private static IFeedApi Client(HttpClient http, bool messagePack)
    {
        http.BaseAddress = new Uri("http://localhost/");
        return ClientApp.Resolve<IFeedApi>(services =>
        {
            services.Add(http);
            if (messagePack)
            {
                services.AddServerClient<IFeedApi>(static o => o.UseMessagePack());
            }
            else
            {
                services.AddServerClient<IFeedApi>();
            }
        });
    }

    [Fact]
    public void A_streaming_query_is_marked_as_a_stream()
    {
        Assert.True(FeedApiOperations.TailAsync.IsStream);
        Assert.True(FeedApiOperations.TailAsync.IsQuery);
        Assert.False(WeatherApiOperations.GetForecastAsync.IsStream);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Items_arrive_in_order_and_before_the_stream_ends(bool wasi, bool messagePack)
    {
        var feed = new FeedApi { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var (api, server, _) = await Start(feed, wasi, messagePack);
        await using var _ = server;

        var seen = new List<FeedItem>();
        await foreach (var item in api.TailAsync(5, null, None))
        {
            seen.Add(item);

            // The server holds after the first item, so the client has it while the call still runs.
            feed.Hold.TrySetResult();
        }

        Assert.Equal(Enumerable.Range(1, 5).Select(i => new FeedItem(i, $"Item {i}\nnext line")), seen);
        Assert.Equal(1, feed.Calls);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task An_empty_stream_and_a_large_one_round_trip(bool wasi, bool messagePack)
    {
        var (api, server, _) = await Start(new FeedApi(), wasi, messagePack);
        await using var _ = server;

        Assert.Empty(await ToList(api.TailAsync(0, null, None)));
        var many = await ToList(api.TailAsync(3000, null, None));
        Assert.Equal(Enumerable.Range(1, 3000), many.Select(static i => i.Id));
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task An_error_mid_stream_follows_the_items_before_it_and_hides_unexpected_exceptions(bool wasi, bool messagePack)
    {
        var (api, server, _) = await Start(new FeedApi(), wasi, messagePack);
        await using var _ = server;

        var seen = new List<int>();
        var e = await Assert.ThrowsAsync<ServerFunctionException>(async () =>
        {
            await foreach (var item in api.TailAsync(3, "gone", None))
            {
                seen.Add(item.Id);
            }
        });
        Assert.Equal(ServerFunctionError.NotFound, e.Error);
        Assert.Equal("The feed is gone.", e.Message);
        Assert.Equal([1, 2, 3], seen);

        seen.Clear();
        e = await Assert.ThrowsAsync<ServerFunctionException>(async () =>
        {
            await foreach (var item in api.TailAsync(2, "crash", None))
            {
                seen.Add(item.Id);
            }
        });
        Assert.Equal(ServerFunctionError.Failed, e.Error);
        Assert.DoesNotContain("secret", e.Message, StringComparison.Ordinal);
        Assert.Equal([1, 2], seen);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task An_error_before_the_first_item_is_an_ordinary_error_response(bool wasi, bool messagePack)
    {
        var (api, server, _) = await Start(new FeedApi(), wasi, messagePack);
        await using var _ = server;

        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => ToList(api.TailAsync(3, "before", None)));
        Assert.Equal(ServerFunctionError.NotFound, e.Error);
        Assert.Equal(404, e.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Cancelling_or_leaving_the_enumeration_cancels_the_server_call(bool wasi, bool messagePack)
    {
        var feed = new FeedApi { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var (api, server, _) = await Start(feed, wasi, messagePack);
        await using var _ = server;

        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in api.TailAsync(5, null, cts.Token))
            {
                cts.Cancel();
            }
        });
        await feed.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));

        feed = new FeedApi { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        (api, var second, var unused) = await Start(feed, wasi, messagePack);
        await using var __ = second;
        await foreach (var item in api.TailAsync(5, null, None))
        {
            Assert.Equal(1, item.Id);
            break;
        }

        await feed.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Server_filters_run_for_a_stream(bool wasi, bool messagePack)
    {
        var filter = new CountingFilter();
        var (api, server, _) = await Start(new FeedApi(), wasi, messagePack, filter);
        await using var _ = server;

        Assert.Equal(2, (await ToList(api.TailAsync(2, null, None))).Count);
        Assert.Equal(["feed-api.tail"], filter.Seen);
    }

    [Fact]
    public async Task A_server_rendered_component_enumerates_the_implementation_directly()
    {
        var feed = new FeedApi();
        await using var server = await TestApp.StartAsync(configure: s =>
        {
            s.AddSingleton(feed);
            s.AddServerService<IFeedApi, FeedApi>(static o => o.AllowAnonymous());
        });
        var (api, scope) = server.Direct<IFeedApi>();
        using var _ = scope;

        Assert.Equal([1, 2, 3], (await ToList(api.TailAsync(3, null, None))).Select(static i => i.Id));
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => ToList(api.TailAsync(1, "crash", None)));
        Assert.Equal(ServerFunctionError.Failed, e.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stream_that_ends_without_its_end_frame_is_an_invalid_response(bool messagePack)
    {
        using var client = FakeClient(_ => Frames(messagePack, ["a", "b"], end: false));

        var seen = new List<string>();
        var e = await Assert.ThrowsAsync<ServerFunctionException>(async () =>
        {
            await foreach (var item in Stream(client, messagePack))
            {
                seen.Add(item);
            }
        });
        Assert.Equal(ServerFunctionError.InvalidResponse, e.Error);
        Assert.Equal(["a", "b"], seen);

        using var complete = FakeClient(_ => Frames(messagePack, ["a", "b"], end: true));
        Assert.Equal(["a", "b"], await ToList(Stream(complete, messagePack)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stream_is_retried_before_its_first_item_and_never_after_it(bool messagePack)
    {
        var sent = 0;
        using var client = FakeClient(_ => ++sent switch
        {
            1 => throw new HttpRequestException("Connection reset"),
            2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new ByteArrayContent([]) },
            _ => Frames(messagePack, ["a"], end: true),
        }, Retry());
        Assert.Equal(["a"], await ToList(Stream(client, messagePack)));
        Assert.Equal(3, sent);

        // The connection drops after the first item: the caller already has it, so the call fails instead of repeating it.
        sent = 0;
        using var lost = FakeClient(_ =>
        {
            sent++;
            return Frames(messagePack, ["a"], end: false, thenFail: true);
        }, Retry());
        var seen = new List<string>();
        var e = await Assert.ThrowsAsync<ServerFunctionException>(async () =>
        {
            await foreach (var item in Stream(lost, messagePack))
            {
                seen.Add(item);
            }
        });
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);
        Assert.Equal(["a"], seen);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task A_stream_has_no_idempotency_key_and_client_filters_see_it_start()
    {
        var started = new List<bool>();
        HttpRequestMessage? request = null;
        using var client = FakeClient(r =>
        {
            request = r;
            return Frames(false, ["a"], end: true);
        }, new StartedFilter(started));

        Assert.Equal(["a"], await ToList(Stream(client, false)));
        Assert.False(request!.Headers.Contains(ServerOperation.IdempotencyKeyHeader));
        Assert.Equal("application/x-ndjson", request.Headers.Accept.Single().MediaType);
        Assert.Equal([false, true], started);
    }

    private static readonly ServerOperation<IAsyncEnumerable<string>> Words =
        new("t.words", "/api/fn/t.words", ServerMethod.Get, idempotent: true, transfer: false, "t.words@1", [], resultNullable: false, invalidates: null, retries: -1, stream: true);

    private static IAsyncEnumerable<string> Stream(ServerClient client, bool messagePack) =>
        client.StreamAsync(Words, messagePack ? new StringPack() : ServerCodec.Json<string>(ApiJson.Default), "api/fn/t.words", None);

    private static ServerClient FakeClient(Func<HttpRequestMessage, HttpResponseMessage> respond, params IServerClientFilter[] filters) =>
        new(new HttpClient(new Handler(respond)), "http://localhost/", filters);

    private static ServerRetryFilter Retry() => new() { Delay = static (_, _) => Task.CompletedTask };

    private static HttpResponseMessage Frames(bool messagePack, string[] items, bool end, bool thenFail = false)
    {
        var body = new List<byte>();
        foreach (var item in items)
        {
            if (messagePack)
            {
                body.AddRange([0x92, 0x00]);
                body.AddRange(new StringPack().Serialize(item));
            }
            else
            {
                body.AddRange(Encoding.UTF8.GetBytes($$"""{"item":"{{item}}"}""" + "\n"));
            }
        }

        if (end)
        {
            body.AddRange(messagePack ? [0x91, 0x02] : Encoding.UTF8.GetBytes("{\"end\":true}\n"));
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new FrameStream(body.ToArray(), thenFail)) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(messagePack ? "application/vnd.msgpack" : "application/x-ndjson");
        response.Headers.Add(ServerOperation.SignatureHeader, Words.Signature);
        return response;
    }

    private static async Task<List<T>> ToList<T>(IAsyncEnumerable<T> items)
    {
        var list = new List<T>();
        await foreach (var item in items)
        {
            list.Add(item);
        }

        return list;
    }

    private sealed class StringPack : MessagePackServerCodec<string>
    {
        protected override string Read(ref MessagePackReader reader) => reader.ReadString()!;

        protected override void Write(ref MessagePackWriter writer, string value) => writer.Write(value);
    }

    /// <summary>A body that returns its bytes a few at a time, then ends or drops the connection.</summary>
    private sealed class FrameStream(byte[] data, bool fail) : Stream
    {
        private int position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position == data.Length)
            {
                return fail ? throw new IOException("Connection reset.") : 0;
            }

            var n = Math.Min(Math.Min(count, 3), data.Length - position);
            Array.Copy(data, position, buffer, offset, n);
            position += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StartedFilter(List<bool> started) : IServerClientFilter
    {
        public async Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            started.Add(context.HasResult);
            await next(context);
            started.Add(context.HasResult);
        }
    }

    private sealed class CountingFilter : IServerFunctionFilter
    {
        public List<string> Seen { get; } = [];

        public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
        {
            Seen.Add(context.Operation.Id);
            await next(context);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class HostHandler(ServerFunctionHost host) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await host.TryHandleAsync(request, null, cancellationToken) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
