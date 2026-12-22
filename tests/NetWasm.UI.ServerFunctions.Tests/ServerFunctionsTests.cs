using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace NetWasm.UI.ServerFunctions.Tests;

public sealed class ServerFunctionsTests : IAsyncLifetime
{
    private TestApp server = null!;

    public async Task InitializeAsync() => server = await TestApp.StartAsync();

    public async Task DisposeAsync() => await server.DisposeAsync();

    private T Client<T>(HttpClient http, Action<NetWasmAppServices> register)
        where T : class
    {
        http.BaseAddress = new Uri("http://localhost/");
        return ClientApp.Resolve<T>(services =>
        {
            services.Add(http);
            register(services);
        });
    }

    private IWeatherApi WeatherClient(HttpClient http) => Client<IWeatherApi>(http, static s => s.AddServerClient<IWeatherApi>());

    private IOrdersApi OrdersClient(HttpClient http) => Client<IOrdersApi>(http, static s => s.AddServerClient<IOrdersApi>());

    private IProfileApi ProfileClient(HttpClient http) => Client<IProfileApi>(http, static s => s.AddServerClient<IProfileApi>());

    [Fact]
    public async Task A_direct_call_and_an_HTTP_call_return_the_same_result_and_invoke_the_implementation_once_each()
    {
        var (direct, scope) = server.Direct<IWeatherApi>();
        using (scope)
        {
            Assert.Equal(WeatherApi.Forecast, await direct.GetForecastAsync(CancellationToken.None));
        }

        Assert.Equal(1, server.Calls[nameof(IWeatherApi.GetForecastAsync)]);

        var client = WeatherClient(server.Http());
        Assert.Equal(WeatherApi.Forecast, await client.GetForecastAsync(CancellationToken.None));
        Assert.Equal(2, server.Calls[nameof(IWeatherApi.GetForecastAsync)]);
    }

