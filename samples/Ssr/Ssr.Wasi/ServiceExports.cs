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
            var file = Resource(path.TrimStart('/'));
            if (file is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var content = new StreamContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue(ContentType(path));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        var result = await ServerRenderer.RenderAsync(
            () => new AppRoot(),
            new ServerRenderOptions
            {
                Path = request.RequestUri.PathAndQuery,
                // The same guarded IQuoteApi as over HTTP, called in the process: no request to itself.
                Services = Functions.AddTo(new Services(), request),
            });
        return Text(HttpStatusCode.OK, ServerRenderer.InjectIntoPage(Page(), result), "text/html");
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

    private static HttpResponseMessage Text(HttpStatusCode status, string text, string mediaType)
    {
        var content = new StringContent(text, Encoding.UTF8, mediaType);
        return new HttpResponseMessage(status) { Content = content };
    }
}
