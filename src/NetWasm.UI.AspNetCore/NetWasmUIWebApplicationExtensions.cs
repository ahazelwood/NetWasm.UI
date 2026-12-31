using System.Diagnostics.Metrics;
using System.Threading.RateLimiting;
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
        return Map(app, clientPath, null, null, null, null);
    }

    /// <summary>
    /// Serves the NetWasm.UI client like <see cref="MapNetWasmUI(WebApplication, string)"/>, but renders the page on
    /// the server (preview): every path without a file extension renders <paramref name="root"/> at that path into
    /// <c>#app</c> of <c>shell.html</c> (or <c>index.html</c>), waits for keyed resources
    /// (<c>Resource.Create(key, ...)</c>) and writes their data into the page. The browser app hydrates the HTML
    /// instead of building it again. Call it after the app's own endpoints; they take precedence.
    /// </summary>
    /// <remarks>
    /// Renders run concurrently, each with its own state, up to the app's limit (<see cref="NetWasmUIOptions"/>; the
    /// defaults unless the app calls <c>AddNetWasmUI</c>). A request that gets no permit in time gets the client shell.
    /// A render holds its permit and its request (with the request's services) until every load it started has
    /// finished, after its response was sent. See docs/ssr.md, "Concurrent renders".
    /// </remarks>
    /// <param name="app">The application.</param>
    /// <param name="root">
    /// Creates the app's root component, the same as the browser app mounts; called once per render, after the render
    /// got its permit.
    /// </param>
    /// <param name="clientPath">
    /// The client's folder, relative to the app's base directory; <c>NetWasmUIClientFolder</c> in the project file.
    /// </param>
    /// <param name="configure">Sets the render's options per request (services, timeouts); the path is already set.</param>
    /// <returns>The fallback endpoint that renders the pages.</returns>
    public static IEndpointConventionBuilder MapNetWasmUI(
        this WebApplication app,
        Func<Component> root,
        string clientPath = "client",
        Action<HttpContext, ServerRenderOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(root);
        return Map(app, clientPath, root, app.Services.GetService<RenderAdmission>() ?? AppAdmission(app), null, configure);
    }

    /// <summary>
    /// Renders the page on the server like <see cref="MapNetWasmUI(WebApplication, Func{Component}, string, Action{HttpContext, ServerRenderOptions})"/>,
    /// with a new <typeparamref name="TRoot"/> as the root component and the request's services
    /// (<see cref="HttpContext.RequestServices"/>) behind the render's <see cref="ServerRenderOptions.Services"/>: a
    /// component's <c>Inject&lt;T&gt;()</c> resolves from the request's scope what the app does not register itself.
    /// Requires <c>builder.Services.AddNetWasmUI()</c>.
    /// </summary>
    /// <typeparam name="TRoot">The app's root component, the same as the browser app mounts.</typeparam>
    /// <param name="app">The application.</param>
    /// <param name="clientPath">
    /// The client's folder, relative to the app's base directory; <c>NetWasmUIClientFolder</c> in the project file.
    /// </param>
    /// <param name="configure">
    /// Sets the render's options per request (timeouts, or services in front of the request's); the path and services
    /// are already set.
    /// </param>
    /// <returns>The fallback endpoint that renders the pages.</returns>
    /// <exception cref="InvalidOperationException"><c>AddNetWasmUI</c> was not called.</exception>
    public static IEndpointConventionBuilder MapNetWasmUI<TRoot>(
        this WebApplication app,
        string clientPath = "client",
        Action<HttpContext, ServerRenderOptions>? configure = null)
        where TRoot : Component, new()
    {
        ArgumentNullException.ThrowIfNull(app);
        var admission = app.Services.GetService<RenderAdmission>() ?? throw new InvalidOperationException(
            $"MapNetWasmUI<{typeof(TRoot).Name}>() requires the NetWasm.UI services: call builder.Services.AddNetWasmUI() before builder.Build().");
        return Map(app, clientPath, static () => new TRoot(), admission, static context => new Services().AddServiceProvider(context.RequestServices), configure);
    }

    // The limit of an app that did not call AddNetWasmUI: the defaults, shared by its render endpoints.
    private static RenderAdmission AppAdmission(WebApplication app)
    {
        var properties = ((IApplicationBuilder)app).Properties;
        if (properties.TryGetValue(RenderAdmission.MeterName, out var existing) && existing is RenderAdmission admission)
        {
            return admission;
        }

        admission = new RenderAdmission(new NetWasmUIOptions(), app.Services.GetService<IMeterFactory>());
        properties[RenderAdmission.MeterName] = admission;
        app.Lifetime.ApplicationStopped.Register(admission.Dispose);
        return admission;
    }

    private static IEndpointConventionBuilder Map(
        WebApplication app,
        string clientPath,
        Func<Component>? render,
        RenderAdmission? admission,
        Func<HttpContext, Services>? services,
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

        var precompressed = PrecompressedFiles.Find(root, types);
        if (precompressed is not null)
        {
            app.Use(precompressed.InvokeAsync);
        }

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = files,
            ContentTypeProvider = precompressed ?? (IContentTypeProvider)types,
            // Files that keep their names between builds: revalidate (cheap 304s) instead of caching stale code. A
            // version's folder (NetWasmUIVersionedFiles) is named by its contents, so its files never change. An error about one
            // (a range or a condition that can't be met) must not be kept in its place. nwui.recover.js runs before the app, so
            // asking for it again would delay every visit by a round trip, and an old copy of it works.
            OnPrepareResponse = ctx =>
            {
                var path = ctx.Context.Request.Path.Value!;
                ctx.Context.Response.Headers.CacheControl =
                    ctx.Context.Response.StatusCode >= 400 ? "no-cache"
                    : IsVersioned(path) ? "public, max-age=31536000, immutable"
                    : path is "/nwui.recover.js" or "/nwui.recover.js.br" ? "public, max-age=86400"   // .br: the copy publishing compressed
                    : "no-cache";
                precompressed?.Prepare(ctx.Context);
            },
        });

        var pages = new ClientPages(app, files, render is not null);
        return app.MapFallback("{*path:nonfile}", async context =>
        {
            var page = await pages.GetAsync(context.Request.Path.Value!, context.RequestAborted);
            if (page is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (render is null)
            {
                await page.WriteAsync(context, null);
                return;
            }

            var options = new ServerRenderOptions
            {
                Path = context.Request.Path.Value + context.Request.QueryString.Value,
                BasePath = context.Request.PathBase.HasValue ? context.Request.PathBase.Value : null,
                Page = page.Html,
                Services = services?.Invoke(context),
                QueueTimeout = admission!.QueueTimeout,
            };
            configure?.Invoke(context, options);
            await RenderPageAsync(context, page, render, options, admission);
        });
    }

    // "/v/", the 16 lower-case hexadecimal digits of a version and "/", as build/versions.mjs names the folder. Exactly that:
    // a file of the app's own in a folder called v may change.
    internal static bool IsVersioned(string path) =>
        path.Length > 20 && path.StartsWith("/v/", StringComparison.Ordinal) && path[19] == '/'
        && !path.AsSpan(3, 16).ContainsAnyExcept("0123456789abcdef");

    private static async Task RenderPageAsync(
        HttpContext context,
        ClientPage page,
        Func<Component> render,
        ServerRenderOptions options,
        RenderAdmission admission)
    {
        var aborted = context.RequestAborted;
        RateLimitLease? lease;
        try
        {
            lease = await admission.AcquireAsync(options.QueueTimeout, aborted);
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            admission.Count(RenderAdmission.Aborted);
            throw;
        }

        if (lease is null)
        {
            // No permit in time: the client shell, and the browser renders the page. The root was not created.
            admission.Count(RenderAdmission.Rejected);
            await page.WriteAsync(context, null);
            return;
        }

        var outcome = RenderAdmission.Failed;
        var run = default(SerialRun<ServerRenderResult>);
        try
        {
            // Errors nothing handled go to the app's logs with the cleanup errors below, not to the process's stderr.
            // A static callback with the request as its target: a closure would cost every request an allocation for
            // an error that almost never happens. The path is read when one does, without the query string, which can
            // carry tokens (ASP.NET Core's own request logging already records it).
            run = ServerRenderer.StartIsolated(render, options, aborted, static (target, ex) =>
            {
                var request = ((HttpContext)target).Request;
                RenderLogger(request.HttpContext)?.LogError(
                    ex, "An error in a server render of {Path} reached no ErrorBoundary or App.OnError.", request.Path.Value);
            }, context);
            var result = await run.Result;
            outcome = result.TimedOut ? RenderAdmission.Partial : RenderAdmission.Full;
            await page.WriteAsync(context, result);
            // Send the page now: the render may still wait for loads it no longer needs (after a timeout).
            await context.Response.CompleteAsync();
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            outcome = RenderAdmission.Aborted;
            throw;
        }
        finally
        {
            // The permit (and the request's services) stay with the render until nothing of it can run any more.
            if (run.Completion is { } completion)
            {
                try
                {
                    await completion;
                }
                catch (Exception ex)
                {
                    // An unmount (OnCleanup, a disposed service) or a late callback threw: the response stands. The
                    // request's path, as for the errors above: options.Path carries the query string, which can hold
                    // tokens, and whatever configure set.
                    admission.CountCleanupError();
                    RenderLogger(context)?.LogError(ex, "A server render of {Path} failed after its result (in its cleanup or a late callback).", context.Request.Path.Value);
                }
            }

            admission.Release(lease);
            admission.Count(outcome);
        }
    }

    private static ILogger? RenderLogger(HttpContext context) =>
        context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("NetWasm.UI.ServerRendering");

    // A page with <base href="/"> served under a path base (UsePathBase) gets that base instead, so its relative URLs,
    // the browser router and the API clients (which read the document's base) follow it.
    internal static string WithPathBase(string html, PathString pathBase)
    {
        const string Root = "<base href=\"/\"";
        if (!pathBase.HasValue)
        {
            return html;
        }

        var at = html.IndexOf(Root, StringComparison.Ordinal);
        if (at < 0)
        {
            return html;
        }

        var slash = at + Root.Length - 2;
        return string.Concat(html.AsSpan(0, slash), pathBase.ToUriComponent(), html.AsSpan(slash));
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
