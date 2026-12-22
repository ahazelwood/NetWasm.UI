using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.UI.Testing;

namespace NetWasm.UI.ServerFunctions.Tests;

/// <summary><see cref="ServerFunctionHost"/>, as a NetWasm wasi:http service uses it, and server filters on both hosts.</summary>
public sealed class ServerFunctionHostTests
{
    private readonly Calls calls = new();
    private readonly List<(ServerOperation Operation, Exception Exception)> failures = [];

    private ServerFunctionHost Host(IServerFunctionFilter? global = null, IServerFunctionFilter? orders = null)
    {
        var host = new ServerFunctionHost { OnFailure = (operation, exception) => failures.Add((operation, exception)) };
        if (global is not null)
        {
            host.AddFilter(global);
        }

        host.Add<IWeatherApi, WeatherApi>(() => new WeatherApi(calls), static o => o.AllowAnonymous());
        if (orders is null)
        {
            host.Add<IOrdersApi, OrdersApi>(() => new OrdersApi(calls), static o => o.Authorize(static call => call.User.IsInRole("staff")));
        }
        else
        {
            host.Add<IOrdersApi, OrdersApi>(() => new OrdersApi(calls), o => o.Authorize(static call => call.User.IsInRole("staff")).AddFilter(orders));
        }

        host.Add<IProfileApi, HostProfileApi>(static o => o.RequireAuthorization());
        return host;
    }

