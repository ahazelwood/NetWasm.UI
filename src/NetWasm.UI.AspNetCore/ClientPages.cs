using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.FileProviders;

namespace NetWasm.UI.AspNetCore;

/// <summary>
/// The pages of one <c>MapNetWasmUI</c> endpoint, each read from the client's folder once. With the dev server
/// (<c>UseNetWasmUIDevServer</c>), a page is read again after the client was republished.
/// </summary>
internal sealed class ClientPages(IApplicationBuilder app, PhysicalFileProvider files, bool render)
{
    private static readonly string[] RenderFallbacks = ["index.html"];
    private static readonly string[] RouteFallbacks = ["shell.html", "404.html", "index.html"];

    // Static pages by physical path: only files that exist, so as many entries as the client has pages.
    private readonly ConcurrentDictionary<string, ClientPage> pages = new(StringComparer.Ordinal);
    private Resolved? renderPage;
    private ClientDevServer? dev;
    private bool devRead;

    /// <summary>The page for the request's path; null when the client has none (not even a fallback).</summary>
    public ValueTask<ClientPage?> GetAsync(string path, CancellationToken cancellationToken)
    {
        var version = Dev?.Version ?? 0;
        if (render)
        {
            // A render always gets the same page (shell.html or index.html): no file system access per request.
            return renderPage is { } resolved && resolved.Version == version
                ? new ValueTask<ClientPage?>(resolved.Page)
                : LoadRenderPageAsync(version, cancellationToken);
        }

        var route = path.Trim('/');
        var file = Find(route.Length == 0 ? "index.html" : route + ".html", RouteFallbacks);
        if (file is null)
        {
            return new ValueTask<ClientPage?>((ClientPage?)null);
        }

        return pages.TryGetValue(file.PhysicalPath!, out var page) && page.Version == version
            ? new ValueTask<ClientPage?>(page)
            : LoadAsync(file.PhysicalPath!, version, cancellationToken);
    }

    // The dev server registers itself before the endpoint gets requests (UseNetWasmUIDevServer before MapNetWasmUI).
    private ClientDevServer? Dev
    {
        get
        {
            if (!Volatile.Read(ref devRead))
            {
                dev = app.Properties.TryGetValue(ClientDevServer.PropertyKey, out var value) ? value as ClientDevServer : null;
                Volatile.Write(ref devRead, true);
            }

            return dev;
        }
    }

    private async ValueTask<ClientPage?> LoadRenderPageAsync(int version, CancellationToken cancellationToken)
    {
        // Without a page, look again on the next request rather than keep the 404.
        var file = Find("shell.html", RenderFallbacks);
        if (file is null)
        {
            return null;
        }

        var page = await ReadAsync(file.PhysicalPath!, version, cancellationToken);
        renderPage = new Resolved(page, version);
        return page;
    }

    private async ValueTask<ClientPage?> LoadAsync(string path, int version, CancellationToken cancellationToken)
    {
        var page = await ReadAsync(path, version, cancellationToken);
        pages[path] = page;
        return page;
    }

    // The version is read before the file: a republish while it is read makes the next request read it again.
    private async Task<ClientPage> ReadAsync(string path, int version, CancellationToken cancellationToken) =>
        new(await File.ReadAllTextAsync(path, cancellationToken), Dev is not null, version);

    private IFileInfo? Find(string name, string[] fallbacks)
    {
        var file = files.GetFileInfo(name);
        foreach (var fallback in fallbacks)
        {
            if (file.Exists)
            {
                break;
            }

            file = files.GetFileInfo(fallback);
        }

        return file.Exists ? file : null;
    }

    private sealed record Resolved(ClientPage Page, int Version);
}
