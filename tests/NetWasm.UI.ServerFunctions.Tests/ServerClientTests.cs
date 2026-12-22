using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace NetWasm.UI.ServerFunctions.Tests;

public sealed class ServerClientTests
{
    private static readonly ServerOperation<WeatherForecast[]> Forecast = WeatherApiOperations.GetForecastAsync;
    private static readonly ServerOperation<Order?> GetOrder = OrdersApiOperations.GetAsync;
    private static readonly ServerCodec<WeatherForecast[]> ForecastCodec = ServerCodec.Json<WeatherForecast[]>(ApiJson.Default);
    private static readonly ServerCodec<Order?> OrderCodec = ServerCodec.Json<Order?>(ApiJson.Default);

    [Fact]
    public async Task Requests_carry_the_contract_signature_and_go_under_the_base_URI()
    {
        HttpRequestMessage? sent = null;
        using var client = Client(request =>
        {
            sent = request;
            return Json("[]");
        }, "https://example.test/app");

        Assert.Empty(await client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(HttpMethod.Get, sent!.Method);
        Assert.Equal("https://example.test/app/api/weatherforecast", sent.RequestUri!.AbsoluteUri);
        Assert.Equal(Forecast.Signature, sent.Headers.GetValues(ServerOperation.SignatureHeader).Single());
        Assert.Equal("application/json", sent.Headers.Accept.Single().MediaType);
    }

    [Theory]
    [InlineData("text/html", "[]")]
    [InlineData("application/json", "{not json")]
    [InlineData("application/json", "{\"date\":1}")]
    [InlineData("application/json", "null")]
    public async Task A_success_that_is_not_the_declared_result_is_an_invalid_response(string contentType, string body)
    {
        using var client = Client(_ => Response(HttpStatusCode.OK, body, contentType));

        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(ServerFunctionError.InvalidResponse, e.Error);
    }

    [Fact]
    public async Task A_null_result_is_allowed_when_the_contract_declares_it()
    {
        using var client = Client(_ => Json("null", GetOrder.Signature));

        Assert.Null(await client.GetAsync(GetOrder, OrderCodec, "api/orders/0", CancellationToken.None));
    }

    [Theory]
    [InlineData("application/problem+json")]
    [InlineData("Application/JSON")]
    public async Task Json_media_types_are_matched_without_case(string contentType)
    {
        using var client = Client(_ => Response(HttpStatusCode.OK, "[]", contentType));

        Assert.Empty(await client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ServerFunctionError.ContractMismatch)]
    [InlineData(HttpStatusCode.Unauthorized, ServerFunctionError.Unauthenticated)]
    [InlineData(HttpStatusCode.Forbidden, ServerFunctionError.Forbidden)]
    [InlineData(HttpStatusCode.BadGateway, ServerFunctionError.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, ServerFunctionError.Unavailable)]
    [InlineData(HttpStatusCode.OK, ServerFunctionError.InvalidResponse)]
    [InlineData(HttpStatusCode.Redirect, ServerFunctionError.InvalidResponse)]
    public async Task A_response_without_a_signature_did_not_come_from_a_server_function(HttpStatusCode status, ServerFunctionError error)
    {
        using var client = Client(_ => Response(status, "<html>Sign in</html>", "text/html", signature: null));

        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(error, e.Error);
        Assert.Equal((int)status, e.StatusCode);
    }

    [Fact]
    public async Task A_response_from_another_contract_version_is_a_mismatch_even_when_it_succeeds()
    {
        using var client = Client(_ => Json("[]", "weather.forecast.v1@deadbeef"));

        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(ServerFunctionError.ContractMismatch, e.Error);
    }

    [Theory]
    [InlineData(400, ServerFunctionError.InvalidArgument)]
    [InlineData(401, ServerFunctionError.Unauthenticated)]
    [InlineData(403, ServerFunctionError.Forbidden)]
    [InlineData(404, ServerFunctionError.NotFound)]
    [InlineData(409, ServerFunctionError.ContractMismatch)]
    [InlineData(500, ServerFunctionError.Failed)]
    [InlineData(503, ServerFunctionError.Unavailable)]
    [InlineData(418, ServerFunctionError.InvalidResponse)]
    public async Task Server_function_errors_map_by_status_and_keep_the_message(int status, ServerFunctionError error)
    {
        using var client = Client(_ => Response((HttpStatusCode)status, "{\"error\":\"x\",\"extra\":[1,{\"a\":2}],\"message\":\"Nope.\"}", "application/json"));

        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(error, e.Error);
        Assert.Equal("Nope.", e.Message);
        Assert.Equal(status, e.StatusCode);
    }

    [Fact]
    public async Task An_error_without_a_readable_message_gets_a_generic_one()
    {
        using var client = Client(_ => Response(HttpStatusCode.InternalServerError, "oops", "text/plain"));

        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal("'weather.forecast.v1' failed (500).", e.Message);
    }

    [Fact]
    public async Task Network_failures_and_timeouts_are_unavailable_and_caller_cancellation_is_cancellation()
    {
        using var unreachable = Client(_ => throw new HttpRequestException("No route to host"));
        var e = await Assert.ThrowsAsync<ServerFunctionException>(() => unreachable.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);

        using var timeout = Client(_ => throw new TaskCanceledException("Timed out"));
        e = await Assert.ThrowsAsync<ServerFunctionException>(() => timeout.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", CancellationToken.None));
        Assert.Equal(ServerFunctionError.Unavailable, e.Error);

        using var cts = new CancellationTokenSource();
        using var canceled = Client(_ =>
        {
            cts.Cancel();
            throw new TaskCanceledException();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.GetAsync(Forecast, ForecastCodec, "api/weatherforecast", cts.Token));
    }

    [Fact]
    public async Task An_app_without_a_registered_HttpClient_creates_one_under_its_base_URI()
    {
        // Port 9 (discard) refuses the connection: the proxy is wired to an HttpClient it owns, under the app's base URI.
        await ClientApp.Run<IWeatherApi>(static s => s.AddServerClient<IWeatherApi>(), "http://127.0.0.1:9/", static async client =>
        {
            var e = await Assert.ThrowsAsync<ServerFunctionException>(() => client.GetForecastAsync(CancellationToken.None));
            Assert.Equal(ServerFunctionError.Unavailable, e.Error);
            Assert.Contains("weather.forecast.v1", e.Message);
        });
    }

    [Fact]
    public async Task Proxies_fill_route_values_and_leave_null_arguments_out_of_the_query_string()
    {
        var sent = new List<string>();
        var http = new HttpClient(new Handler(request =>
        {
            sent.Add(request.RequestUri!.PathAndQuery);
            return request.RequestUri.AbsolutePath.StartsWith("/base/api/orders/", StringComparison.Ordinal)
                ? Json("null", OrdersApiOperations.GetAsync.Signature)
                : Json("[]", OrdersApiOperations.SearchAsync.Signature);
        }));
        var client = ClientApp.Resolve<IOrdersApi>(s =>
        {
            s.Add(http);
            s.AddServerClient<IOrdersApi>();
        }, "http://localhost/base/");

        await client.GetAsync(-42, CancellationToken.None);
        await client.SearchAsync("Åsa & Co/?#", 3, null, true, null, CancellationToken.None);
        await client.SearchAsync("ab", 1, 5, null, "", CancellationToken.None);

        Assert.Equal(
            [
                "/base/api/orders/-42",
                "/base/api/fn/orders.search.v1?customer=%C3%85sa%20%26%20Co%2F%3F%23&take=3&paid=true",
                "/base/api/fn/orders.search.v1?customer=ab&take=1&minTotal=5&note=",
            ],
            sent);
    }

    private static ServerClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, string baseUri = "http://localhost/") =>
        new(new HttpClient(new Handler(respond)), baseUri);

    private static HttpResponseMessage Json(string body, string? signature = null) =>
        Response(HttpStatusCode.OK, body, "application/json", signature ?? Forecast.Signature);

    private static HttpResponseMessage Response(HttpStatusCode status, string body, string contentType, string? signature = "")
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (signature is not null)
        {
            response.Headers.Add(ServerOperation.SignatureHeader, signature.Length == 0 ? Forecast.Signature : signature);
        }

        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
