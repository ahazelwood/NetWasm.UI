using System;

namespace NetWasm.UI;

/// <summary>
/// Configures a <see cref="NetWasmApplication"/>: its <see cref="Services"/> and what runs when it starts and stops.
/// In the browser, create one with <c>NetWasmApp.CreateBuilder()</c>:
/// <code>
/// var builder = NetWasmApp.CreateBuilder();
/// builder.Services.AddSingleton&lt;CartStore&gt;();
/// builder.AddRouting();
/// var app = builder.Build();
/// app.Mount&lt;AppRoot&gt;("#app");
/// </code>
/// </summary>
/// <remarks>
/// Extensions (routing, server clients, queries) build on <see cref="Services"/>, <see cref="BaseUri"/>,
/// <see cref="OnStart"/> and <see cref="OnStop"/>; nothing here installs history, fetches or mounts.
/// </remarks>
public sealed class NetWasmAppBuilder
{
    private Hook? firstStart;
    private Hook? lastStart;
    private Hook? stops; // newest first: stop callbacks run in reverse order
    private bool built;

    /// <summary>Creates a builder for an app served under <paramref name="baseUri"/>.</summary>
    /// <param name="baseUri">The absolute URL the app is served under (<c>https://example.com/my-app/</c>); a trailing slash is added when missing.</param>
    public NetWasmAppBuilder(string baseUri)
    {
        if (baseUri is null)
        {
            throw new ArgumentNullException(nameof(baseUri));
        }

        BaseUri = baseUri.Length > 0 && baseUri[baseUri.Length - 1] == '/' ? baseUri : baseUri + "/";
        Services = new NetWasmAppServices(BaseUri);
    }

    /// <summary>The app's singleton and borrowed services.</summary>
    public NetWasmAppServices Services { get; }

    /// <summary>
    /// The absolute URL the app is served under, with a trailing slash (<c>https://example.com/my-app/</c>). In the
    /// browser it is resolved once from the DOM host's <c>basePath</c> option or the document's <c>&lt;base href&gt;</c>;
    /// routing and HTTP clients resolve against it.
    /// </summary>
    public string BaseUri { get; }

    /// <summary>
    /// Adds <paramref name="callback"/> to run once when the app starts: on its first mount, before anything renders, in
    /// registration order. It runs in the app scope, so it can inject app services.
    /// </summary>
    public NetWasmAppBuilder OnStart(Action callback)
    {
        EnsureNotBuilt();
        var hook = new Hook(callback ?? throw new ArgumentNullException(nameof(callback)), null);
        if (lastStart is null)
        {
            firstStart = hook;
        }
        else
        {
            lastStart.Next = hook;
        }

        lastStart = hook;
        return this;
    }

    /// <summary>
    /// Adds <paramref name="callback"/> to run once when a started app stops, after its roots are unmounted and before its
    /// singletons are disposed. Stop callbacks run in reverse registration order.
    /// </summary>
    public NetWasmAppBuilder OnStop(Action callback)
    {
        EnsureNotBuilt();
        stops = new Hook(callback ?? throw new ArgumentNullException(nameof(callback)), stops);
        return this;
    }

    /// <summary>Freezes the registrations and creates the app. It starts on its first <see cref="NetWasmApplication.Mount(Component, string)"/>.</summary>
    /// <exception cref="InvalidOperationException">The builder has already built an app.</exception>
    public NetWasmApplication Build()
    {
        EnsureNotBuilt();
        built = true;
        return new NetWasmApplication(Services.Freeze(), firstStart, stops);
    }

    private void EnsureNotBuilt()
    {
        if (built)
        {
            throw new InvalidOperationException("NetWasmAppBuilder.Build() has already been called: a builder builds one app.");
        }
    }

    // Disposable so that stop callbacks run through Scope.TryDispose, which keeps the first error.
    internal sealed class Hook : IDisposable
    {
        public Hook(Action run, Hook? next)
        {
            Run = run;
            Next = next;
        }

        public Action Run { get; }

        public Hook? Next { get; set; }

        public void Dispose() => Run();
    }
}
