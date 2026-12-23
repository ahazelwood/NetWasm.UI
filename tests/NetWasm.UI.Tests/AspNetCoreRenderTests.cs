using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetWasm.UI.AspNetCore;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Concurrent server rendering in ASP.NET Core (issue #196, designs/0002): <c>MapNetWasmUI</c> renders requests
/// concurrently behind a per-app FIFO limit (<see cref="NetWasmUIOptions"/>). Every request names its user in a header;
/// the user's load awaits a barrier the test releases, so the tests control every render without sleeps.
/// </summary>
public class AspNetCoreRenderTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private const string Shell = "<!doctype html><html><body><div id=\"app\"></div></body></html>";

    private static readonly Lazy<string> ClientFolder = new(() =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "nwui-aspnetcore-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "shell.html"), Shell);
        return folder;
    });

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    /// <summary>One request's user and the barrier its loads await.</summary>
    private sealed class UserLoad(string name)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => name;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile bool RootCreated;

        /// <summary>The load awaits its barrier even when the render cancels it.</summary>
        public bool IgnoreCancellation { get; init; }

        public void Release() => release.TrySetResult();

        public async Task<string> LoadAsync(CancellationToken ct)
        {
            Entered.TrySetResult();
            try
            {
                await (IgnoreCancellation ? release.Task : release.Task.WaitAsync(ct));
                return name;
            }
            finally
            {
                Returned.TrySetResult();
            }
        }
    }

    /// <summary>The users of one test, by name; a request without a known user fails.</summary>
    private sealed class Users
    {
        private readonly ConcurrentDictionary<string, UserLoad> users = new();

        public UserLoad Add(string name, bool ignoreCancellation = false)
        {
            var user = new UserLoad(name) { IgnoreCancellation = ignoreCancellation };
            Assert.True(users.TryAdd(name, user));
            return user;
        }

        public UserLoad Get(string name) => users[name];
    }

    // The page: the user's data, or a parent load whose completion mounts a child with a load of its own.
    private static Component Root(string page) => new Lambda(() =>
    {
        var user = Inject<UserLoad>();
        user.RootCreated = true;
        return page switch
        {
            "fail" => throw new InvalidOperationException("boom " + user.Name),
            "forbid" => throw new UnauthorizedAccessException("no " + user.Name),
            "nested" => Nested(user),
            _ => UserData(user),
        };
    });

    private static Node UserData(UserLoad user)
    {
        var data = Resource.Create("user", user.LoadAsync, s => s, s => s);
        return P(Class("user"), Text(() => data.Value ?? "loading"));
    }

    private static Node Nested(UserLoad user)
    {
        var parent = Resource.Create("parent", user.LoadAsync, s => s, s => s);
        return Section(When(
            () => parent.Value is not null,
            () => Div(new Lambda(() =>
            {
                var child = Resource.Create("child", async ct => await user.LoadAsync(ct) + " child", s => s, s => s);
                return P(Class("child"), Text(() => child.Value ?? "loading"));
            })),
            () => P("loading")));
    }

    private static ServerRenderOptions Options(UserLoad user, string page) => new()
    {
        Path = "/" + page,
        Services = new Services().Add(user),
        Timeout = Guard,
    };

    // A host whose endpoint renders Root(page) for the user in the x-user header; x-timeout-ms and x-queue-ms set the
    // render's resource timeout and queue timeout.
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(Users users, Action<NetWasmUIOptions>? limits = null, bool kestrel = false)
    {
        var builder = Builder(kestrel);
        builder.Services.AddNetWasmUI(limits);
        var app = builder.Build();
        app.MapNetWasmUI(() => Root("user"), ClientFolder.Value, (context, options) => Configure(users, context, options));
        await app.StartAsync();
        return (app, Client(app, kestrel));
    }

    // TestServer by default. It ends a response only when the request delegate returns, so a test of what is sent before
    // that (Response.CompleteAsync) runs on Kestrel, on a free loopback port.
    private static WebApplicationBuilder Builder(bool kestrel = false)
    {
        var builder = WebApplication.CreateBuilder();
        if (kestrel)
        {
            builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        }
        else
        {
            builder.WebHost.UseTestServer();
        }

        builder.Logging.ClearProviders();
        return builder;
    }

    // Kestrel reads the next request on a keep-alive connection only once the delegate returns, so each request closes its own.
    private static HttpClient Client(WebApplication app, bool kestrel) =>
        kestrel
            ? new HttpClient { BaseAddress = new Uri(app.Urls.First()), DefaultRequestHeaders = { ConnectionClose = true } }
            : app.GetTestClient();

    private static void Configure(Users users, HttpContext context, ServerRenderOptions options)
    {
        var request = context.Request;
        var user = users.Get(request.Headers["x-user"].ToString());
        options.Services = new Services().Add(user);
        options.Timeout = request.Headers.TryGetValue("x-timeout-ms", out var timeout) ? TimeSpan.FromMilliseconds(int.Parse(timeout!)) : Guard;
        if (request.Headers.TryGetValue("x-queue-ms", out var queue))
        {
            options.QueueTimeout = TimeSpan.FromMilliseconds(int.Parse(queue!));
        }
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartPagesAsync(Users users, Action<NetWasmUIOptions>? limits = null)
    {
        // The page comes from the path: /user, /nested, /fail, /forbid.
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddNetWasmUI(limits);
        var app = builder.Build();
        app.MapNetWasmUI(() => Root(Page()), ClientFolder.Value, (context, options) => Configure(users, context, options));
        await app.StartAsync();
        return (app, app.GetTestClient());

        static string Page() => (Router.Current?.PathName ?? "/").Trim('/');
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string user, string path = "/user", int? timeoutMs = null, int? queueMs = null, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("x-user", user);
        if (timeoutMs is { } timeout)
        {
            request.Headers.Add("x-timeout-ms", timeout.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (queueMs is { } queue)
        {
            request.Headers.Add("x-queue-ms", queue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return client.SendAsync(request, ct);
    }

    private static async Task<string> Get(HttpClient client, string user, string path = "/user", int? timeoutMs = null, int? queueMs = null, CancellationToken ct = default)
    {
        using var response = await Send(client, user, path, timeoutMs, queueMs, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(ct);
    }

    // What the serial renderer writes for the same user, page and path: the reference a concurrent render must match.
    private static async Task<string> Reference(string name, string page = "user")
    {
        var user = new UserLoad(name);
        user.Release();
        var result = await ServerRenderer.RenderAsync(() => Root(page), Options(user, page)).WaitAsync(Guard);
        Assert.True(result.Rendered);
        Assert.False(result.TimedOut);
        return ServerRenderer.InjectIntoPage(Shell, result);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Guard;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "The condition did not become true in time.");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task While_A_awaits_data_B_on_the_same_route_completes_full_SSR_first()
    {
        var referenceA = await Reference("ada");
        var referenceB = await Reference("bob");
        var users = new Users();
        var a = users.Add("ada");
        var b = users.Add("bob");
        var (app, client) = await StartAsync(users);
        await using var _ = app;

        var getA = Get(client, "ada");
        await a.Entered.Task.WaitAsync(Guard);
        var getB = Get(client, "bob");
        b.Release();

        // B completes with its own data while A is still held: renders no longer wait for each other.
        var pageB = await getB.WaitAsync(Guard);
        Assert.False(getA.IsCompleted);
        a.Release();
        var pageA = await getA.WaitAsync(Guard);

        Assert.Equal(referenceB, pageB);
        Assert.Equal(referenceA, pageA);
        Assert.Contains("<p class=\"user\">bob</p>", pageB);
        Assert.DoesNotContain("ada", pageB);
        Assert.DoesNotContain("bob", pageA);
    }

    [Fact]
    public async Task Nested_loads_of_two_renders_interleave_and_match_their_serial_references()
    {
        var referenceA = await Reference("ada", "nested");
        var referenceB = await Reference("bob", "nested");
        Assert.Contains("<p class=\"child\">bob child</p>", referenceB);
        var users = new Users();
        var a = users.Add("ada");
        var b = users.Add("bob");
        var (app, client) = await StartPagesAsync(users);
        await using var _ = app;

        var getA = Get(client, "ada", "/nested");
        await a.Entered.Task.WaitAsync(Guard);
        var getB = Get(client, "bob", "/nested");
        b.Release();

        Assert.Equal(referenceB, await getB.WaitAsync(Guard));
        Assert.False(getA.IsCompleted);
        a.Release();
        Assert.Equal(referenceA, await getA.WaitAsync(Guard));
    }

    [Fact]
    public async Task Each_app_has_its_own_limit()
    {
        var users = new Users();
        var a = users.Add("ada");
        var b = users.Add("bob");
        var (first, firstClient) = await StartAsync(users, o => (o.PermitLimit, o.QueueLimit) = (1, 0));
        await using var _ = first;
        var (second, secondClient) = await StartAsync(users, o => (o.PermitLimit, o.QueueLimit) = (1, 0));
        await using var __ = second;

        var getA = Get(firstClient, "ada");
        await a.Entered.Task.WaitAsync(Guard);

        // The first app's only permit is taken; the second app renders anyway (there is no process-wide gate).
        b.Release();
        Assert.Contains("<p class=\"user\">bob</p>", await Get(secondClient, "bob").WaitAsync(Guard));
        a.Release();
        Assert.Contains("<p class=\"user\">ada</p>", await getA.WaitAsync(Guard));
    }

    [Fact]
    public async Task A_full_app_serves_the_shell_without_creating_the_root_then_renders_again()
    {
        var users = new Users();
        var a = users.Add("ada");
        var b = users.Add("bob");
        var c = users.Add("cy");
        var (app, client) = await StartAsync(users, o => (o.PermitLimit, o.QueueLimit) = (1, 0));
        await using var _ = app;

        var getA = Get(client, "ada");
        await a.Entered.Task.WaitAsync(Guard);

        // No permit and no queue: the client shell, unchanged; B's root and loads never ran.
        Assert.Equal(Shell, await Get(client, "bob").WaitAsync(Guard));
        Assert.False(b.RootCreated);
        Assert.False(b.Entered.Task.IsCompleted);

        a.Release();
        Assert.Contains("<p class=\"user\">ada</p>", await getA.WaitAsync(Guard));
        c.Release();
        Assert.Contains("<p class=\"user\">cy</p>", await Get(client, "cy", queueMs: 30_000).WaitAsync(Guard));
    }

    [Fact]
    public async Task A_queued_request_renders_in_order_or_gets_the_shell_when_its_queue_timeout_passes()
    {
        var users = new Users();
        var a = users.Add("ada");
        var b = users.Add("bob");
        var late = users.Add("lee");
        var (app, client) = await StartAsync(users, o =>
        {
            o.PermitLimit = 1;
            o.QueueLimit = 4;
            o.QueueTimeout = Guard;
        });
        await using var _ = app;

        var getA = Get(client, "ada");
        await a.Entered.Task.WaitAsync(Guard);

        // A short queue timeout: the shell once it passes.
        Assert.Equal(Shell, await Get(client, "lee", queueMs: 30).WaitAsync(Guard));
        Assert.False(late.RootCreated);

        // The app's queue timeout: B waits for A's permit, then renders in full.
        var getB = Get(client, "bob");
        b.Release();
        Assert.False(b.RootCreated);
        a.Release();
        Assert.Contains("<p class=\"user\">ada</p>", await getA.WaitAsync(Guard));
        Assert.Contains("<p class=\"user\">bob</p>", await getB.WaitAsync(Guard));
    }

    [Fact]
    public async Task A_load_that_ignores_cancellation_holds_the_permit_after_its_partial_page_was_sent()
    {
        var users = new Users();
        var a = users.Add("ada", ignoreCancellation: true);
        var b = users.Add("bob");
        var c = users.Add("cy");
        var (app, client) = await StartAsync(users, o => (o.PermitLimit, o.QueueLimit) = (1, 1), kestrel: true);
        await using var _ = app;
        using var __ = client;

        // A's resource timeout passes: the page is sent with the loading state, while its load runs on.
        Assert.Contains("<p class=\"user\">loading</p>", await Get(client, "ada", timeoutMs: 30).WaitAsync(Guard));
        Assert.False(a.Returned.Task.IsCompleted);

        // A still holds its permit: B gets the shell at once.
        Assert.Equal(Shell, await Get(client, "bob", queueMs: 0).WaitAsync(Guard));
        Assert.False(b.RootCreated);

        // C waits for it; when A's load returns, C renders in full.
        var getC = Get(client, "cy", queueMs: 30_000);
        c.Release();
        Assert.False(c.RootCreated);
        a.Release();
        Assert.Contains("<p class=\"user\">cy</p>", await getC.WaitAsync(Guard));
    }

    [Fact]
    public async Task Aborts_while_queued_or_rendering_release_the_queue_slot_and_the_permit()
    {
        var users = new Users();
        var a = users.Add("ada");
        var q = users.Add("quinn");
        var n = users.Add("ned");
        var (app, client) = await StartAsync(users, o =>
        {
            o.PermitLimit = 1;
            o.QueueLimit = 1;
            o.QueueTimeout = Guard;
        });
        await using var _ = app;

        using var abortA = new CancellationTokenSource();
        var getA = Get(client, "ada", ct: abortA.Token);
        await a.Entered.Task.WaitAsync(Guard);

        // Aborted while queued: its root is never created.
        using var abortQ = new CancellationTokenSource();
        var getQ = Get(client, "quinn", ct: abortQ.Token);
        abortQ.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => getQ.WaitAsync(Guard));
        Assert.False(q.RootCreated);

        // Aborted while rendering: the render is cancelled and gives back its permit.
        abortA.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => getA.WaitAsync(Guard));
        await a.Returned.Task.WaitAsync(Guard);

        n.Release();
        Assert.Contains("<p class=\"user\">ned</p>", await Get(client, "ned").WaitAsync(Guard));
    }

    [Fact]
    public async Task Errors_propagate_and_release_the_permit()
    {
        var users = new Users();
        users.Add("eve");
        users.Add("una");
        var n = users.Add("ned");
        var (app, client) = await StartPagesAsync(users, o => (o.PermitLimit, o.QueueLimit) = (1, 1));
        await using var _ = app;

        await AssertFails<InvalidOperationException>(Send(client, "eve", "/fail"), "boom eve");
        await AssertFails<UnauthorizedAccessException>(Send(client, "una", "/forbid"), "no una");

        n.Release();
        Assert.Contains("<p class=\"user\">ned</p>", await Get(client, "ned", queueMs: 30_000).WaitAsync(Guard));
    }

    /// <summary>Keeps the errors of one logger category.</summary>
    private sealed class ErrorLog(string category) : ILoggerProvider
    {
        public ConcurrentQueue<Exception?> Errors { get; } = new();

        public ConcurrentQueue<string> Messages { get; } = new();

        // The structured {Path} value, which log stores keep apart from the message: a query string must not reach it either.
        public ConcurrentQueue<object?> Paths { get; } = new();

        public ILogger CreateLogger(string name) => name == category ? new Logger(Errors, Messages, Paths) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<Exception?> errors, ConcurrentQueue<string> messages, ConcurrentQueue<object?> paths) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Error)
                {
                    // The message first: a test waiting on Errors then reads both.
                    messages.Enqueue(formatter(state, exception));
                    if (state is IEnumerable<KeyValuePair<string, object?>> values)
                    {
                        paths.Enqueue(values.FirstOrDefault(v => v.Key == "Path").Value);
                    }

                    errors.Enqueue(exception);
                }
            }
        }
    }

    [Fact]
    public async Task An_error_that_reached_no_handler_is_logged_with_the_app_and_not_written_to_stderr()
    {
        var log = new ErrorLog("NetWasm.UI.ServerRendering");
        var builder = Builder();
        builder.Logging.AddProvider(log);
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        app.MapNetWasmUI(() => new Lambda(() =>
        {
            ErrorHandling.Unobserved(new InvalidOperationException("unobserved"));
            return P("page");
        }), ClientFolder.Value);
        await app.StartAsync();
        var client = app.GetTestClient();
        var saved = Console.Error;
        var stderr = new StringWriter();
        Console.SetError(stderr);
        try
        {
            Assert.Contains("<p>page</p>", await client.GetStringAsync("/").WaitAsync(Guard));
            await Eventually(() => !log.Errors.IsEmpty);
        }
        finally
        {
            Console.SetError(saved);
        }

        Assert.Equal("unobserved", Assert.IsType<InvalidOperationException>(Assert.Single(log.Errors)).Message);
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public async Task An_error_that_reached_no_handler_is_logged_with_the_requested_path_even_when_configure_renders_another()
    {
        var log = new ErrorLog("NetWasm.UI.ServerRendering");
        var builder = Builder();
        builder.Logging.AddProvider(log);
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        app.MapNetWasmUI(
            () => new Lambda(() =>
            {
                ErrorHandling.Unobserved(new InvalidOperationException("unobserved"));
                return P("page");
            }),
            ClientFolder.Value,
            (_, options) => options.Path = "/rewritten");
        await app.StartAsync();
        var client = app.GetTestClient();

        Assert.Contains("<p>page</p>", await client.GetStringAsync("/asked?q=1").WaitAsync(Guard));
        await Eventually(() => !log.Errors.IsEmpty);

        // The path the browser asked for, read from the request when the error happens, not the one configure set, and
        // without the query string, which can carry tokens.
        var message = Assert.Single(log.Messages);
        Assert.Contains("/asked", message);
        Assert.DoesNotContain("q=1", message);
        Assert.DoesNotContain("/rewritten", message);
    }

    [Fact]
    public async Task Without_a_logger_factory_an_error_that_reached_no_handler_is_dropped_and_the_page_is_served()
    {
        var builder = Builder();
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        // Request services without logging: the render's error goes nowhere, as the cleanup errors do, and must not
        // fail the request or fall back to stderr.
        app.Use(async (context, next) =>
        {
            context.RequestServices = new ServiceCollection().BuildServiceProvider();
            await next(context);
        });
        app.MapNetWasmUI(() => new Lambda(() =>
        {
            ErrorHandling.Unobserved(new InvalidOperationException("unobserved"));
            return P("page");
        }), ClientFolder.Value);
        await app.StartAsync();
        var client = app.GetTestClient();
        var saved = Console.Error;
        var stderr = new StringWriter();
        Console.SetError(stderr);
        try
        {
            Assert.Contains("<p>page</p>", await client.GetStringAsync("/").WaitAsync(Guard));
        }
        finally
        {
            Console.SetError(saved);
        }

        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public async Task Every_render_gets_the_same_error_callback_with_the_request_as_its_target()
    {
        // One delegate for all requests: a closure per request would allocate on every page for errors that almost
        // never happen.
        var seen = new ConcurrentQueue<(object? Callback, object? Target)>();
        var builder = Builder();
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        app.MapNetWasmUI(() => new Lambda(() =>
        {
            var state = RenderState.Current;
            seen.Enqueue((state.UnobservedError, state.UnobservedErrorTarget));
            return P("page");
        }), ClientFolder.Value);
        await app.StartAsync();
        var client = app.GetTestClient();

        await client.GetStringAsync("/").WaitAsync(Guard);
        await client.GetStringAsync("/").WaitAsync(Guard);

        var renders = seen.ToArray();
        Assert.Equal(2, renders.Length);
        Assert.NotNull(renders[0].Callback);
        Assert.Same(renders[0].Callback, renders[1].Callback);
        Assert.All(renders, r => Assert.IsAssignableFrom<HttpContext>(r.Target));
    }

    [Fact]
    public async Task A_cleanup_error_is_logged_and_counted_and_the_page_and_the_permit_stand()
    {
        var log = new ErrorLog("NetWasm.UI.ServerRendering");
        var builder = Builder();
        builder.Logging.AddProvider(log);
        builder.Services.AddNetWasmUI(o => (o.PermitLimit, o.QueueLimit) = (1, 1));
        await using var app = builder.Build();
        app.MapNetWasmUI(() => new Lambda(() =>
        {
            OnCleanup(() => throw new InvalidOperationException("cleanup"));
            return P("page");
        }), ClientFolder.Value);

        var factory = app.Services.GetRequiredService<IMeterFactory>();
        var counts = new ConcurrentQueue<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "NetWasm.UI.AspNetCore" && instrument.Meter.Scope == factory
                    && instrument.Name is "nwui.ssr.renders" or "nwui.ssr.cleanup.errors")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            var outcome = tags.Length > 0 ? (string)tags[0].Value! : "";
            counts.Enqueue(instrument.Name + ":" + outcome);
        });
        listener.Start();
        await app.StartAsync();
        var client = app.GetTestClient();

        // The page is sent; the next request gets the one permit.
        Assert.Contains("<p>page</p>", await client.GetStringAsync("/").WaitAsync(Guard));
        Assert.Contains("<p>page</p>", await client.GetStringAsync("/").WaitAsync(Guard));

        await Eventually(() => log.Errors.Count == 2 && counts.Count == 4);
        Assert.All(log.Errors, e => Assert.Equal("cleanup", Assert.IsType<InvalidOperationException>(e).Message));
        Assert.Equal(
            ["nwui.ssr.cleanup.errors:", "nwui.ssr.cleanup.errors:", "nwui.ssr.renders:full", "nwui.ssr.renders:full"],
            counts.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_cleanup_error_is_logged_with_the_requested_path_without_its_query_string()
    {
        var log = new ErrorLog("NetWasm.UI.ServerRendering");
        var builder = Builder();
        builder.Logging.AddProvider(log);
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        app.MapNetWasmUI(
            () => new Lambda(() =>
            {
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
                return P("page");
            }),
            ClientFolder.Value,
            (_, options) => options.Path = "/rewritten?token=y");
        await app.StartAsync();
        var client = app.GetTestClient();

        Assert.Contains("<p>page</p>", await client.GetStringAsync("/asked?token=x").WaitAsync(Guard));
        await Eventually(() => !log.Errors.IsEmpty);

        // As for an error that reached no handler: the path the browser asked for, not the one configure set, and no
        // query string, which can carry tokens, in the message or in its {Path} value.
        var message = Assert.Single(log.Messages);
        Assert.Contains("/asked", message);
        Assert.DoesNotContain("token", message);
        Assert.DoesNotContain("/rewritten", message);
        Assert.Equal("/asked", Assert.Single(log.Paths));
    }

    [Fact]
    public async Task Without_a_logger_factory_a_cleanup_error_is_counted_and_dropped_and_the_page_is_served()
    {
        var builder = Builder();
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        // Request services without logging, as for an error that reached no handler: the cleanup error is counted, then
        // goes nowhere, and must not fail the render's end or fall back to stderr.
        app.Use(async (context, next) =>
        {
            context.RequestServices = new ServiceCollection().BuildServiceProvider();
            await next(context);
        });
        app.MapNetWasmUI(() => new Lambda(() =>
        {
            OnCleanup(() => throw new InvalidOperationException("cleanup"));
            return P("page");
        }), ClientFolder.Value);

        var factory = app.Services.GetRequiredService<IMeterFactory>();
        var counts = new ConcurrentQueue<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "NetWasm.UI.AspNetCore" && instrument.Meter.Scope == factory
                    && instrument.Name is "nwui.ssr.renders" or "nwui.ssr.cleanup.errors")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, _, _) => counts.Enqueue(instrument.Name));
        listener.Start();
        await app.StartAsync();
        var client = app.GetTestClient();
        var saved = Console.Error;
        var stderr = new StringWriter();
        Console.SetError(stderr);
        try
        {
            Assert.Contains("<p>page</p>", await client.GetStringAsync("/").WaitAsync(Guard));
            // The render's outcome is counted after the cleanup error is logged, so once it is in, the log step has run.
            await Eventually(() => counts.Count == 2);
        }
        finally
        {
            Console.SetError(saved);
        }

        Assert.Equal(["nwui.ssr.cleanup.errors", "nwui.ssr.renders"], counts.Order(StringComparer.Ordinal));
        Assert.Empty(stderr.ToString());
    }

    // TestServer surfaces an exception the app does not handle to the client, or answers 500.
    private static async Task AssertFails<TException>(Task<HttpResponseMessage> send, string message)
        where TException : Exception
    {
        try
        {
            using var response = await send.WaitAsync(Guard);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }
        catch (TException ex)
        {
            Assert.Equal(message, ex.Message);
        }
    }

    /// <summary>A request-scoped service, disposed with the request.</summary>
    private sealed class Db(Gate gate) : IDisposable
    {
        public volatile bool Disposed;

        public bool DisposedDuringLoad { get; private set; }

        public async Task<string> LoadAsync(CancellationToken ct)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task;
            DisposedDuringLoad = Disposed;
            gate.Db = this;
            return "rows";
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class Gate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Db? Db { get; set; }
    }

    private sealed class DbRoot : Component
    {
        protected override Node Build()
        {
            var db = Inject<Db>();
            var data = Resource.Create("rows", db.LoadAsync, s => s, s => s);
            return P(Class("rows"), Text(() => data.Value ?? "loading"));
        }
    }

    [Fact]
    public async Task The_request_scope_outlives_a_load_that_ignores_cancellation()
    {
        var gate = new Gate();
        var builder = Builder(kestrel: true);
        builder.Services.AddNetWasmUI();
        builder.Services.AddSingleton(gate);
        builder.Services.AddScoped<Db>();
        await using var app = builder.Build();
        app.MapNetWasmUI<DbRoot>(ClientFolder.Value, static (_, options) => options.Timeout = TimeSpan.FromMilliseconds(30));
        await app.StartAsync();

        // The partial page is sent once the resource timeout passes; the load and its scoped service live on.
        using var client = Client(app, kestrel: true);
        Assert.Contains("<p class=\"rows\">loading</p>", await client.GetStringAsync("/").WaitAsync(Guard));
        await gate.Entered.Task.WaitAsync(Guard);

        gate.Release.TrySetResult();
        await Eventually(() => gate.Db is { Disposed: true });
        Assert.False(gate.Db!.DisposedDuringLoad);
    }

    [Fact]
    public async Task Rendered_pages_may_carry_per_user_data_so_shared_caches_must_not_store_them()
    {
        var users = new Users();
        users.Add("ada").Release();
        var (app, client) = await StartAsync(users);
        await using var _ = app;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("x-user", "ada");
        using var response = await client.SendAsync(request).WaitAsync(Guard);

        Assert.True(response.Headers.CacheControl!.Private);
        Assert.True(response.Headers.CacheControl.NoCache);
    }

    [Fact]
    public async Task Under_a_path_base_the_page_gets_that_base_href_and_rendered_links()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nwui-aspnetcore-base-" + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "shell.html"),
            "<!doctype html><html><head><base href=\"/\" /></head><body><div id=\"app\"></div></body></html>");
        var builder = Builder();
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        app.UsePathBase("/weather app");
        app.UseRouting();
        app.MapNetWasmUI(() => new Lambda(() => Link("/counter", "Counter")), folder);
        await app.StartAsync();
        using var client = app.GetTestClient();

        var page = await client.GetStringAsync("/weather%20app/").WaitAsync(Guard);
        Assert.Contains("<base href=\"/weather%20app/\" />", page);
        Assert.Contains("href=\"/weather app/counter\"", page);

        // At the root, the page is unchanged.
        Assert.Contains("<base href=\"/\" />", await client.GetStringAsync("/").WaitAsync(Guard));
    }

    [Fact]
    public async Task A_rendered_page_gets_its_route_title_with_and_without_a_path_base()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nwui-aspnetcore-title-" + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "shell.html"),
            "<!doctype html><html><head><base href=\"/\" /><title>Shop</title></head><body><div id=\"app\"></div></body></html>");
        var builder = Builder();
        builder.Services.AddNetWasmUI();
        await using var app = builder.Build();
        app.UsePathBase("/shop");
        app.UseRouting();
        app.MapNetWasmUI(() => new Lambda(() => Div(Routes(
            Route("/users/{id}", p => Div(PageTitle("User <" + p.Get("id") + ">"), P(p.Get("id"))), title: "User"),
            Route("/plain", () => P("plain"))))), folder);
        await app.StartAsync();
        using var client = app.GetTestClient();

        const string Titled = "<title>User &lt;42&gt;</title><meta name=\"nwui-title\" content=\"Shop\"></head>";
        Assert.Contains("<base href=\"/shop/\" />" + Titled, await client.GetStringAsync("/shop/users/42").WaitAsync(Guard));
        Assert.Contains("<base href=\"/\" />" + Titled, await client.GetStringAsync("/users/42").WaitAsync(Guard));

        // A page without a title keeps the shell's.
        var plain = await client.GetStringAsync("/shop/plain").WaitAsync(Guard);
        Assert.Contains("<title>Shop</title></head>", plain);
        Assert.DoesNotContain("nwui-title", plain);
    }

    [Fact]
    public async Task MapNetWasmUI_of_a_root_type_requires_AddNetWasmUI()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.MapNetWasmUI<DbRoot>(ClientFolder.Value));
        Assert.Contains("AddNetWasmUI", error.Message);
    }

    [Theory]
    [InlineData(0, 0, 1000)]
    [InlineData(1, -1, 1000)]
    [InlineData(1, 0, -5)]
    [InlineData(1, 0, 0)]
    public async Task Invalid_limits_fail_when_the_endpoint_is_mapped(int permits, int queue, int timeoutMs)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddNetWasmUI(o =>
        {
            o.PermitLimit = permits;
            o.QueueLimit = queue;
            o.QueueTimeout = TimeSpan.FromMilliseconds(timeoutMs);
        });
        await using var app = builder.Build();

        Assert.Throws<OptionsValidationException>(() => app.MapNetWasmUI(() => Root("user"), ClientFolder.Value));
    }

    [Fact]
    public async Task The_defaults_are_finite_and_the_shared_endpoint_works_without_AddNetWasmUI()
    {
        var options = new NetWasmUIOptions();
        Assert.InRange(options.PermitLimit, 1, 1024);
        Assert.InRange(options.QueueLimit, 0, 4096);
        Assert.InRange(options.QueueTimeout, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(30));

        var users = new Users();
        var a = users.Add("ada");
        var b = users.Add("bob");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.MapNetWasmUI(() => Root("user"), ClientFolder.Value, (context, o) => Configure(users, context, o));
        Assert.True(RenderState.PoolCapacity >= options.PermitLimit, "every admitted render can reuse a pooled state");
        await app.StartAsync();
        var client = app.GetTestClient();

        var getA = Get(client, "ada");
        await a.Entered.Task.WaitAsync(Guard);
        b.Release();
        Assert.Contains("<p class=\"user\">bob</p>", await Get(client, "bob").WaitAsync(Guard));
        a.Release();
        Assert.Contains("<p class=\"user\">ada</p>", await getA.WaitAsync(Guard));
    }

    [Fact]
    public async Task Metrics_count_each_outcome_and_the_active_and_queued_renders()
    {
        var users = new Users();
        var a = users.Add("ada");
        users.Add("bob");
        users.Add("sam");
        users.Add("eve");
        var hal = users.Add("hal");
        var (app, client) = await StartPagesAsync(users, o =>
        {
            o.PermitLimit = 1;
            o.QueueLimit = 1;
            o.QueueTimeout = Guard;
        });
        await using var _ = app;

        var factory = app.Services.GetRequiredService<IMeterFactory>();
        var outcomes = new ConcurrentQueue<string>();
        var gauges = new ConcurrentDictionary<string, long>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "NetWasm.UI.AspNetCore" && instrument.Meter.Scope == factory)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == "nwui.ssr.renders")
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "outcome")
                    {
                        outcomes.Enqueue((string)tag.Value!);
                    }
                }
            }
            else
            {
                gauges.AddOrUpdate(instrument.Name, value, (_, total) => total + value);
            }
        });
        listener.Start();

        var getA = Get(client, "ada", "/user");
        await a.Entered.Task.WaitAsync(Guard);
        await Eventually(() => gauges.GetValueOrDefault("nwui.ssr.active") == 1);
        Assert.Equal(Shell, await Get(client, "bob", "/user", queueMs: 0).WaitAsync(Guard));
        a.Release();
        await getA.WaitAsync(Guard);
        Assert.Contains("loading", await Get(client, "sam", "/user", timeoutMs: 30, queueMs: 30_000).WaitAsync(Guard));
        await AssertFails<InvalidOperationException>(Send(client, "eve", "/fail", queueMs: 30_000), "boom eve");
        using (var abort = new CancellationTokenSource())
        {
            var getHal = Get(client, "hal", "/user", queueMs: 30_000, ct: abort.Token);
            await hal.Entered.Task.WaitAsync(Guard);
            abort.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => getHal.WaitAsync(Guard));
        }

        await Eventually(() => outcomes.Count == 5);
        Assert.Equal(["aborted", "failed", "full", "partial", "rejected"], outcomes.Order(StringComparer.Ordinal));
        await Eventually(() => gauges.GetValueOrDefault("nwui.ssr.active") == 0);
        Assert.Equal(0, gauges.GetValueOrDefault("nwui.ssr.queued"));
    }
}
