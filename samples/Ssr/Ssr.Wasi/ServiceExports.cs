using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Server;
using NetWasm.UI.ServerFunctions;
using Ssr.App;

namespace Ssr.Wasi;

/// <summary>
/// The wasi:http handler: <see cref="IQuoteApi"/>'s operations (<c>/api/quotes</c>, <c>/api/quotes/search</c>), the client's
/// files (embedded resources), and every other path rendered on the server into the client's index.html.
/// </summary>
public static partial class ServiceExports
{
    // IQuoteApi's routes, each behind a guard that authorizes, validates and runs the filters, and answers in JSON or
    // MessagePack as the request's Accept header asks. A QuoteStore is created per call (its parameterless constructor).
    private static readonly ServerFunctionHost Functions = new ServerFunctionHost()
        .AddFilter(new SlowCallLog(TimeSpan.FromMilliseconds(500)))
        .Add<IQuoteApi, QuoteStore>(options => options.AllowAnonymous());

    public static async partial Task<HttpResponseMessage> Handle(HttpRequestMessage request)
    {
        // Dispose the request, even without a body: an unconsumed request body keeps the wasi:http task running, so
        // wasmtime serve never frees the instance and stops serving after about 250 requests.
        using var _ = request;
        if (await Functions.TryHandleAsync(request) is { } response)
        {
            return response;
        }

        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (HasExtension(path))
        {
            // The pages of an earlier version, kept for a rollback (NetWasmUIPreviousPublish), are not for visitors.
            var file = path.EndsWith(".nwuipage", StringComparison.Ordinal) ? null : Resource(path.TrimStart('/'));
            if (file is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var content = new StreamContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue(ContentType(path));
            return Cached(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }, FileCaching(path));
        }

        var result = await ServerRenderer.RenderAsync(
            () => new AppRoot(),
            new ServerRenderOptions
            {
                Path = request.RequestUri.PathAndQuery,
                Page = Page(),
                // The same guarded IQuoteApi as over HTTP, called in the process: no request to itself.
                Services = Functions.AddTo(new Services(), request),
            });
        return Cached(Text(HttpStatusCode.OK, ServerRenderer.InjectIntoPage(Page(), result), "text/html"), PageCaching);
    }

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

    private static HttpResponseMessage Text(HttpStatusCode status, string text, string mediaType)
    {
        var content = new StringContent(text, Encoding.UTF8, mediaType);
        return new HttpResponseMessage(status) { Content = content };
    }
}
