using System;
using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Browser;

/// <summary>Starts NetWasm.UI apps in the browser.</summary>
/// <remarks>
/// <code>
/// // A small app: mount AppRoot in #app.
/// NetWasmApp.Run&lt;AppRoot&gt;();
///
/// // Services, routing and several roots:
/// var builder = NetWasmApp.CreateBuilder();
/// builder.Services.AddSingleton&lt;CartStore&gt;();
/// builder.AddRouting();
/// var app = builder.Build();
/// app.Mount&lt;AppRoot&gt;("#app");
/// </code>
/// One app runs per Wasm instance at a time. Unlike <see cref="BrowserApp.Start(Component, string, string?)"/>, nothing
/// installs history unless the builder calls <see cref="NetWasmAppBuilderExtensions.AddRouting(NetWasmAppBuilder, string?)"/>.
/// </remarks>
public static class NetWasmApp
{
    [JSImport("baseUri", "nwui.dom")]
    private static extern string BaseUriJs();

    /// <summary>
    /// Creates a builder whose <see cref="NetWasmAppBuilder.BaseUri"/> is resolved once from the DOM host's
    /// <c>basePath</c> option or the document's <c>&lt;base href&gt;</c>. Starting the app connects the renderer to the
    /// browser DOM.
    /// </summary>
    public static NetWasmAppBuilder CreateBuilder() =>
        new NetWasmAppBuilder(BaseUriJs()).OnStart(BrowserApp.InitializeHost);

    /// <summary>
    /// Mounts a new <typeparamref name="TRoot"/> under <paramref name="selector"/> in an app with no services or routing,
    /// and returns the running app. When the element was prerendered with a hydration marker, the root adopts it.
    /// </summary>
    public static NetWasmApplication Run<TRoot>(string selector = "#app")
        where TRoot : Component, new() =>
        new NetWasmApplication(null, new NetWasmAppBuilder.Hook(BrowserApp.InitializeHost, null), null).Mount<TRoot>(selector);
}

/// <summary>Browser features for <see cref="NetWasmAppBuilder"/>.</summary>
public static class NetWasmAppBuilderExtensions
{
    private static NetWasmAppBuilder? routed;

    /// <summary>
    /// Installs a <see cref="Router"/> over the browser History API when the app starts, before anything renders, and
    /// removes it and its <c>popstate</c> listener when the app stops. Calling it again on the same builder does nothing.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="basePath">
    /// The path the app is served under (e.g. <c>/my-app/</c>). When null, the path of
    /// <see cref="NetWasmAppBuilder.BaseUri"/> is used.
    /// </param>
    public static NetWasmAppBuilder AddRouting(this NetWasmAppBuilder builder, string? basePath = null)
    {
        if (builder is null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        if (routed == builder)
        {
            return builder;
        }

        BrowserHistory? history = null;
        Router? router = null;
        builder
            .OnStart(() =>
            {
                history = new BrowserHistory();
                router = Router.Install(history, basePath ?? PathOf(builder.BaseUri));
            })
            .OnStop(() =>
            {
                if (Router.Current == router)
                {
                    Router.Reset();
                }

                history?.Detach();
            });
        routed = builder;
        return builder;
    }

    /// <summary>
    /// Like <see cref="AddRouting(NetWasmAppBuilder, string?)"/>, with the router's opt-in features turned on, such as
    /// moving focus and announcing the page after a navigation. Calling it after the builder already has routing does
    /// nothing, as calling <see cref="AddRouting(NetWasmAppBuilder, string?)"/> again does.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="options">The features to turn on (<see cref="RouterOptions"/>).</param>
    /// <param name="basePath">As for <see cref="AddRouting(NetWasmAppBuilder, string?)"/>.</param>
    public static NetWasmAppBuilder AddRouting(this NetWasmAppBuilder builder, RouterOptions options, string? basePath = null)
    {
        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        var first = routed != builder;
        AddRouting(builder, basePath);
        if (first)
        {
            // Runs after the start hook AddRouting added, which installed the router: the router's own code and that
            // hook stay as they were, so apps that never pass options compile to the same Wasm as before.
            builder.OnStart(() =>
            {
                if (Router.Current is { } router)
                {
                    PageAnnouncer.Attach(router, options);
                }
            });
        }

        return builder;
    }

    // "https://example.com/my-app/" -> "/my-app/". An ASCII scan: System.Uri would add to every routed app's Wasm.
    internal static string PathOf(string baseUri)
    {
        var slashes = 0;
        for (var i = 0; i < baseUri.Length; i++)
        {
            if (baseUri[i] == '/' && ++slashes == 3)
            {
                return baseUri.Substring(i);
            }
        }

        return string.Empty;
    }
}
