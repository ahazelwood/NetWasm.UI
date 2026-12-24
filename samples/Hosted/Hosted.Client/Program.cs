using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.Browser;
using NetWasm.UI.Browser;

namespace Hosted.Client;

public static partial class Program
{
    /// <summary>The page passes its origin: the API is served by the same ASP.NET Core app.</summary>
    [JSExport("start")]
    // The browser's fetch (NetWasm.Browser) rather than HttpClient, which would add about 200 KB to the download.
    public static void Start(string origin) => Run(new WeatherApi(Fetch.Default, origin + "/"));

    /// <summary>
    /// Called by publish-time prerendering (NetWasmUIPrerenderExport), which runs the app in Node without a page or a
    /// server. Requests never complete there, so pages that load data are prerendered in their loading state; the
    /// browser loads the data once the app has started.
    /// </summary>
    [JSExport("prerender")]
    public static void Prerender() => Run(new WeatherApi(new PendingFetch(), "http://localhost/"));

    private static void Run(WeatherApi api)
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.Add(api);
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }

    private sealed class PendingFetch : IFetchClient
    {
        public Task<FetchResponse> SendAsync(FetchRequest request, CancellationToken cancellationToken) =>
            new TaskCompletionSource<FetchResponse>().Task;
    }
}