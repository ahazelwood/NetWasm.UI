using System.IO.Pipelines;
using System.Net;
using System.Text;
using NetWasm.Browser;

namespace NetWasm.UI.ServerFunctions.Tests;

// The browser transport: ServerClient over an IFetchClient, as in the Wasm, where Fetch.Default sends it with fetch().
public sealed class ServerFetchTransportTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly ServerOperation<WeatherForecast[]> Forecast = WeatherApiOperations.GetForecastAsync;
    private static readonly ServerCodec<WeatherForecast[]> ForecastCodec = ServerCodec.Json<WeatherForecast[]>(ApiJson.Default);
    private static readonly ServerOperation<ServerVoid> Save =
        new("t.save", "/api/fn/t.save", ServerMethod.Put, idempotent: true, transfer: false, "t.save@1", [], resultNullable: false, invalidates: null);
    private static readonly ServerOperation<IAsyncEnumerable<string>> Words =
        new("t.words", "/api/fn/t.words", ServerMethod.Get, idempotent: true, transfer: false, "t.words@1", [], resultNullable: false, invalidates: null, retries: -1, stream: true);

    [Fact]
    public async Task A_command_is_sent_with_its_method_URL_headers_and_body_and_the_browser_defaults_for_cache_and_credentials()
    {
        FetchRequest? sent = null;
        var fetch = new FakeFetch((request, _) =>
        {
            sent = request;
            return Respond(204, "", null, Save.Signature);
        });
        using var client = new ServerClient(fetch, "https://example.test/app/", [new HeaderFilter()]);

        var key = ServerClient.NewIdempotencyKey();
        await client.SendAsync(Save, JsonVoidCodec.Instance, "api/fn/t.save", ServerCodec.Json<string>(ApiJson.Default), "Oat milk", key, None);

        Assert.Equal("PUT", sent!.Method);
        Assert.Equal("https://example.test/app/api/fn/t.save", sent.Url);
        Assert.Equal("application/json", sent.Headers["Accept"]);
        Assert.Equal(Save.Signature, sent.Headers[ServerOperation.SignatureHeader]);
        Assert.Equal(key, sent.Headers[ServerOperation.IdempotencyKeyHeader]);
        Assert.Equal("Bearer 0", sent.Headers["Authorization"]);
        Assert.Equal("application/json", sent.Content!.ContentType);
        Assert.Equal("\"Oat milk\"", Encoding.UTF8.GetString(sent.Content.ToByteArray()));

        // The browser's HTTP cache revalidates [Query(HttpCache = …)] results (If-None-Match, 304) as before, and cookies
        // go with same-origin requests.
        Assert.Equal(FetchCache.Default, sent.Cache);
        Assert.Equal(FetchCredentials.SameOrigin, sent.Credentials);
    }

    [Fact]
    public async Task Statuses_and_lowercase_response_headers_from_fetch_are_read_as_from_HttpClient()
    {
        // fetch() returns header names in lowercase, and the media type with its parameters.
        using var ok = new ServerClient(new FakeFetch((_, _) => Respond(200, "[]", "application/json; charset=utf-8", Forecast.Signature)), "http://localhost/");
        Assert.Empty(await ok.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", None));

        using var busy = new ServerClient(
            new FakeFetch((_, _) => Respond(409, "{\"error\":\"InProgress\",\"message\":\"Busy.\"}", "application/json", Save.Signature, retryAfter: "2")),
            "http://localhost/",
            []);
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() =>
            busy.SendAsync<ServerVoid, ServerVoid>(Save, JsonVoidCodec.Instance, "t", null, default, ServerClient.NewIdempotencyKey(), None));
        Assert.Equal(ServerFunctionError.InProgress, e.Error);
        Assert.Equal(TimeSpan.FromSeconds(2), e.RetryAfter);
        Assert.Equal("Busy.", e.Message);
        Assert.Equal(409, e.StatusCode);
    }

    [Fact]
    public async Task Network_errors_and_timeouts_are_unavailable_and_the_callers_token_aborts_the_fetch()
    {
        using var unreachable = new ServerClient(Fails(new FetchException("Failed to fetch")), "http://localhost/", []);
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => unreachable.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", None));
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);

        using var timeout = new ServerClient(Fails(new OperationCanceledException()), "http://localhost/", []);
        e = await Assert.ThrowsAsync<ServerFunctionException>(() => timeout.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", None));
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);

        using var cts = new CancellationTokenSource();
        CancellationToken passed = default;
        using var aborted = new ServerClient(new FakeFetch(async (_, ct) =>
        {
            passed = ct;
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }), "http://localhost/", []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => aborted.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", cts.Token));
        Assert.Equal(cts.Token, passed);
    }

    [Fact]
    public async Task A_stream_yields_each_item_as_the_fetch_body_delivers_it_and_a_dropped_body_is_unavailable()
    {
        var pipe = new Pipe();
        using var client = new ServerClient(
            new FakeFetch((_, _) => Respond(200, new PipeBody(pipe.Reader.AsStream()), "application/x-ndjson", Words.Signature)),
            "http://localhost/",
            []);

        await using var items = client.StreamAsync(Words, ServerCodec.Json<string>(ApiJson.Default), "api/fn/t.words", None).GetAsyncEnumerator();
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("{\"item\":\"a\"}\n"));
        Assert.True(await items.MoveNextAsync());
        Assert.Equal("a", items.Current);

        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("{\"item\":\"b\"}\n{\"end\":true}\n"));
        await pipe.Writer.CompleteAsync();
        Assert.True(await items.MoveNextAsync());
        Assert.Equal("b", items.Current);
        Assert.False(await items.MoveNextAsync());

        using var dropped = new ServerClient(
            new FakeFetch((_, _) => Respond(200, new PipeBody(new FailingStream(Encoding.UTF8.GetBytes("{\"item\":\"a\"}\n"))), "application/x-ndjson", Words.Signature)),
            "http://localhost/",
            []);
        var seen = new List<string>();
        var e = await Assert.ThrowsAsync<ServerFunctionException>(async () =>
        {
            await foreach (var item in dropped.StreamAsync(Words, ServerCodec.Json<string>(ApiJson.Default), "api/fn/t.words", None))
            {
                seen.Add(item);
            }
        });
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);
        Assert.Equal(["a"], seen);
    }

    [Fact]
    public async Task The_app_uses_a_registered_fetch_client_and_UseServerHttpClient_takes_precedence()
    {
        var urls = new List<string>();
        var fetch = new FakeFetch((request, _) =>
        {
            urls.Add(request.Url);
            return Respond(200, "[]", "application/json", Forecast.Signature);
        });
        await ClientApp.Run<IWeatherApi>(s =>
        {
            s.Add<IFetchClient>(fetch);
            s.AddServerClient<IWeatherApi>();
        }, "http://app.test/base/", static client => client.GetForecastAsync(CancellationToken.None));
        Assert.Equal(["http://app.test/base/api/weatherforecast"], urls);

        var sent = new List<HttpRequestMessage>();
        using var http = new HttpClient(new Handler(request =>
        {
            sent.Add(request);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") };
            response.Headers.Add(ServerOperation.SignatureHeader, Forecast.Signature);
            return response;
        }))
        { BaseAddress = new Uri("http://api.test/v2/") };
        await ClientApp.Run<IWeatherApi>(s =>
        {
            s.Add<IFetchClient>(fetch);
            s.UseServerHttpClient(http);
            s.AddServerClient<IWeatherApi>();
        }, "http://app.test/base/", static client => client.GetForecastAsync(CancellationToken.None));
        Assert.Single(urls);
        Assert.Equal("http://api.test/v2/api/weatherforecast", sent.Single().RequestUri!.AbsoluteUri);
        Assert.Equal(Forecast.Signature, sent[0].Headers.GetValues(ServerOperation.SignatureHeader).Single());
    }

    private static FakeFetch Fails(Exception e) => new((_, _) => Task.FromException<FetchResponse>(e));

    private static FetchResponse Respond(int status, string body, string? contentType, string signature, string? retryAfter = null) =>
        Respond(status, FetchBody.FromText(body), contentType, signature, retryAfter);

    private static FetchResponse Respond(int status, FetchBody body, string? contentType, string signature, string? retryAfter = null)
    {
        var headers = new FetchHeaders();
        headers.Set(ServerOperation.SignatureHeader.ToLowerInvariant(), signature);
        if (contentType is not null)
        {
            headers.Set("content-type", contentType);
        }

        if (retryAfter is not null)
        {
            headers.Set("retry-after", retryAfter);
        }

        return new FetchResponse((HttpStatusCode)status, body, headers, "http://localhost/", false, "");
    }

    private sealed class FakeFetch(Func<FetchRequest, CancellationToken, Task<FetchResponse>> send) : IFetchClient
    {
        public FakeFetch(Func<FetchRequest, CancellationToken, FetchResponse> respond)
            : this((request, ct) => Task.FromResult(respond(request, ct)))
        {
        }

        public Task<FetchResponse> SendAsync(FetchRequest request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    // A body read as a stream, the way fetch.mjs hands NetWasm the chunks of a ReadableStream.
    private sealed class PipeBody(Stream stream) : FetchBody
    {
        protected override Task<string> ReadStringCoreAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        protected override Task<byte[]> ReadBytesCoreAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        protected override Task<Stream> OpenStreamCoreAsync(CancellationToken cancellationToken) => Task.FromResult(stream);

        protected override void Dispose(bool disposing)
        {
            stream.Dispose();
            base.Dispose(disposing);
        }
    }

    // Returns its bytes, then fails the way a dropped fetch body does.
    private sealed class FailingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            Position < Length ? base.Read(buffer, offset, count) : throw new FetchException("network error");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position < Length ? base.ReadAsync(buffer, cancellationToken) : throw new FetchException("network error");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Position < Length ? base.ReadAsync(buffer, offset, count, cancellationToken) : throw new FetchException("network error");
    }

    private sealed class HeaderFilter : IServerClientFilter
    {
        public Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            context.SetHeader("Authorization", "Bearer 0");
            return next(context);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}