    [Fact]
    public async Task The_endpoint_keeps_its_URL_and_response_shape_for_clients_without_the_contract_header()
    {
        using var http = server.Http();
        var response = await http.GetAsync("/api/weatherforecast");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(WeatherApiOperations.GetForecastAsync.Signature, response.Headers.GetValues(ServerOperation.SignatureHeader).Single());
        Assert.StartsWith("[{\"date\":\"2026-01-01\",\"temperatureC\":21,\"summary\":\"Mild\"}", await response.Content.ReadAsStringAsync());
        // Without [Query(HttpCache = …)] no cache keeps the response, signed in or not.
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task An_anonymous_caller_is_unauthenticated_directly_and_over_HTTP_and_the_implementation_never_runs()
    {
        var (direct, scope) = server.Direct<IOrdersApi>();
        using (scope)
        {
            var e = await Assert.ThrowsAsync<ServerFunctionException>(() => direct.GetAsync(1, CancellationToken.None));
            Assert.Equal(ServerFunctionError.Unauthenticated, e.Error);
        }

        var http = await Assert.ThrowsAsync<ServerFunctionException>(() => OrdersClient(server.Http()).GetAsync(1, CancellationToken.None));
        Assert.Equal(ServerFunctionError.Unauthenticated, http.Error);
        Assert.Equal(401, http.StatusCode);
        Assert.Equal(0, server.Calls[nameof(IOrdersApi.GetAsync)]);
    }

    [Fact]
    public async Task A_signed_in_caller_without_the_policy_is_forbidden()
    {
        var (direct, scope) = server.Direct<IOrdersApi>("bob");
        using (scope)
        {
            var e = await Assert.ThrowsAsync<ServerFunctionException>(() => direct.GetAsync(1, CancellationToken.None));
            Assert.Equal(ServerFunctionError.Forbidden, e.Error);
        }

        var http = await Assert.ThrowsAsync<ServerFunctionException>(() => OrdersClient(server.Http("bob")).GetAsync(1, CancellationToken.None));
        Assert.Equal(ServerFunctionError.Forbidden, http.Error);
        Assert.Equal(0, server.Calls[nameof(IOrdersApi.GetAsync)]);
    }

    [Fact]
    public async Task An_authorized_caller_gets_the_result_with_a_route_argument_and_a_null_result()
    {
        var (direct, scope) = server.Direct<IOrdersApi>("ada", "staff");
        using (scope)
        {
            Assert.Equal(new Order(7, "Ada", 700, true, null), await direct.GetAsync(7, CancellationToken.None));
        }

        var client = OrdersClient(server.Http("ada", "staff"));
        Assert.Equal(new Order(-7, "Ada", -700, true, null), await client.GetAsync(-7, CancellationToken.None));
        Assert.Null(await client.GetAsync(0, CancellationToken.None));
        Assert.Equal(3, server.Calls[nameof(IOrdersApi.GetAsync)]);

        using var http = server.Http("ada", "staff");
        var response = await http.GetAsync("/api/orders/7");
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task The_default_policy_requires_a_signed_in_user()
    {
        await Assert.ThrowsAsync<ServerFunctionException>(() => ProfileClient(server.Http()).GetNameAsync(CancellationToken.None));
        Assert.Equal("eve", await ProfileClient(server.Http("eve")).GetNameAsync(CancellationToken.None));

        var (direct, scope) = server.Direct<IProfileApi>("eve");
        using (scope)
        {
            Assert.Equal("eve", await direct.GetNameAsync(CancellationToken.None));
        }
    }

    [Theory]
    [InlineData("a", 10)]
    [InlineData("", 10)]
    [InlineData("ok", 0)]
    [InlineData("ok", 51)]
    public async Task Arguments_are_validated_directly_and_over_HTTP_before_the_implementation_runs(string customer, int take)
    {
        var (direct, scope) = server.Direct<IOrdersApi>("ada", "staff");
        using (scope)
        {
            var e = await Assert.ThrowsAsync<ServerFunctionException>(() => direct.SearchAsync(customer, take, null, null, null, CancellationToken.None));
            Assert.Equal(ServerFunctionError.InvalidArgument, e.Error);
        }

        var http = await Assert.ThrowsAsync<ServerFunctionException>(() =>
            OrdersClient(server.Http("ada", "staff")).SearchAsync(customer, take, null, null, null, CancellationToken.None));
        Assert.Equal(ServerFunctionError.InvalidArgument, http.Error);
        Assert.Equal(400, http.StatusCode);
        Assert.Equal(0, server.Calls[nameof(IOrdersApi.SearchAsync)]);
    }

    [Fact]
    public async Task A_null_non_nullable_string_is_rejected_directly()
    {
        var (direct, scope) = server.Direct<IOrdersApi>("ada", "staff");
        using (scope)
        {
            var e = await Assert.ThrowsAsync<ServerFunctionException>(() => direct.FailAsync(null!, CancellationToken.None));
            Assert.Equal(ServerFunctionError.InvalidArgument, e.Error);
            Assert.Contains("mode", e.Message);
        }
    }

    [Fact]
    public async Task Arguments_round_trip_with_encoding_and_optional_values()
    {
        var client = OrdersClient(server.Http("ada", "staff"));
        const string customer = "Åsa & Co/?#%+ =";
        const string note = "100% \"quoted\" & spaced";

        var orders = await client.SearchAsync(customer, 2, -5_000_000_000L, false, note, CancellationToken.None);
        Assert.Equal([new Order(1, customer, -5_000_000_000L, false, note), new Order(2, customer, -5_000_000_000L, false, note)], orders);

        var defaults = await client.SearchAsync("ab", 1, null, null, null, CancellationToken.None);
        Assert.Equal([new Order(1, "ab", -1, null, null)], defaults);
    }

    [Theory]
    [InlineData("?customer=ab&take=x", "'take' must be a whole number.")]
    [InlineData("?customer=ab", "'take' is required.")]
    [InlineData("?customer=ab&take=1&take=2", "'take' is given more than once.")]
    [InlineData("?customer=ab&take=1&paid=yes", "'paid' must be true or false.")]
    [InlineData("?take=1", "'customer' is required.")]
    public async Task Malformed_query_strings_are_invalid_arguments(string query, string message)
    {
        using var http = server.Http("ada", "staff");
        var response = await http.GetAsync("/api/fn/orders.search.v1" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal($"{{\"error\":\"InvalidArgument\",\"message\":\"{message.Replace("'", "\\u0027")}\"}}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, server.Calls[nameof(IOrdersApi.SearchAsync)]);
    }

    [Fact]
    public async Task Exceptions_are_logged_and_hidden_from_callers()
    {
        var client = OrdersClient(server.Http("ada", "staff"));
        var http = await Assert.ThrowsAsync<ServerFunctionException>(() => client.FailAsync("secret", CancellationToken.None));
        Assert.Equal(ServerFunctionError.Failed, http.Error);
        Assert.Equal(500, http.StatusCode);
        Assert.DoesNotContain("hunter2", http.Message);

        var (direct, scope) = server.Direct<IOrdersApi>("ada", "staff");
        using (scope)
        {
            var e = await Assert.ThrowsAsync<ServerFunctionException>(() => direct.FailAsync("secret", CancellationToken.None));
            Assert.Equal(ServerFunctionError.Failed, e.Error);
            Assert.DoesNotContain("hunter2", e.Message);
            Assert.Null(e.InnerException);
        }

        var logged = server.Logs.Entries.Where(static e => e.Category == "NetWasm.UI.ServerFunctions").ToList();
        Assert.Equal(2, logged.Count);
        Assert.All(logged, static e => Assert.Contains("hunter2", e.Exception!.Message));
        Assert.All(logged, static e => Assert.Contains("orders.fail.v1", e.Message));
    }

    [Fact]
    public async Task A_ServerFunctionException_reaches_the_caller_as_is()
    {
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() =>
            OrdersClient(server.Http("ada", "staff")).FailAsync("notfound", CancellationToken.None));
        Assert.Equal(ServerFunctionError.NotFound, e.Error);
        Assert.Equal("No such order.", e.Message);
    }

    [Fact]
    public async Task A_MessagePack_client_gets_results_and_errors_in_MessagePack_from_the_same_endpoint()
    {
        var client = Client<IOrdersApi>(server.Http("ada", "staff"), static s => s.AddServerClient<IOrdersApi>(o => o.UseMessagePack()));

        Assert.Equal(new Order(7, "Ada", 700, true, null), await client.GetAsync(7, CancellationToken.None));
        Assert.Null(await client.GetAsync(0, CancellationToken.None));
        var orders = await client.SearchAsync("Bo", 2, 5, null, "n", CancellationToken.None);
        Assert.Equal([new Order(1, "Bo", 5, null, "n"), new Order(2, "Bo", 5, null, "n")], orders);

        var notFound = await Assert.ThrowsAsync<ServerFunctionException>(() => client.FailAsync("notfound", CancellationToken.None));
        Assert.Equal(ServerFunctionError.NotFound, notFound.Error);
        Assert.Equal("No such order.", notFound.Message);
        var invalid = await Assert.ThrowsAsync<ServerFunctionException>(() => client.SearchAsync("x", 10, null, null, null, CancellationToken.None));
        Assert.Equal(ServerFunctionError.InvalidArgument, invalid.Error);

        using var http = server.Http("ada", "staff");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/orders/7");
        request.Headers.Accept.ParseAdd("application/vnd.msgpack");
        var response = await http.SendAsync(request);
        Assert.Equal("application/vnd.msgpack", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal([0x95, 0x07, 0xA3, (byte)'A', (byte)'d', (byte)'a'], (await response.Content.ReadAsByteArrayAsync())[..6]);
    }

    [Fact]
    public async Task Canceling_the_client_call_cancels_the_server_call()
    {
        var client = OrdersClient(server.Http("ada", "staff"));
        using var cts = new CancellationTokenSource();
        var call = client.FailAsync("slow", cts.Token);
        await server.Calls.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await server.Calls.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(server.Logs.Entries, static e => e.Category == "NetWasm.UI.ServerFunctions");
    }

    [Fact]
    public async Task A_different_contract_version_is_a_mismatch_but_no_header_is_served()
    {
        using var http = server.Http();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/weatherforecast");
        request.Headers.Add(ServerOperation.SignatureHeader, "weather.forecast.v1@00000000");
        var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("\"error\":\"ContractMismatch\"", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, server.Calls[nameof(IWeatherApi.GetForecastAsync)]);
    }

    [Fact]
    public async Task An_operation_the_server_does_not_have_is_a_contract_mismatch()
    {
        using var http = server.Http();
        http.BaseAddress = new Uri("http://localhost/");
        using var client = new ServerClient(http, "http://localhost/");
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(WeatherApiOperations.GetForecastAsync, ServerCodec.Json<WeatherForecast[]>(ApiJson.Default), "api/fn/weather.forecast.v2", CancellationToken.None));

        Assert.Equal(ServerFunctionError.ContractMismatch, e.Error);
        Assert.Equal(404, e.StatusCode);
    }

    [Fact]
    public async Task Calls_work_under_a_path_base()
    {
        await using var app = await TestApp.StartAsync("/shop");
        var http = app.Http("ada", "staff");
        http.BaseAddress = new Uri("http://localhost/shop/");
        var client = ClientApp.Resolve<IOrdersApi>(services =>
        {
            services.Add(http);
            services.AddServerClient<IOrdersApi>();
        });

        Assert.Equal(7, (await client.GetAsync(7, CancellationToken.None))!.Id);
        Assert.Single(await client.SearchAsync("ab", 1, null, null, null, CancellationToken.None));
    }

    [Fact]
    public async Task The_app_base_URI_is_used_when_the_registered_HttpClient_has_no_base_address()
    {
        await using var app = await TestApp.StartAsync("/shop");
        var http = app.Http();
        var client = ClientApp.Resolve<IWeatherApi>(services =>
        {
            services.Add(http);
            services.AddServerClient<IWeatherApi>();
        }, baseUri: "http://localhost/shop");

        Assert.Equal(WeatherApi.Forecast, await client.GetForecastAsync(CancellationToken.None));
    }

    [Fact]
    public void Every_registered_operation_is_mapped_once_and_nothing_else()
    {
        var routes = server.App.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(static e => e.DisplayName?.StartsWith("Server function ", StringComparison.Ordinal) == true)
            .Select(static e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single() + " " + e.RoutePattern.RawText)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "DELETE /api/notes/{id}", "GET /api/fn/notes-api.list", "GET /api/fn/orders.fail.v1", "GET /api/fn/orders.search.v1",
                "GET /api/fn/profile.name.v1", "GET /api/notes/{id}", "GET /api/orders/{id}", "GET /api/weatherforecast",
                "PATCH /api/fn/notes-api.rename", "POST /api/fn/notes-api.clear", "POST /api/fn/notes-api.create", "PUT /api/notes/{id}",
            ],
            routes);
        Assert.Throws<InvalidOperationException>(() => server.App.MapServerFunctions());
    }
}
