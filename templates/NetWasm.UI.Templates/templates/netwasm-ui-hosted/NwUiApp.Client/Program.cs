using System.Runtime.InteropServices.JavaScript;
#if (!fullstack && !ssr)
using System.Threading;
using System.Threading.Tasks;
#endif
#if (!fullstack)
using NetWasm.Browser;
#endif
using NetWasm.UI.Browser;
#if (fullstack)
using NetWasm.UI.Data;
using NetWasm.UI.ServerFunctions;
#endif
#if (ssr || fullstack)
using NwUiApp.Shared;
#endif

namespace NwUiApp.Client;

public static partial class Program
{
#if (fullstack)
#if (ssr)
    /// <summary>
    /// The server rendered the page into #app (data-nwui-hydrate), so the app adopts that DOM, and the weather page's
    /// query starts with the data the server sent with it. The API is on the same server, under the page's base path.
    /// </summary>
#else
    /// <summary>
    /// The app renders every page in the browser; the weather page's query calls the API, on the same server under the
    /// page's base path. Add server rendering with <c>dotnet new netwasm-ui-hosted --fullstack --ssr</c>.
    /// </summary>
#endif
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        // The generated IWeatherApi client: GET /api/weatherforecast, with the contract's JSON, sent with the browser's fetch.
        builder.Services.AddServerClient<IWeatherApi>();
        // One query cache for the whole app.
        builder.AddQueries();
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }
#elif (ssr)
    /// <summary>
    /// The page passes its origin: the API is served by the same server. The server rendered the page into #app
    /// (data-nwui-hydrate), so the app adopts that DOM, and the weather page starts with the data the server sent with it.
    /// </summary>
    [JSExport("start")]
    public static void Start(string origin)
    {
        var builder = NetWasmApp.CreateBuilder();
        // The browser's fetch (NetWasm.Browser) rather than HttpClient, which would add about 200 KB to the download.
        builder.Services.Add<IWeatherApi>(new HttpWeatherApi(Fetch.Default, origin + "/"));
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }
#else
    /// <summary>The page passes its origin: the API is served by the same ASP.NET Core app.</summary>
    [JSExport("start")]
    public static void Start(string origin) => Run(Fetch.Default, origin + "/");

    /// <summary>
    /// Called by publish-time prerendering (NetWasmUIPrerenderExport), which runs the app in Node without a page or a
    /// server. Requests never complete there, so pages that load data are prerendered in their loading state; the
    /// browser loads the data once the app has started.
    /// </summary>
    [JSExport("prerender")]
    public static void Prerender() => Run(new PendingFetch(), "http://localhost/");

    private static void Run(IFetchClient fetch, string baseUri)
    {
        var builder = NetWasmApp.CreateBuilder();

        // One WeatherApi for the whole app. The browser's fetch (NetWasm.Browser) rather than HttpClient, which would add
        // about 200 KB to the download.
        builder.Services.Add(new WeatherApi(fetch, baseUri));
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }

    private sealed class PendingFetch : IFetchClient
    {
        public Task<FetchResponse> SendAsync(FetchRequest request, CancellationToken cancellationToken) =>
            new TaskCompletionSource<FetchResponse>().Task;
    }
#endif
}