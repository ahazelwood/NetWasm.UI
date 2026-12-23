using NetWasm.UI.Dom;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Browser;

/// <summary>Bootstraps a NetWasm.UI application in the browser.</summary>
public static class BrowserApp
{
    private static BrowserDomHost? host;

    /// <summary>
    /// Initializes the renderer against the browser DOM, installs a <see cref="Router"/> over the
    /// History API and mounts <paramref name="root"/>. <paramref name="selector"/> is resolved inside the
    /// DOM host's root (the document by default); an empty selector mounts directly into that root.
    /// </summary>
    /// <param name="root">The root component.</param>
    /// <param name="selector">Where to mount it.</param>
    /// <param name="basePath">
    /// The path the app is served under (e.g. <c>/my-app/</c>). When null, the DOM host's <c>basePath</c> option
    /// or the document's <c>&lt;base href&gt;</c> is used. Only the first call installs the router.
    /// </param>
    public static void Start(Component root, string selector = "#app", string? basePath = null)
    {
        Initialize(basePath);
        App.Mount(root, selector);
    }

    /// <summary>
    /// Like <see cref="Start(Component, string, string?)"/>, with app-wide <paramref name="services"/> that every
    /// component can resolve with <c>Inject&lt;T&gt;()</c>. They live until <see cref="Stop"/>.
    /// <code>
    /// BrowserApp.Start(new App(), new Services().Add&lt;IApi&gt;(new HttpApi()));
    /// </code>
    /// </summary>
    public static void Start(Component root, Services services, string selector = "#app", string? basePath = null)
    {
        Initialize(basePath);
        App.Mount(root, selector, services);
    }

    /// <summary>
    /// Like <see cref="Start(Component, string, string?)"/>, with the router's opt-in features turned on, such as
    /// moving focus and announcing the page after a navigation:
    /// <code>
    /// BrowserApp.Start(new App(), new RouterOptions { Focus = true, Announce = true });
    /// </code>
    /// Only the first call installs the router, so only its options apply.
    /// </summary>
    public static void Start(Component root, RouterOptions routerOptions, string selector = "#app", string? basePath = null)
    {
        Initialize(basePath, routerOptions);
        App.Mount(root, selector);
    }

    /// <summary>
    /// Like <see cref="Start(Component, Services, string, string?)"/>, with the router's opt-in features turned on as
    /// in <see cref="Start(Component, RouterOptions, string, string?)"/>:
    /// <code>
    /// BrowserApp.Start(new App(), new Services().Add&lt;IApi&gt;(new HttpApi()), new RouterOptions { Focus = true });
    /// </code>
    /// Only the first call installs the router, so only its options apply.
    /// </summary>
    public static void Start(Component root, Services services, RouterOptions routerOptions, string selector = "#app", string? basePath = null)
    {
        // Checked before anything starts, so a null service collection can't leave a router installed with nothing mounted.
        if (services is null)
        {
            throw new System.ArgumentNullException(nameof(services));
        }

        Initialize(basePath, routerOptions);
        App.Mount(root, selector, services);
    }

    // Shared by the overloads that take RouterOptions. The router is installed as by the other overloads, then given the
    // features: Initialize(string?) stays as it was, so apps that never pass options compile to the same Wasm as before.
    private static void Initialize(string? basePath, RouterOptions routerOptions)
    {
        if (routerOptions is null)
        {
            throw new System.ArgumentNullException(nameof(routerOptions));
        }

        var first = host is null;
        Initialize(basePath);
        if (first)
        {
            PageAnnouncer.Attach(Router.Current!, routerOptions);
        }
    }

    private static void Initialize(string? basePath)
    {
        if (host is null)
        {
            InitializeHost();
            Router.Install(new BrowserHistory(), basePath ?? BrowserHistory.DocumentBasePath());
        }
    }

    // Shared by BrowserApp.Start and NetWasmApp: render into the browser DOM and route its events, once per Wasm instance.
    internal static void InitializeHost()
    {
        if (host is null)
        {
            host = new BrowserDomHost();
            Renderer.Initialize(host);
            host.Connect();
        }
    }

    /// <summary>Unmounts everything <see cref="Start(Component, string, string?)"/> mounted (see <see cref="App.Unmount"/>).</summary>
    public static void Stop() => App.Unmount();
}
