using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using NetWasm.UI;
using NetWasm.UI.AspNetCore;
using NetWasm.UI.Server;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Hosts a NetWasm.UI app (the project in <c>NetWasmUIClientProject</c>) in an ASP.NET Core app.</summary>
public static class NetWasmUIWebApplicationExtensions
{
    /// <summary>
    /// Serves the NetWasm.UI client: its files, and a page for every other path without a file extension (client-side
    /// routes). <c>/counter</c> gets <c>counter.html</c> when the client prerendered that route, otherwise
    /// <c>shell.html</c>, <c>404.html</c> or <c>index.html</c>, the first that exists. Call it after the app's own
    /// endpoints; they take precedence.
    /// </summary>
    /// <param name="app">The application.</param>
    /// <param name="clientPath">
    /// The client's folder, relative to the app's base directory; <c>NetWasmUIClientFolder</c> in the project file.
    /// </param>
    /// <returns>The fallback endpoint that serves the pages.</returns>
    public static IEndpointConventionBuilder MapNetWasmUI(this WebApplication app, string clientPath = "client")
    {
        ArgumentNullException.ThrowIfNull(app);
        return Map(app, clientPath, null, null);
    }

    /// <summary>
    /// Serves the NetWasm.UI client like <see cref="MapNetWasmUI(WebApplication, string)"/>, but renders the page on
    /// the server (preview): every path without a file extension renders <paramref name="root"/> at that path into
    /// <c>#app</c> of <c>shell.html</c> (or <c>index.html</c>), waits for keyed resources
    /// (<c>Resource.Create(key, ...)</c>) and writes their data into the page. The browser app hydrates the HTML
    /// instead of building it again. Call it after the app's own endpoints; they take precedence.
    /// </summary>
    /// <param name="app">The application.</param>
    /// <param name="root">Creates the app's root component, the same as the browser app mounts.</param>
    /// <param name="clientPath">
    /// The client's folder, relative to the app's base directory; <c>NetWasmUIClientFolder</c> in the project file.
    /// </param>
    /// <param name="configure">Sets the render's options per request (services, timeout); the path is already set.</param>
    /// <returns>The fallback endpoint that renders the pages.</returns>
    public static IEndpointConventionBuilder MapNetWasmUI(
        this WebApplication app,
        Func<Component> root,
        string clientPath = "client",
        Action<HttpContext, ServerRenderOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(root);
        return Map(app, clientPath, root, configure);
    }

    private static IEndpointConventionBuilder Map(
        WebApplication app,
        string clientPath,
        Func<Component>? render,
        Action<HttpContext, ServerRenderOptions>? configure)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, clientPath));
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException(
                $"The NetWasm.UI client was not found in '{root}'. Set NetWasmUIClientProject in the project file to the client's .csproj.");
        }

        var files = new PhysicalFileProvider(root);
        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".mjs"] = "text/javascript";
        types.Mappings[".wasm"] = "application/wasm";
        // Debug symbol sidecars: readable type names and stack frames in NetWasm's error messages.
        types.Mappings[".type-symbols"] = "application/octet-stream";
        types.Mappings[".method-symbols"] = "application/octet-stream";

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = files,
            ContentTypeProvider = types,
            // The app's files keep their names between builds: revalidate (cheap 304s) instead of caching stale code.
            OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
        });

        return app.MapFallback("{*path:nonfile}", async context =>
        {
            var route = context.Request.Path.Value!.Trim('/');
            var page = render is not null
                ? files.GetFileInfo("shell.html")
                : route.Length == 0 ? files.GetFileInfo("index.html") : files.GetFileInfo(route + ".html");
            foreach (var name in render is not null ? new[] { "index.html" } : new[] { "shell.html", "404.html", "index.html" })
            {
                if (page.Exists)
                {
                    break;
                }

                page = files.GetFileInfo(name);
            }

            if (!page.Exists)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var html = await File.ReadAllTextAsync(page.PhysicalPath!, context.RequestAborted);
            if (render is not null)
            {
                var options = new ServerRenderOptions
                {
                    Path = context.Request.Path.Value + context.Request.QueryString.Value,
                    BasePath = context.Request.PathBase.HasValue ? context.Request.PathBase.Value : null,
                };
                configure?.Invoke(context, options);
                var result = await ServerRenderer.RenderAsync(render, options, context.RequestAborted);
                html = ServerRenderer.InjectIntoPage(html, result);
            }

            if (((IApplicationBuilder)app).Properties.TryGetValue(ClientDevServer.PropertyKey, out var dev) && dev is ClientDevServer)
            {
                html = ClientDevServer.InjectReloadClient(html);
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.WriteAsync(html, context.RequestAborted);
        });
    }

    /// <summary>
    /// Live reload for the NetWasm.UI client, for development: republishes the client when its files (or those of the
    /// projects it references) change and reloads the browser, keeping <c>int</c>/<c>bool</c>/<c>string</c> signal
    /// values, form fields, focus and scroll position. Build errors are shown in the page. Call it before
    /// <see cref="MapNetWasmUI(WebApplication, string)"/>, typically inside <c>if (app.Environment.IsDevelopment())</c>.
    /// </summary>
    /// <param name="app">The application.</param>
    /// <returns>The application.</returns>
    public static WebApplication UseNetWasmUIDevServer(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("NetWasm.UI.DevServer");
        var settings = ClientDevSettings.Load(AppContext.BaseDirectory);
        if (settings is null)
        {
            logger.LogWarning("NetWasm.UI live reload is off: no client was built into this app (set NetWasmUIClientProject in the project file).");
            return app;
        }

        var server = new ClientDevServer(settings, logger);
        ((IApplicationBuilder)app).Properties[ClientDevServer.PropertyKey] = server;
        app.UseWebSockets();
        app.MapGet(ClientDevServer.ScriptPath, () => Results.Text(ClientDevServer.Script, "text/javascript"));
        app.Map(ClientDevServer.SocketPath, server.AcceptAsync);
        app.Lifetime.ApplicationStarted.Register(server.Start);
        app.Lifetime.ApplicationStopping.Register(server.Dispose);
        return app;
    }
}