    private static HttpRequestMessage Get(string url, string? accept = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri("http://localhost:8080/"), url));
        if (accept is not null)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }

        return request;
    }

    private static ClaimsPrincipal Staff => HeaderAuthentication.Principal("ada", ["staff"]);

    /// <summary>A client whose requests the host answers in process, as the browser's would over wasi:http.</summary>
    private static T Client<T>(ServerFunctionHost host, Action<NetWasmAppServices> register, ClaimsPrincipal? user = null)
        where T : class
    {
        var http = new HttpClient(new HostHandler(host, user)) { BaseAddress = new Uri("http://localhost/") };
        return ClientApp.Resolve<T>(services =>
        {
            services.Add(http);
            register(services);
        });
    }

    [Fact]
    public async Task Routes_and_arguments_are_answered_and_other_paths_are_left_to_the_caller()
    {
        var host = Host();

        using var request = Get("/api/fn/orders.search.v1?customer=Ada+L&take=2&minTotal=5&paid=true&note=hi%20there");
        using var response = (await host.TryHandleAsync(request, Staff))!;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(OrdersApiOperations.SearchAsync.Signature, response.Headers.GetValues(ServerOperation.SignatureHeader).Single());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"customer\":\"Ada L\"", body);
        Assert.Contains("\"note\":\"hi there\"", body);

        using var path = Get("/API/Orders/7/");
        using var byPath = (await host.TryHandleAsync(path, Staff))!;
        Assert.Contains("\"id\":7", await byPath.Content.ReadAsStringAsync());

        using var page = Get("/about");
        Assert.Null(await host.TryHandleAsync(page));

        using var post = new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/weatherforecast");
        using var refused = (await host.TryHandleAsync(post))!;
        Assert.Equal(HttpStatusCode.MethodNotAllowed, refused.StatusCode);
        Assert.Equal("GET", refused.Content.Headers.GetValues("Allow").Single());
    }

    [Fact]
    public async Task Generated_clients_get_both_formats_from_the_host()
    {
        var host = Host();

        var json = Client<IOrdersApi>(host, static s => s.AddServerClient<IOrdersApi>(), Staff);
        var messagePack = Client<IOrdersApi>(host, static s => s.AddServerClient<IOrdersApi>(o => o.UseMessagePack()), Staff);

        var expected = await json.SearchAsync("Ada", 3, null, false, null, CancellationToken.None);
        Assert.Equal(expected, await messagePack.SearchAsync("Ada", 3, null, false, null, CancellationToken.None));
        Assert.Null(await messagePack.GetAsync(0, CancellationToken.None));

        using var request = Get("/api/weatherforecast", ServerHttp.MessagePackType);
        using var response = (await host.TryHandleAsync(request))!;
        Assert.Equal(ServerHttp.MessagePackType, response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Errors_have_the_same_status_and_body_as_on_ASP_NET_Core_and_hide_unexpected_exceptions()
    {
        var host = Host();

        async Task<(HttpStatusCode, string)> Send(string url, ClaimsPrincipal? user)
        {
            using var request = Get(url);
            using var response = (await host.TryHandleAsync(request, user))!;
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var (status, body) = await Send("/api/fn/orders.search.v1?customer=A&take=2", Staff);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("\"error\":\"InvalidArgument\"", body);

        (status, _) = await Send("/api/fn/orders.search.v1?customer=Ada&take=abc", Staff);
        Assert.Equal(HttpStatusCode.BadRequest, status);

        (status, body) = await Send("/api/fn/orders.fail.v1?mode=notfound", Staff);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("No such order.", body);

        (status, body) = await Send("/api/fn/orders.fail.v1?mode=secret", Staff);
        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.DoesNotContain("hunter2", body);
        Assert.Contains("hunter2", Assert.Single(failures).Exception.Message);
    }

    [Fact]
    public async Task Access_is_checked_with_the_user_the_app_passes()
    {
        var host = Host();

        async Task<HttpStatusCode> Status(string url, ClaimsPrincipal? user)
        {
            using var request = Get(url);
            using var response = (await host.TryHandleAsync(request, user))!;
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await Status("/api/weatherforecast", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Status("/api/orders/1", null));
        Assert.Equal(HttpStatusCode.Forbidden, await Status("/api/orders/1", HeaderAuthentication.Principal("bob", [])));
        Assert.Equal(HttpStatusCode.OK, await Status("/api/orders/1", Staff));
        Assert.Equal(HttpStatusCode.Unauthorized, await Status("/api/fn/profile.name.v1", null));
        Assert.Equal(HttpStatusCode.OK, await Status("/api/fn/profile.name.v1", HeaderAuthentication.Principal("bob", [])));
        Assert.Equal(1, calls[nameof(IOrdersApi.GetAsync)]);
    }

    [Fact]
    public void Registration_needs_an_access_choice_a_host_can_check_and_happens_before_the_first_request()
    {
        var host = new ServerFunctionHost();
        var policy = Assert.Throws<InvalidOperationException>(() => host.Add<IWeatherApi, WeatherApi>(() => new WeatherApi(calls), static o => o.RequireAuthorization("staff")));
        Assert.Contains("Authorize", policy.Message);
        Assert.Throws<InvalidOperationException>(() => host.Add<IWeatherApi, WeatherApi>(() => new WeatherApi(calls), static o => o.UseJson()));

        host.Add<IWeatherApi, WeatherApi>(() => new WeatherApi(calls), static o => o.AllowAnonymous());
        Assert.Throws<InvalidOperationException>(() => host.Add<IWeatherApi, WeatherApi>(() => new WeatherApi(calls), static o => o.AllowAnonymous()));

        _ = host.TryHandleAsync(Get("/about"));
        Assert.Throws<InvalidOperationException>(() => host.Add<IProfileApi, HostProfileApi>(static o => o.AllowAnonymous()));
        Assert.Throws<InvalidOperationException>(() => host.AddFilter(new Recorder("late", [])));
    }

    [Fact]
    public async Task Server_rendered_components_get_the_guarded_service_with_the_page_user()
    {
        var host = Host();
        using var page = Get("/orders");
        page.Headers.Add("X-Trace", "t1");

        var anonymous = host.AddTo(new Services());
        var staff = host.AddTo(new Services(), page, Staff);

        var denied = await Assert.ThrowsAsync<ServerFunctionException>(() => Inject<IOrdersApi>(anonymous).GetAsync(1, CancellationToken.None));
        Assert.Equal(ServerFunctionError.Unauthenticated, denied.Error);
        Assert.Equal(7, (await Inject<IOrdersApi>(staff).GetAsync(7, CancellationToken.None))!.Id);

        var invalid = await Assert.ThrowsAsync<ServerFunctionException>(() => Inject<IOrdersApi>(staff).SearchAsync("A", 1, null, null, null, CancellationToken.None));
        Assert.Equal(ServerFunctionError.InvalidArgument, invalid.Error);
    }

    [Fact]
    public async Task Filters_run_after_authorization_global_first_on_HTTP_and_in_process_calls()
    {
        var log = new List<string>();
        var host = Host(new Recorder("global", log), new Recorder("orders", log));

        using (var request = Get("/api/orders/1"))
        using (var denied = (await host.TryHandleAsync(request))!)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }

        Assert.Empty(log);

        using (var request = Get("/api/orders/1"))
        using (var ok = (await host.TryHandleAsync(request, Staff))!)
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        Assert.Equal(["global > orders.get.v1 http", "orders > orders.get.v1 http", "orders <", "global <"], log);

        log.Clear();
        await Inject<IOrdersApi>(host.AddTo(new Services(), null, Staff)).GetAsync(2, CancellationToken.None);
        Assert.Equal(["global > orders.get.v1 direct", "orders > orders.get.v1 direct", "orders <", "global <"], log);

        log.Clear();
        await Inject<IWeatherApi>(host.AddTo(new Services())).GetForecastAsync(CancellationToken.None);
        Assert.Equal(["global > weather.forecast.v1 direct", "global <"], log);
    }

    [Fact]
    public async Task A_filter_can_answer_without_the_implementation_and_map_exceptions()
    {
        var host = Host(orders: new Mapper());
        var api = Inject<IOrdersApi>(host.AddTo(new Services(), null, Staff));

        Assert.Equal("cached", (await api.GetAsync(42, CancellationToken.None))!.Customer);
        Assert.Equal(0, calls[nameof(IOrdersApi.GetAsync)]);

        var mapped = await Assert.ThrowsAsync<ServerFunctionException>(() => api.FailAsync("secret", CancellationToken.None));
        Assert.Equal(ServerFunctionError.NotFound, mapped.Error);
        Assert.Empty(failures);

        var silent = await Assert.ThrowsAsync<ServerFunctionException>(() => api.SearchAsync("Ada", 1, null, null, null, CancellationToken.None));
        Assert.Equal(ServerFunctionError.Failed, silent.Error);
        Assert.Contains("called next or set the result", Assert.Single(failures).Exception.Message);
    }

    [Fact]
    public async Task ASP_NET_Core_runs_global_and_contract_filters_and_Authorize_callbacks()
    {
        var log = new List<string>();
        await using var server = await TestApp.StartAsync(
            configure: services => services.AddServerFunctionFilter(new Recorder("global", log)),
            profile: options => options.Authorize(static call => call.GetRequestHeader("X-Tenant") == "a" || call.User.IsInRole("staff")).AddFilter(new Recorder("profile", log)));

        using var http = server.Http("ada");
        using var denied = await http.GetAsync("/api/fn/profile.name.v1");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty(log);

        http.DefaultRequestHeaders.Add("X-Tenant", "a");
        using var ok = await http.GetAsync("/api/fn/profile.name.v1");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(["global > profile.name.v1 http", "profile > profile.name.v1 http", "profile <", "global <"], log);

        log.Clear();
        var (direct, scope) = server.Direct<IProfileApi>("ada", "staff");
        using (scope)
        {
            Assert.Equal("ada", await direct.GetNameAsync(CancellationToken.None));
        }

        Assert.Equal(["global > profile.name.v1 direct", "profile > profile.name.v1 direct", "profile <", "global <"], log);
    }

    private static T Inject<T>(Services services)
        where T : class
    {
        T? resolved = null;
        using var renderer = TestRenderer.Render(new Probe(() => resolved = Html.Inject<T>()), services);
        return resolved!;
    }

    private sealed class Probe(Action build) : Component
    {
        protected override Node Build()
        {
            build();
            return Html.P("probe");
        }
    }

    private sealed class Recorder(string name, List<string> log) : IServerFunctionFilter
    {
        public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
        {
            lock (log)
            {
                log.Add($"{name} > {context.Operation.Id} {(context.IsHttp ? "http" : "direct")}");
            }

            await next(context);
            lock (log)
            {
                log.Add(name + " <");
            }
        }
    }

    /// <summary>Answers orders.get.v1 itself, maps exceptions to not found and forgets to call next for orders.search.v1.</summary>
    private sealed class Mapper : IServerFunctionFilter
    {
        public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
        {
            if (context.Operation == OrdersApiOperations.GetAsync)
            {
                context.Result = new Order(42, "cached", 0, null, null);
                return;
            }

            if (context.Operation == OrdersApiOperations.SearchAsync)
            {
                return;
            }

            try
            {
                await next(context);
            }
            catch (InvalidOperationException e)
            {
                throw new ServerFunctionException(ServerFunctionError.NotFound, e.GetType().Name);
            }
        }
    }

    private sealed class HostHandler(ServerFunctionHost host, ClaimsPrincipal? user) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await host.TryHandleAsync(request, user, cancellationToken) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

internal sealed class HostProfileApi : IProfileApi
{
    public Task<string> GetNameAsync(CancellationToken cancellationToken) => Task.FromResult("profile");
}
