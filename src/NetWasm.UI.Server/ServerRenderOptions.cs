using System;

namespace NetWasm.UI.Server;

/// <summary>Options for <see cref="ServerRenderer.RenderAsync"/>.</summary>
public sealed class ServerRenderOptions
{
    /// <summary>The request path (and query) the router starts at, as <c>location.pathname + location.search</c>. Default <c>/</c>.</summary>
    public string Path { get; set; } = "/";

    /// <summary>The app's base path, as passed to <c>Router.Install</c> in the browser; null for none.</summary>
    public string? BasePath { get; set; }

    /// <summary>App-wide services for the render, as passed to <c>App.Mount</c>; null for none.</summary>
    public Services? Services { get; set; }

    /// <summary>
    /// How long the render waits for resources to load. When it passes, the HTML is written as it is (loading
    /// states included) and the browser loads the rest. Default 10 seconds.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>The result of a server render.</summary>
public sealed class ServerRenderResult
{
    internal ServerRenderResult(string html, string? state, bool timedOut)
    {
        Html = html;
        State = state;
        TimedOut = timedOut;
    }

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
