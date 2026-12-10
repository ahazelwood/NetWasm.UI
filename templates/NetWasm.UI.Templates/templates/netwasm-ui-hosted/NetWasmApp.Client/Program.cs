using System;
using System.Net.Http;
using System.Runtime.InteropServices.JavaScript;
#if (!ssr)
using System.Threading;
using System.Threading.Tasks;
#endif
using NetWasm.UI;
using NetWasm.UI.Browser;
#if (ssr)
using NetWasmApp.Shared;
#endif

namespace NetWasmApp.Client;

public static partial class Program
{
#if (ssr)
    /// <summary>
    /// The page passes its origin: the API is served by the same server. The server rendered the page into #app
    /// (data-nwui-hydrate), so the app adopts that DOM, and the weather page starts with the data the server sent with it.
    /// </summary>
    [JSExport("start")]
    public static void Start(string origin)
    {
        var services = new Services()
            .Add<IWeatherApi>(new HttpWeatherApi(new HttpClient { BaseAddress = new Uri(origin + "/") }));
        BrowserApp.Start(new AppRoot(), services, "#app");
    }
#else
    /// <summary>The page passes its origin: the API is served by the same ASP.NET Core app.</summary>
    [JSExport("start")]
    public static void Start(string origin)
    {
        var services = new Services()
            .Add(new HttpClient { BaseAddress = new Uri(origin + "/") })
            .AddLazy<WeatherApi>();
        BrowserApp.Start(new AppRoot(), services, "#app");
    }

    /// <summary>
    /// Called by publish-time prerendering (NetWasmUIPrerenderExport), which runs the app in Node without a page or a
    /// server. Requests never complete there, so pages that load data are prerendered in their loading state; the
    /// browser loads the data once the app has started.
    /// </summary>
    [JSExport("prerender")]
    public static void Prerender()
    {
        var services = new Services()
            .Add(new HttpClient(new PendingHandler()) { BaseAddress = new Uri("http://localhost/") })
            .AddLazy<WeatherApi>();
        BrowserApp.Start(new AppRoot(), services, "#app");
    }

    private sealed class PendingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            new TaskCompletionSource<HttpResponseMessage>().Task;
    }
#endif
}