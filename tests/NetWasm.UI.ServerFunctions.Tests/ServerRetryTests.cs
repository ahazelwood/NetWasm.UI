using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.Testing;

namespace NetWasm.UI.ServerFunctions.Tests;

/// <summary>Client filters, retries with backoff, and idempotency keys deduped by the server on both hosts.</summary>
public sealed class ServerRetryTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly ServerOperation<WeatherForecast[]> Forecast = WeatherApiOperations.GetForecastAsync;
    private static readonly ServerCodec<WeatherForecast[]> ForecastCodec = ServerCodec.Json<WeatherForecast[]>(ApiJson.Default);
    private static readonly ServerOperation<ServerVoid> Save = new("t.save", "/api/fn/t.save", ServerMethod.Put, "t.save@1", []) { Idempotent = true };
    private static readonly ServerOperation<ServerVoid> Send = new("t.send", "/api/fn/t.send", ServerMethod.Post, "t.send@1", []);

    [Fact]
    public async Task A_query_is_retried_twice_on_unavailable_with_growing_jittered_delays()
    {
        var delays = new List<TimeSpan>();
        var sent = 0;
        using var client = Client(_ => ++sent < 3 ? Status(503) : Json("[]"), Retry(delays, random: 0));

        Assert.Empty(await Get(client));
        Assert.Equal(3, sent);
        Assert.Equal([TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)], delays);

        sent = 0;
        delays.Clear();
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => Get(Client(_ => { sent++; return Status(503); }, Retry(delays, random: ulong.MaxValue))));
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);
        Assert.Equal(3, sent);
        Assert.All(delays.Zip([200, 400]), d => Assert.Equal(d.Second, d.First.TotalMilliseconds));
    }

    [Fact]
    public void The_backoff_doubles_up_to_the_maximum_and_jitter_keeps_it_between_half_and_all_of_it()
    {
        var filter = new ServerRetryFilter { MaxRetries = 10 };
        var unavailable = new ServerFunctionException(ServerFunctionError.Unavailable, "x");
        int[] caps = [200, 400, 800, 1600, 2000, 2000];
        for (var attempt = 0; attempt < caps.Length; attempt++)
        {
            for (var i = 0; i < 50; i++)
            {
                Assert.True(filter.ShouldRetry(Forecast, unavailable, attempt, out var delay));
                Assert.InRange(delay, caps[attempt] / 2, caps[attempt]);
            }
        }
    }

    [Theory]
    [InlineData(400, "InvalidArgument")]
    [InlineData(401, "Unauthenticated")]
    [InlineData(403, "Forbidden")]
    [InlineData(404, "NotFound")]
    [InlineData(409, "Conflict")]
    [InlineData(409, "Other")]
    [InlineData(500, "Failed")]
    public async Task Client_errors_conflicts_mismatches_and_server_failures_are_never_retried(int status, string error)
    {
        var sent = 0;
        using var client = Client(_ => { sent++; return Error(status, error); }, Retry([]));

        await Assert.ThrowsAnyAsync<ServerFunctionException>(() => Get(client));
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task Cancellation_is_never_retried()
    {
        using var cts = new CancellationTokenSource();
        var sent = 0;
        using var client = Client(_ =>
        {
            sent++;
            cts.Cancel();
            throw new TaskCanceledException();
        }, Retry([]));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", cts.Token));
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task Retry_After_replaces_the_backoff_and_one_that_is_too_long_ends_the_retries()
    {
        var delays = new List<TimeSpan>();
        var sent = 0;
        using var client = Client(_ => ++sent == 1 ? Status(503, retryAfter: "3") : Json("[]"), Retry(delays));
        await Get(client);
        Assert.Equal([TimeSpan.FromSeconds(3)], delays);

        sent = 0;
        delays.Clear();
        using var tooLong = Client(_ => { sent++; return Status(503, retryAfter: "60"); }, Retry(delays));
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => Get(tooLong));
        Assert.Equal(TimeSpan.FromSeconds(60), e.RetryAfter);
        Assert.Equal(1, sent);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task The_operation_retries_override_the_filter_and_zero_disables_them()
    {
        var none = new ServerOperation<WeatherForecast[]>("t.get", "/api/fn/t.get", ServerMethod.Get, Forecast.Signature, []) { Idempotent = true, Retries = 0 };
        var five = new ServerOperation<WeatherForecast[]>("t.get", "/api/fn/t.get", ServerMethod.Get, Forecast.Signature, []) { Idempotent = true, Retries = 5 };
        Assert.Equal(0, none.Retries);
        Assert.Null(Forecast.Retries);

        var sent = 0;
        using var client = Client(_ => { sent++; return Status(503); }, Retry([]));
        await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(none, ForecastCodec, "t", None));
        Assert.Equal(1, sent);

        sent = 0;
        await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(five, ForecastCodec, "t", None));
        Assert.Equal(6, sent);
    }

    [Fact]
    public async Task An_idempotent_command_keeps_its_key_across_retries_and_gets_a_new_one_per_call()
    {
        var keys = new List<string>();
        var sent = 0;
        using var client = Client(request =>
        {
            keys.Add(request.Headers.GetValues(ServerOperation.IdempotencyKeyHeader).Single());
            return ++sent switch
            {
                1 => throw new HttpRequestException("Connection reset"),
                2 => Error(409, "InProgress", Save.Signature),
                _ => Status(204, signature: Save.Signature),
            };
        }, Retry([]));

        await Put(client, Save);
        Assert.Equal(3, keys.Count);
        Assert.Single(keys.Distinct());
        Assert.Matches("^[0-9a-f]{32}$", keys[0]);

        await Put(client, Save);
        Assert.NotEqual(keys[0], keys[3]);
    }

    [Fact]
    public async Task Non_idempotent_commands_have_no_key_and_are_never_retried_and_queries_have_no_key()
    {
        var sent = new List<HttpRequestMessage>();
        using var client = Client(request => { sent.Add(request); return Status(503); }, Retry([]));

        await Assert.ThrowsAsync<ServerFunctionException>(() => Put(client, Send));
        Assert.Single(sent);
        Assert.False(sent[0].Headers.Contains(ServerOperation.IdempotencyKeyHeader));

        sent.Clear();
        await Assert.ThrowsAsync<ServerFunctionException>(() => Get(client));
        Assert.Equal(3, sent.Count);
        Assert.All(sent, r => Assert.False(r.Headers.Contains(ServerOperation.IdempotencyKeyHeader)));
    }

    [Fact]
    public async Task In_progress_is_told_apart_from_conflict_and_contract_mismatch()
    {
        foreach (var (error, expected) in new[] { ("InProgress", ServerFunctionError.InProgress), ("Conflict", ServerFunctionError.Conflict), ("ContractMismatch", ServerFunctionError.ContractMismatch) })
        {
            using var client = Client(_ => Error(409, error, Save.Signature, retryAfter: "1"), []);
            var e = await Assert.ThrowsAnyAsync<ServerFunctionException>(() => Put(client, Save));
            Assert.Equal(expected, e.Error);
            Assert.Equal(expected == ServerFunctionError.InProgress ? TimeSpan.FromSeconds(1) : null, e.RetryAfter);
        }
    }

    [Fact]
    public async Task Filters_see_every_try_add_headers_and_can_answer_without_the_server()
    {
        var seen = new List<string>();
        var sent = 0;
        var log = new LogFilter(seen);
        using var client = Client(request =>
        {
            seen.Add("send " + request.Headers.GetValues("Authorization").Single());
            return ++sent == 1 ? Status(503) : Json("[]");
        }, Retry([]), log);

        Assert.Empty(await Get(client));
        Assert.Equal(["before 0", "send Bearer 0", "error 0 Unavailable", "before 1", "send Bearer 1", "after 1"], seen);

        var mock = new WeatherForecast[] { new(new DateOnly(2025, 1, 1), 3, "Mild") };
        using var mocked = Client(_ => throw new InvalidOperationException("The server is not called."), new MockFilter(mock));
        Assert.Same(mock, await Get(mocked));

        using var broken = Client(_ => Json("[]"), new MockFilter(null, skip: true));
        Assert.Contains("without calling next", (await Assert.ThrowsAsync<InvalidOperationException>(() => Get(broken))).Message);
    }

    [Fact]
    public async Task A_client_without_filters_does_not_retry_and_the_default_client_does()
    {
        var sent = 0;
        using var bare = Client(_ => { sent++; return Status(503); });
        await Assert.ThrowsAsync<ServerFunctionException>(() => Get(bare));
        Assert.Equal(1, sent);

        using var defaults = new ServerClient(new HttpClient(), "http://localhost/");
        Assert.Same(ServerRetryFilter.Default, Assert.Single(defaults.Filters));
    }

    [Fact]
    public async Task Registration_options_order_the_filters_and_the_generated_proxy_runs_them()
    {
        var seen = new List<string>();
        var sent = 0;
        var http = new HttpClient(new Handler(_ => ++sent == 1 ? Status(502) : Json("[]")));
        var retry = Retry([]);
        var log = new LogFilter(seen);
        var api = ClientApp.Resolve<IWeatherApi>(s =>
        {
            s.Add(http);
            s.AddServerClient<IWeatherApi>(o => o.UseRetries(retry).AddFilter(log));
        });

        Assert.Empty(await api.GetForecastAsync(None));
        Assert.Equal(2, sent);
        Assert.Equal(["before 0", "error 0 Unavailable", "before 1", "after 1"], seen);

        sent = 0;
        var noRetries = ClientApp.Resolve<IWeatherApi>(s =>
        {
            s.Add(http);
            s.AddServerClient<IWeatherApi>(o => o.UseRetries(null));
        });
        await Assert.ThrowsAsync<ServerFunctionException>(() => noRetries.GetForecastAsync(None));
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task The_documented_auth_header_filter_sends_the_current_token_with_every_try()
    {
        var tokens = new List<string>();
        var current = "a";
        var sent = 0;
        var http = new HttpClient(new Handler(request =>
        {
            tokens.Add(request.Headers.Authorization!.ToString());
            return ++sent == 1 ? Status(503) : Json("[]");
        }));
        var api = ClientApp.Resolve<IWeatherApi>(s =>
        {
            s.Add(http);
            s.AddServerClient<IWeatherApi>(o => o.UseRetries(Retry([])).AddFilter(new AuthHeaderFilter(() => current)));
        });

        Assert.Empty(await api.GetForecastAsync(None));
        current = "b";
        Assert.Empty(await api.GetForecastAsync(None));
        Assert.Equal(["Bearer a", "Bearer a", "Bearer b"], tokens);
    }

    [Fact]
    public async Task A_filter_can_send_the_apps_version_and_look_for_a_new_one_when_an_operation_has_changed()
    {
        using var page = TestRenderer.Render(new Blank());
        var versions = new List<string>();
        var error = "NotFound";
        using var client = Client(request =>
        {
            versions.Add(request.Headers.GetValues("X-App-Version").Single());
            return Error(error == "NotFound" ? 404 : 409, error);
        }, Retry([]), new VersionFilter());

        page.DeployNewVersion();
        await Assert.ThrowsAsync<ServerFunctionException>(() => Get(client));
        Assert.False(AppVersion.UpdateAvailable.Value);

        error = "ContractMismatch";
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => Get(client));
        Assert.Equal(ServerFunctionError.ContractMismatch, e.Error);
        Assert.True(AppVersion.UpdateAvailable.Value);
        Assert.Equal([AppVersion.Name!, AppVersion.Name!], versions);
    }

    [Fact]
    public void Options_replace_remove_and_restore_the_retry_filter()
    {
        var options = Options(static _ => { });
        Assert.Same(ServerRetryFilter.Default, Assert.Single(options.Filters));

        var log = new LogFilter([]);
        var custom = new ServerRetryFilter { MaxRetries = 4 };
        options = Options(o => o.AddFilter(log).UseRetries(custom));
        Assert.Equal<IServerClientFilter>([custom, log], options.Filters);

        options = Options(o => o.AddFilter(log).UseRetries(null));
        Assert.Equal<IServerClientFilter>([log], options.Filters);

        options = Options(o => o.UseRetries(null).AddFilter(log).UseRetries(custom));
        Assert.Equal<IServerClientFilter>([custom, log], options.Filters);

        static ServerClientOptions Options(Action<ServerClientOptions> configure) => ServerClientOptions.Create(configure, ServerFormat.Json, jsonContext: false, ServerRetryFilter.Default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_retried_command_whose_response_was_lost_runs_once_and_gets_the_first_result(bool wasi)
    {
        await using var server = wasi ? null : await TestApp.StartAsync();
        var calls = new Calls();
        HttpMessageHandler inner = wasi ? new HostHandler(Host(new NotesApi(calls)), null) : server!.App.GetTestServer().CreateHandler();
        var keys = new List<string>();
        var lose = new LoseFirstResponse(inner, keys);
        var api = ClientApp.Resolve<INotesApi>(s =>
        {
            s.Add(new HttpClient(lose) { BaseAddress = new Uri("http://localhost/") });
            s.AddServerClient<INotesApi>(o => o.UseRetries(Retry([])));
        });

        // Without the key the second try would see version 2 and fail with a conflict.
        var updated = await api.UpdateAsync(1, new EditNote("Oat milk", NoteKind.Todo, 1), None);
        Assert.Equal(new Note(1, "Oat milk", NoteKind.Todo, 2), updated);
        Assert.Equal(2, lose.Sent);
        Assert.Single(keys.Distinct());
        Assert.Equal(1, (wasi ? calls : server!.Calls)[nameof(INotesApi.UpdateAsync)]);
        Assert.Equal("true", lose.LastReplay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_server_replays_refuses_other_arguments_and_reports_a_running_key(bool wasi)
    {
        await using var server = wasi ? null : await TestApp.StartAsync();
        var calls = new Calls();
        var host = wasi ? Host(new NotesApi(calls)) : null;
        using var http = wasi ? new HttpClient(new HostHandler(host!, null)) : server!.Http();
        var store = wasi ? host!.IdempotencyStore! : server!.App.Services.GetRequiredService<IServerIdempotencyStore>();
        Assert.IsType<InMemoryServerIdempotencyStore>(store);
        int Updates() => (wasi ? calls : server!.Calls)[nameof(INotesApi.UpdateAsync)];

        var (status, body, response) = await PutNote(http, "k1", "Oat milk");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(response.Headers.Contains("NwUi-Idempotent-Replay"));

        var (again, replayed, replay) = await PutNote(http, "k1", "Oat milk");
        Assert.Equal(HttpStatusCode.OK, again);
        Assert.Equal(body, replayed);
        Assert.Equal("true", replay.Headers.GetValues("NwUi-Idempotent-Replay").Single());
        Assert.Equal(1, Updates());

        (status, body, _) = await PutNote(http, "k1", "Soy milk");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("other arguments", body);

        (status, body, _) = await PutNote(http, new string('x', 129), "Oat milk");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("printable ASCII", body);

        // A conflict (409, below 500) is stored and replayed like a success.
        (status, body, _) = await PutNote(http, "k2", "Rice milk");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("\"error\":\"Conflict\"", body);
        (status, _, response) = await PutNote(http, "k2", "Rice milk");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.True(response.Headers.Contains("NwUi-Idempotent-Replay"));
        Assert.Equal(2, Updates());

        // Without a key (a hand-written client) nothing is deduped.
        (status, _, _) = await PutNote(http, null, "Oat milk");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(3, Updates());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_duplicate_of_a_running_request_gets_in_progress_with_retry_after(bool wasi)
    {
        var gate = new Gate();
        await using var server = wasi ? null : await TestApp.StartAsync(notes: o => o.AllowAnonymous().AddFilter(gate));
        var calls = new Calls();
        var host = wasi ? Host(new NotesApi(calls), o => o.AllowAnonymous().AddFilter(gate)) : null;
        using var http = wasi ? new HttpClient(new HostHandler(host!, null)) : server!.Http();

        var first = PutNote(http, "k1", "Oat milk");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var (status, body, response) = await PutNote(http, "k1", "Oat milk");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("\"error\":\"InProgress\"", body);
        Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.RetryAfter!.Delta);

        gate.Release.SetResult();
        Assert.Equal(HttpStatusCode.OK, (await first).Status);
        Assert.Equal(1, (wasi ? calls : server!.Calls)[nameof(INotesApi.UpdateAsync)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_server_failure_releases_the_key_so_the_retry_runs_again(bool wasi)
    {
        var fail = new FailOnce();
        await using var server = wasi ? null : await TestApp.StartAsync(notes: o => o.AllowAnonymous().AddFilter(fail));
        var calls = new Calls();
        var host = wasi ? Host(new NotesApi(calls), o => o.AllowAnonymous().AddFilter(fail)) : null;
        using var http = wasi ? new HttpClient(new HostHandler(host!, null)) : server!.Http();

        var (status, body, _) = await PutNote(http, "k1", "Oat milk");
        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("\"error\":\"Failed\"", body);

        (status, _, var response) = await PutNote(http, "k1", "Oat milk");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(response.Headers.Contains("NwUi-Idempotent-Replay"));
        Assert.Equal(1, (wasi ? calls : server!.Calls)[nameof(INotesApi.UpdateAsync)]);
    }

    [Fact]
    public async Task Keys_are_scoped_by_user_and_a_host_without_a_store_does_not_dedupe()
    {
        var calls = new Calls();
        var host = Host(new NotesApi(calls));
        using var ada = new HttpClient(new HostHandler(host, User("ada")));
        using var bob = new HttpClient(new HostHandler(host, User("bob")));

        Assert.Equal(HttpStatusCode.OK, (await PutNote(ada, "same", "Oat milk")).Status);
        var (status, _, response) = await PutNote(bob, "same", "Oat milk");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.False(response.Headers.Contains("NwUi-Idempotent-Replay"));
        Assert.Equal(2, calls[nameof(INotesApi.UpdateAsync)]);

        host.IdempotencyStore = null;
        Assert.Equal(HttpStatusCode.Conflict, (await PutNote(ada, "same", "Oat milk")).Status);
        Assert.Equal(3, calls[nameof(INotesApi.UpdateAsync)]);

        static ClaimsPrincipal User(string name) => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, name)], "Test"));
    }

    [Fact]
    public async Task The_memory_store_forgets_responses_after_their_time_to_live_and_stops_tracking_when_full()
    {
        var now = 0L;
        var store = new InMemoryServerIdempotencyStore(TimeSpan.FromSeconds(10), maxEntries: 2) { Clock = () => now };
        var a = new ServerIdempotencyKey("u", "op", "a");
        var response = new ServerStoredResponse(200, "application/json", new byte[] { 1 });

        var token = await Claim(a);
        Assert.Null((await store.TryBeginAsync(a, 7, None)).Entry!.Response);
        await store.CompleteAsync(a, token, response, None);
        now = 9_999;
        var entry = (await store.TryBeginAsync(a, 7, None)).Entry;
        Assert.Same(response, entry!.Response);
        Assert.Equal(7, entry.Fingerprint);

        now = 10_000;
        await store.ReleaseAsync(a, await Claim(a), None);
        Assert.Equal(0, store.Count);

        await Claim(new("u", "op", "1"));
        await Claim(new("u", "op", "2"));
        await Claim(new("u", "op", "3"));
        Assert.Equal(2, store.Count);
        await Claim(new("u", "op", "3"));

        Assert.NotEqual(new ServerIdempotencyKey("u", "op", "1"), new ServerIdempotencyKey("v", "op", "1"));
        Assert.NotEqual(new ServerIdempotencyKey("u", "op", "1"), new ServerIdempotencyKey("u", "op2", "1"));

        async Task<string> Claim(ServerIdempotencyKey key)
        {
            var claim = await store.TryBeginAsync(key, 7, None);
            Assert.Null(claim.Entry);
            return claim.Token!;
        }
    }

    [Fact]
    public async Task A_request_that_outlives_its_claim_does_not_touch_the_next_ones()
    {
        var now = 0L;
        var store = new InMemoryServerIdempotencyStore(TimeSpan.FromSeconds(10)) { Clock = () => now };
        var key = new ServerIdempotencyKey("u", "op", "a");
        var late = new ServerStoredResponse(200, null, default);
        var current = new ServerStoredResponse(200, null, default);

        var first = (await store.TryBeginAsync(key, 7, None)).Token!;
        now = 10_000;
        var second = (await store.TryBeginAsync(key, 7, None)).Token!;
        Assert.NotEqual(first, second);

        await store.ReleaseAsync(key, first, None);
        await store.CompleteAsync(key, first, late, None);
        Assert.Null((await store.TryBeginAsync(key, 7, None)).Entry!.Response);

        await store.CompleteAsync(key, second, current, None);
        await store.ReleaseAsync(key, first, None);
        Assert.Same(current, (await store.TryBeginAsync(key, 7, None)).Entry!.Response);
    }

    private static Task<WeatherForecast[]> Get(ServerClient client) => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", None);

    private static Task<ServerVoid> Put(ServerClient client, ServerOperation<ServerVoid> operation) =>
        client.SendAsync<ServerVoid, ServerVoid>(operation, JsonVoidCodec.Instance, "t", null, default, operation.Idempotent ? ServerClient.NewIdempotencyKey() : null, None);

    private static async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> PutNote(HttpClient http, string? key, string text)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri("http://localhost/api/notes/1"));
        request.Headers.Add(ServerOperation.SignatureHeader, NotesApiOperations.UpdateAsync.Signature);
        if (key is not null)
        {
            request.Headers.Add(ServerOperation.IdempotencyKeyHeader, key);
        }

        request.Content = new StringContent($$$"""{"note":{"text":"{{{text}}}","kind":1,"version":1}}""", Encoding.UTF8, "application/json");
        var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    private static ServerFunctionHost Host(NotesApi notes, Action<ServerServiceOptions>? options = null)
    {
        var host = new ServerFunctionHost();
        host.Add<INotesApi, NotesApi>(() => notes, options ?? (static o => o.AllowAnonymous()));
        return host;
    }

    private static ServerRetryFilter Retry(List<TimeSpan> delays, ulong? random = null) => new()
    {
        Delay = (delay, _) =>
        {
            delays.Add(TimeSpan.FromMilliseconds(delay));
            return Task.CompletedTask;
        },
        Random = random is { } r ? () => r : null,
    };

    private static ServerClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, params IServerClientFilter[] filters) =>
        new(new HttpClient(new Handler(respond)), "http://localhost/", filters);

    private static HttpResponseMessage Json(string body) => Respond(200, body, Forecast.Signature);

    private static HttpResponseMessage Status(int status, string? retryAfter = null, string? signature = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) };
        if (signature is not null)
        {
            response.Headers.Add(ServerOperation.SignatureHeader, signature);
        }

        if (retryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        }

        return response;
    }

    private static HttpResponseMessage Error(int status, string error, string? signature = null, string? retryAfter = null)
    {
        var response = Respond(status, $$"""{"error":"{{error}}","message":"No."}""", signature ?? Forecast.Signature);
        if (retryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        }

        return response;
    }

    private static HttpResponseMessage Respond(int status, string body, string signature)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8) };
        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        response.Headers.Add(ServerOperation.SignatureHeader, signature);
        return response;
    }

    private sealed class LogFilter(List<string> seen) : IServerClientFilter
    {
        public async Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            seen.Add("before " + context.Attempt);
            context.SetHeader("Authorization", "Bearer 0");
            context.SetHeader("Authorization", "Bearer " + context.Attempt);
            try
            {
                await next(context);
                seen.Add("after " + context.Attempt);
            }
            catch (ServerFunctionException e)
            {
                seen.Add("error " + context.Attempt + " " + e.Error);
                throw;
            }
        }
    }

    // Copied into docs/server-functions.md, "Client filters".
    public sealed class AuthHeaderFilter(Func<string> token) : IServerClientFilter
    {
        public Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            context.SetHeader("Authorization", "Bearer " + token());
            return next(context);
        }
    }

    // Copied into docs/server-functions.md, "Send the app's version with each call".
    public sealed class VersionFilter : IServerClientFilter
    {
        public async Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            context.SetHeader("X-App-Version", AppVersion.Name ?? "development");
            try
            {
                await next(context);
            }
            catch (ServerFunctionException e) when (e.Error == ServerFunctionError.ContractMismatch)
            {
                await AppVersion.CheckAsync();      // sets UpdateAvailable, for a notice
                throw;
            }
        }
    }

    private sealed class Blank : Component
    {
        protected override Node Build() => Html.P("page");
    }

    private sealed class MockFilter(object? result, bool skip = false) : IServerClientFilter
    {
        public Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            if (!skip)
            {
                context.Result = result;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class Gate : IServerFunctionFilter
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
        {
            Entered.TrySetResult();
            await Release.Task;
            await next(context);
        }
    }

    private sealed class FailOnce : IServerFunctionFilter
    {
        private int calls;

        public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("Database down.");
            }

            await next(context);
        }
    }

    // Runs the request on the server, then drops its response the first time, as a connection reset would.
    private sealed class LoseFirstResponse(HttpMessageHandler inner, List<string> keys) : DelegatingHandler(inner)
    {
        public int Sent { get; private set; }

        public string? LastReplay { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.TryGetValues(ServerOperation.IdempotencyKeyHeader, out var key))
            {
                keys.Add(key.Single());
            }

            var response = await base.SendAsync(request, cancellationToken);
            LastReplay = response.Headers.TryGetValues("NwUi-Idempotent-Replay", out var replay) ? replay.Single() : null;
            if (++Sent == 1)
            {
                response.Dispose();
                throw new HttpRequestException("The connection was reset.");
            }

            return response;
        }
    }

    private sealed class HostHandler(ServerFunctionHost host, ClaimsPrincipal? user) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await host.TryHandleAsync(request, user, cancellationToken) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
