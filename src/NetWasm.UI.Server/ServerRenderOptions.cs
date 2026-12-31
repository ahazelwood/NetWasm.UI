using System;

namespace NetWasm.UI.Server;

/// <summary>Options for <see cref="ServerRenderer.RenderAsync"/>.</summary>
public sealed class ServerRenderOptions
{
    /// <summary>The request path (and query) the router starts at, as <c>location.pathname + location.search</c>. Default <c>/</c>.</summary>
    public string Path { get; set; } = "/";

    /// <summary>The app's base path, as passed to <c>Router.Install</c> in the browser; null for none.</summary>
    public string? BasePath { get; set; }

    /// <summary>
    /// The client's page (index.html) the render goes into; null when the app doesn't list files as
    /// <c>NetWasmUIVersionedFile</c>. The page says where they are, so that <c>~/</c> in a template and <c>Html.Asset</c> give the
    /// address here that they give in the browser. <c>MapNetWasmUI</c> sets it.
    /// </summary>
    public string? Page { get; set; }

    /// <summary>App-wide services for the render, as passed to <c>App.Mount</c>; null for none.</summary>
    public Services? Services { get; set; }

    /// <summary>
    /// How long the render waits for resources to load. When it passes, the HTML is written as it is (loading
    /// states included) and the browser loads the rest. Default 2 seconds: a slow resource holds the render's turn
    /// (with <see cref="ServerRenderer.RenderAsync"/>, which runs renders one at a time) or its permit (with ASP.NET
    /// Core's <c>MapNetWasmUI</c>), delaying the requests behind it.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the render waits for its turn behind other renders. When it passes, nothing is rendered
    /// (<see cref="ServerRenderResult.Rendered"/> is false), <see cref="ServerRenderer.InjectIntoPage"/> returns the page
    /// unchanged, and the browser app renders the page itself. Default 1 second; <c>MapNetWasmUI</c> starts each
    /// request's options with <c>NetWasmUIOptions.QueueTimeout</c>.
    /// </summary>
    public TimeSpan QueueTimeout { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>The result of a server render.</summary>
public sealed class ServerRenderResult
{
    internal ServerRenderResult(string html, string? state, bool timedOut, bool rendered = true, string? title = null)
    {
        Html = html;
        State = state;
        TimedOut = timedOut;
        Rendered = rendered;
        Title = title;
    }

    /// <summary>
    /// The title the render set (a route's title or a <c>PageTitle</c>); null or empty keeps the page's own. The page
    /// writers put it in <c>&lt;title&gt;</c>, as prerendering does.
    /// </summary>
    internal string? Title { get; }

    /// <summary>
    /// False when the render did not get its turn within <see cref="ServerRenderOptions.QueueTimeout"/>: there is no
    /// HTML, and the browser app renders the page itself.
    /// </summary>
    public bool Rendered { get; }

    /// <summary>The app's HTML: the content of the mount element.</summary>
    public string Html { get; }

    /// <summary>
    /// The data of the keyed resources (<c>Resource.Create(key, ...)</c>) the render loaded, as JSON for the
    /// <c>nwui-state</c> script element; null when there is none.
    /// </summary>
    public string? State { get; }

    /// <summary>True when <see cref="ServerRenderOptions.Timeout"/> passed before every resource had loaded.</summary>
    public bool TimedOut { get; }
}
