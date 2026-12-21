using NetWasm.UI.Data;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.ServerFunctions.Tests;

public sealed class ServerFunctionQueriesTests : IAsyncLifetime
{
    private TestApp server = null!;

    public async Task InitializeAsync() => server = await TestApp.StartAsync();

    public async Task DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task A_server_render_calls_the_service_once_for_two_readers_and_hydration_makes_no_HTTP_call()
    {
        var (direct, scope) = server.Direct<IWeatherApi>();
        ServerRenderResult result;
        using (scope)
        {
            result = await ServerRenderer.RenderAsync(static () => new WeatherPage(), new ServerRenderOptions { Services = new Services().Add(direct) });
        }

        Assert.Equal("<div><p>2 days</p><span>Mild</span></div>", result.Html);
        Assert.Equal(1, server.Calls[nameof(IWeatherApi.GetForecastAsync)]);
        var signature = "json:" + WeatherApiOperations.GetForecastAsync.Signature;
        Assert.StartsWith("{\"$:1.19:weather.forecast.v1\":\"" + signature.Length + ":" + signature + "[{", result.State);

        var proxy = ClientApp.Resolve<IWeatherApi>(services =>
        {
            var http = server.Http();
            http.BaseAddress = new Uri("http://localhost/");
            services.Add(http);
            services.AddServerClient<IWeatherApi>();
        });
        using var client = new QueryClient();
        using var r = TestRenderer.Hydrate(new WeatherPage(), result.State, new Services().Add(client).Add(proxy));

        Assert.Equal("2 days", r.Find("p").Text);
        Assert.Equal("Mild", r.Find("span").Text);
        Assert.Equal(1, server.Calls[nameof(IWeatherApi.GetForecastAsync)]);
    }

    [Theory]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    public async Task Transfer_state_is_read_only_in_the_format_it_was_written_in(bool serverMessagePack, bool clientMessagePack, int fetches)
    {
        await using var app = await TestApp.StartAsync(messagePack: serverMessagePack);
        var (direct, scope) = app.Direct<IWeatherApi>();
        ServerRenderResult result;
        using (scope)
        {
            result = await ServerRenderer.RenderAsync(static () => new WeatherPage(), new ServerRenderOptions { Services = new Services().Add(direct) });
        }

        var signature = (serverMessagePack ? "mp:" : "json:") + WeatherApiOperations.GetForecastAsync.Signature;
        Assert.Contains(signature.Length + ":" + signature + (serverMessagePack ? "kp" : "[{"), result.State);

        var proxy = ClientApp.Resolve<IWeatherApi>(services =>
        {
            var http = app.Http();
            http.BaseAddress = new Uri("http://localhost/");
            services.Add(http);
            if (clientMessagePack)
            {
                services.AddServerClient<IWeatherApi>(o => o.UseMessagePack());
            }
            else
            {
                services.AddServerClient<IWeatherApi>();
            }
        });
        using var client = new QueryClient();
        using var r = TestRenderer.Hydrate(new WeatherPage(), result.State, new Services().Add(client).Add(proxy));

        await WaitFor(r, "2 days");
        Assert.Equal("Mild", r.Find("span").Text);
        Assert.Equal(1 + fetches, app.Calls[nameof(IWeatherApi.GetForecastAsync)]);
    }

    [Fact]
    public async Task An_operation_without_transfer_is_shared_but_not_written_to_the_page()
    {
        var (direct, scope) = server.Direct<IOrdersApi>("ada", "staff");
        using (scope)
        {
            var result = await ServerRenderer.RenderAsync(() => new Lambda(() => Div(
                Customer(direct.GetQuery(7)),
                Customer(direct.GetQuery(7)),
                Customer(direct.GetQuery(8)))), new ServerRenderOptions { Services = new Services().Add(direct) });

            Assert.Equal("<div><p>Ada</p><p>Ada</p><p>Ada</p></div>", result.Html);
            Assert.Null(result.State);
        }

        Assert.Equal(2, server.Calls[nameof(IOrdersApi.GetAsync)]);
    }

    [Fact]
    public void Request_keys_are_versioned_by_operation_ID_and_encode_every_argument_unambiguously()
    {
        var api = new OrdersApi(new Calls());

        Assert.Equal("1.16:orders.search.v1s4:a:b,i3;l-5;tn", api.SearchRequest("a:b,", 3, -5, true, null).Key.ToString());
        Assert.NotEqual(api.SearchRequest("a", 1, null, null, "b").Key, api.SearchRequest("a", 1, null, null, null).Key);
        Assert.Same(api, api.GetRequest(1).Source);
        Assert.Null(api.GetRequest(1).Transfer);
        Assert.Null(new WeatherApi(new Calls()).GetForecastRequest().Transfer);
    }

    [Fact]
    public async Task A_reactive_request_follows_its_signal_and_loads_through_the_HTTP_client()
    {
        var http = server.Http("ada", "staff");
        http.BaseAddress = new Uri("http://localhost/");
        var proxy = ClientApp.Resolve<IOrdersApi>(services =>
        {
            services.Add(http);
            services.AddServerClient<IOrdersApi>();
        });
        var id = new Signal<int>(1);
        using var client = new QueryClient();
        using var r = TestRenderer.Render(
            new Lambda(() => Customer(Query.Create(() => proxy.GetRequest(id.Value)), static o => o.Id.ToString())),
            new Services().Add(client));

        await WaitFor(r, "1");
        id.Value = 2;
        await WaitFor(r, "2");
        Assert.Equal(2, server.Calls[nameof(IOrdersApi.GetAsync)]);
    }

    [Fact]
    public async Task The_app_builder_registers_queries_in_either_order_with_the_server_client()
    {
        foreach (var queriesFirst in new[] { true, false })
        {
            var http = server.Http();
            http.BaseAddress = new Uri("http://localhost/");
            var builder = new NetWasmAppBuilder("http://localhost/");
            if (queriesFirst)
            {
                builder.AddQueries();
            }

            builder.Services.Add(http);
            builder.Services.AddServerClient<IWeatherApi>();
            if (!queriesFirst)
            {
                builder.AddQueries();
            }

            using var renderer = TestRenderer.Render(new Lambda(static () => P("probe")));
            App.Unmount();
            var app = builder.Build();
            try
            {
                QueryClient? a = null, b = null;
                app.Mount(new Lambda(() =>
                {
                    a = Inject<QueryClient>();
                    b = Inject<QueryClient>();
                    return P(Inject<IWeatherApi>().GetForecastQuery().ToString());
                }));
                Assert.NotNull(a);
                Assert.Same(a, b);
            }
            finally
            {
                app.Stop();
            }
        }
    }

    private static Node Customer(Query<Order?> query, Func<Order, string>? text = null) =>
        P(Text(() => query.Value is { } o ? (text ?? (static o => o.Customer))(o) : ""));

    private static async Task WaitFor(TestRenderer r, string text)
    {
        for (var i = 0; i < 200 && r.Find("p").Text != text; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(text, r.Find("p").Text);
    }

    private sealed class WeatherPage : Component
    {
        protected override Node Build()
        {
            var api = Inject<IWeatherApi>();
            var days = api.GetForecastQuery();
            var first = api.GetForecastQuery();
            return Div(
                P(Text(() => days.Value is { } d ? d.Length + " days" : "")),
                Span(Text(() => first.Value is { Length: > 0 } d ? d[0].Summary : "")));
        }
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }
}
