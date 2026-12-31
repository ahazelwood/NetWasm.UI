using System;
using System.IO;
#if (!ssr && !fullstack)
using System.Linq;
#endif
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
#if (!ssr && !fullstack)
using System.Text.Json;
using System.Text.Json.Serialization;
#endif
using System.Threading.Tasks;
#if (ssr)
using NetWasm.UI;
using NetWasm.UI.Server;
#endif
#if (fullstack)
using NetWasm.UI.ServerFunctions;
#endif
using NwUiApp.Shared;

namespace NwUiApp.Server;

#if (ssr)
/// <summary>
/// The wasi:http handler: <c>/api/weatherforecast</c>, the client's files (embedded resources), and every other path
/// rendered on the server — AppRoot from NwUiApp.Shared, into #app of the client's index.html, with the data the
/// page loaded. The browser app hydrates it.
/// </summary>
#else
/// <summary>
/// The wasi:http handler: <c>/api/weatherforecast</c>, the client's files (embedded resources), and a page for every
/// other path. The client prerenders its routes (see NwUiApp.Client.csproj), so /counter gets counter.html and shows
/// content before the Wasm has loaded; other routes get the bare shell.html and render in the browser.
/// </summary>
#endif
public static partial class ServiceExports
{
#if (fullstack)
    // IWeatherApi's endpoint, generated from the contract: GET /api/weatherforecast, behind a guard that authorizes and
    // validates every call and answers in JSON (or MessagePack, if the request's Accept header asks for it). Anyone may
    // read the forecast.
    private static readonly ServerFunctionHost Functions = new ServerFunctionHost()
        .Add<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());

#endif
#if (ssr || fullstack)
    public static async partial Task<HttpResponseMessage> Handle(HttpRequestMessage request)
#else
    public static partial Task<HttpResponseMessage> Handle(HttpRequestMessage request) =>
        Task.FromResult(Respond(request));

    private static HttpResponseMessage Respond(HttpRequestMessage request)
#endif
    {
        // Dispose the request, even without a body: an unconsumed request body keeps the wasi:http task running, so
        // wasmtime serve never frees the instance and stops serving after about 250 requests.
        using var _ = request;
#if (fullstack)
        if (await Functions.TryHandleAsync(request) is { } response)
        {
            return response;
        }

        var path = request.RequestUri!.AbsolutePath;
#else
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/weatherforecast")
        {
#if (ssr)
            return Text(ApiJson.Serialize(WeatherStore.Forecast()), "application/json");
#else
            return Text(JsonSerializer.Serialize(Forecast(), ServerJson.Default.WeatherForecastArray), "application/json");
#endif
        }
#endif

        // Unknown API paths are 404s, not client routes.
        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (HasExtension(path))
        {
            // The pages of an earlier version, kept for a rollback (NetWasmUIPreviousPublish), are not for visitors.
            var file = path.EndsWith(".nwuipage", StringComparison.Ordinal) ? null : Resource(path.TrimStart('/'));
            return file is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Cached(File(file, ContentType(path)), FileCaching(path));
        }

#if (ssr)
        var result = await ServerRenderer.RenderAsync(
            () => new AppRoot(),
            new ServerRenderOptions
            {
                Path = request.RequestUri.PathAndQuery,
                Page = Page(),
#if (fullstack)
                // The same guarded IWeatherApi as over HTTP, called in the process: no request to itself.
                Services = Functions.AddTo(new Services(), request),
#else
                Services = new Services().Add<IWeatherApi>(new WeatherStore()),
#endif
            });
        return Cached(Text(ServerRenderer.InjectIntoPage(Page(), result), "text/html"), PageCaching);
#else
        // A prerendered page for the route (/counter → counter.html), else the shell that renders in the browser.
        var page = path == "/" ? Resource("index.html")
            : Resource(path.Trim('/') + ".html") ?? Resource("shell.html") ?? Resource("index.html");
        return page is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Cached(File(page, "text/html"), PageCaching);
#endif
    }

#if (ssr)
    private static string? page;

    private static string Page()
    {
        if (page is null)
        {
            using var reader = new StreamReader(Resource("index.html")!, Encoding.UTF8);
            page = reader.ReadToEnd();
        }

        return page;
    }
#elif (!fullstack)
    private static readonly string[] Summaries =
        ["Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"];

    private static WeatherForecast[] Forecast() =>
        Enumerable.Range(1, 5).Select(i => new WeatherForecast
        {
            Date = DateTime.UtcNow.Date.AddDays(i),
            TemperatureC = Random.Shared.Next(-20, 55),
            Summary = Summaries[Random.Shared.Next(Summaries.Length)],
        }).ToArray();
#endif

    private static Stream? Resource(string name) =>
        typeof(ServiceExports).Assembly.GetManifestResourceStream("client/" + name);

    private static bool HasExtension(string path)
    {
        var slash = path.LastIndexOf('/');
        return path.IndexOf('.', slash + 1) >= 0;
    }

    private static string ContentType(string path) =>
        path.EndsWith(".html", StringComparison.Ordinal) ? "text/html"
        : path.EndsWith(".mjs", StringComparison.Ordinal) || path.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript"
        : path.EndsWith(".wasm", StringComparison.Ordinal) ? "application/wasm"
        : path.EndsWith(".css", StringComparison.Ordinal) ? "text/css"
        : path.EndsWith(".svg", StringComparison.Ordinal) ? "image/svg+xml"
        : path.EndsWith(".json", StringComparison.Ordinal) ? "application/json"
        : "application/octet-stream";

    // A version's folder (NetWasmUIVersionedFiles in the client's project) is named by its contents, so browsers may keep its
    // files. Everything else is asked for again.
    private static string FileCaching(string path) =>
        IsVersioned(path) ? "public, max-age=31536000, immutable"
        : path == "/nwui.recover.js" ? "public, max-age=86400"   // it runs before the app, and an old copy of it works
        : "no-cache";

    // Pages, whatever their path: they say which version to load, and a render can hold a user's data, which a shared cache
    // must never store.
    private const string PageCaching = "private, no-cache";

    private static HttpResponseMessage Cached(HttpResponseMessage response, string caching)
    {
        response.Headers.TryAddWithoutValidation("Cache-Control", caching);
        return response;
    }

    // /v/<16 characters of 0-9 and a-f>/…
    private static bool IsVersioned(string path)
    {
        if (path.Length <= 20 || !path.StartsWith("/v/", StringComparison.Ordinal) || path[19] != '/')
        {
            return false;
        }

        for (var i = 3; i < 19; i++)
        {
            if (path[i] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    private static HttpResponseMessage File(Stream file, string mediaType)
    {
        var content = new StreamContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Text(string text, string mediaType) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, mediaType) };
}
#if (!ssr && !fullstack)

/// <summary>System.Text.Json source generation: NetWasm has no reflection-based serializer.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
internal sealed partial class ServerJson : JsonSerializerContext
{
}
#endif