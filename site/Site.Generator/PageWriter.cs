using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Site.Generator;

/// <summary>A page to write: its route, head metadata and the body HTML.</summary>
internal sealed class PageInfo
{
    /// <summary>The URL path (<c>/docs/routing/</c>); the page goes to <c>docs/routing/index.html</c>.</summary>
    public required string Route { get; init; }

    /// <summary>The title without the " – NetWasm.UI" suffix; empty for the home page.</summary>
    public required string Title { get; init; }

    public required string Description { get; init; }

    /// <summary>Everything inside &lt;body&gt; the shell rendered.</summary>
    public required string Body { get; init; }

    /// <summary>The page has a hydrated island, so it loads the client.</summary>
    public bool Island { get; init; }

    /// <summary>The island's transfer state (JSON), if any.</summary>
    public string? State { get; init; }

    /// <summary>JSON-LD structured data, if any.</summary>
    public string? JsonLd { get; init; }

    /// <summary>Not for search engines (404).</summary>
    public bool NoIndex { get; init; }

    /// <summary>The og:type.</summary>
    public string Type { get; init; } = "website";
}

/// <summary>
/// The site's static files with content hashes in their names (cached for a year) and the HTML around every page.
/// </summary>
internal sealed partial class PageWriter
{
    private readonly string outDir;
    private readonly List<string> clientPreloads = [];

    public PageWriter(string outDir, string wwwroot, string clientDir, string hydrateJs)
    {
        this.outDir = outDir;
        var assets = Path.Combine(outDir, "assets");
        Directory.CreateDirectory(assets);

        // The client, under a folder named by the hash of all its files: its modules import each other by relative URL.
        var clientHash = HashFiles(clientDir);
        var clientUrl = "/_app/" + clientHash + "/";
        CopyDirectory(clientDir, Path.Combine(outDir, "_app", clientHash));
        var siteMjs = File.ReadAllText(Path.Combine(clientDir, "Site.mjs"));
        foreach (Match array in PreloadArray().Matches(siteMjs))
        {
            var modules = array.Groups["kind"].Value == "modulepreload";
            foreach (Match item in Quoted().Matches(array.Groups["items"].Value))
            {
                var url = clientUrl + item.Groups[1].Value.TrimStart('.', '/');
                // The second array is fetched (even its .mjs), so the preload is one that fetch reuses.
                clientPreloads.Add(modules
                    ? $"<link rel=\"modulepreload\" href=\"{url}\">"
                    : $"<link rel=\"preload\" as=\"fetch\" crossorigin href=\"{url}\">");
            }
        }

        if (clientPreloads.Count == 0)
        {
            throw new InvalidOperationException("Found no preloads in " + Path.Combine(clientDir, "Site.mjs") + ": has NetWasm.Sdk changed it?");
        }

        var appMjs = File.ReadAllText(Path.Combine(wwwroot, "app.mjs"));
        if (!appMjs.Contains("/browser/Site.mjs", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("wwwroot/app.mjs must import /browser/Site.mjs.");
        }

        AppJs = Write(assets, "app", ".mjs", appMjs.Replace("/browser/Site.mjs", clientUrl + "Site.mjs", StringComparison.Ordinal));
        var siteJs = File.ReadAllText(Path.Combine(wwwroot, "site.js"));
        if (!siteJs.Contains("/assets/app.mjs", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("wwwroot/site.js must import /assets/app.mjs.");
        }

        SiteJs = Write(assets, "site", ".js", siteJs.Replace("/assets/app.mjs", AppJs, StringComparison.Ordinal));
        SiteCss = Write(assets, "site", ".css", File.ReadAllText(Path.Combine(wwwroot, "site.css")));
        HydrateJs = Write(assets, "hydrate", ".js", StripComments(hydrateJs));

        // Libraries a demo imports on demand. Their names hold their version (see vendor/README.md).
        foreach (var file in Directory.GetFiles(Path.Combine(wwwroot, "vendor")))
        {
            if (!file.EndsWith(".md", StringComparison.Ordinal))
            {
                File.Copy(file, Path.Combine(assets, Path.GetFileName(file)), overwrite: true);
            }
        }

        File.Copy(Path.Combine(wwwroot, "favicon.svg"), Path.Combine(outDir, "favicon.svg"), overwrite: true);
    }

    public string AppJs { get; }

    public string SiteJs { get; }

    public string SiteCss { get; }

    public string HydrateJs { get; }

    /// <summary>Writes <paramref name="page"/> to its index.html (or 404.html).</summary>
    public void Write(PageInfo page)
    {
        var title = SiteLinks.FullTitle(page.Title);
        var canonical = SiteLinks.Origin + page.Route;
        var sb = new StringBuilder(page.Body.Length + (page.State?.Length ?? 0) + 4096);
        sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
            .Append("<title>").Append(Escape(title)).Append("</title>\n")
            .Append("<meta name=\"description\" content=\"").Append(Escape(page.Description)).Append("\">\n");
        if (page.NoIndex)
        {
            sb.Append("<meta name=\"robots\" content=\"noindex\">\n");
        }
        else
        {
            sb.Append("<link rel=\"canonical\" href=\"").Append(canonical).Append("\">\n");
        }

        sb.Append("<link rel=\"stylesheet\" href=\"").Append(SiteCss).Append("\">\n");
        if (page.Island)
        {
            sb.Append("<link rel=\"modulepreload\" href=\"").Append(AppJs).Append("\">\n");
            foreach (var preload in clientPreloads)
            {
                sb.Append(preload).Append('\n');
            }
        }

        sb.Append("<script type=\"module\" src=\"").Append(SiteJs).Append("\"></script>\n")
            .Append("<link rel=\"icon\" href=\"/favicon.svg\" type=\"image/svg+xml\">\n")
            .Append("<meta name=\"theme-color\" content=\"#0b0b14\">\n")
            .Append("<meta property=\"og:type\" content=\"").Append(page.Type).Append("\">\n")
            .Append("<meta property=\"og:site_name\" content=\"NetWasm.UI\">\n")
            .Append("<meta property=\"og:title\" content=\"").Append(Escape(page.Title.Length == 0 ? title : page.Title)).Append("\">\n")
            .Append("<meta property=\"og:description\" content=\"").Append(Escape(page.Description)).Append("\">\n")
            .Append("<meta property=\"og:url\" content=\"").Append(canonical).Append("\">\n")
            .Append("<meta name=\"twitter:card\" content=\"summary\">\n")
            .Append("<link rel=\"alternate\" type=\"text/plain\" title=\"llms.txt\" href=\"/llms.txt\">\n")
            .Append("<script type=\"speculationrules\">{\"prerender\":[{\"where\":{\"and\":[{\"href_matches\":\"/*\"},{\"not\":{\"href_matches\":[\"/tsp/*\",\"/kept-pages/*\",\"/darkroom/*\",\"/_app/*\",\"/*.txt\",\"/*.xml\"]}}]},\"eagerness\":\"moderate\"}]}</script>\n");
        if (page.JsonLd is { } jsonLd)
        {
            sb.Append("<script type=\"application/ld+json\">").Append(ScriptSafe(jsonLd)).Append("</script>\n");
        }

        sb.Append("</head>\n<body>\n").Append(page.Body).Append("\n<div id=\"search-root\"></div>\n");
        if (page.Island)
        {
            // hydrate.js before app.mjs: deferred and module scripts run in document order, and dom.mjs looks for
            // __nwuiHydrate when it loads.
            sb.Append("<script src=\"").Append(HydrateJs).Append("\" defer></script>\n");
            if (page.State is { } state)
            {
                sb.Append("<script type=\"application/json\" id=\"").Append("nwui-state").Append("\">")
                    .Append(state).Append("</script>\n");
            }

            sb.Append("<script type=\"module\" src=\"").Append(AppJs).Append("\"></script>\n");
        }

        sb.Append("</body>\n</html>\n");
        var file = page.Route == "/404.html"
            ? Path.Combine(outDir, "404.html")
            : Path.Combine(outDir, page.Route.Trim('/').Replace('/', Path.DirectorySeparatorChar), "index.html");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, sb.ToString());
    }

    internal static string Escape(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    // JSON in a <script>: "</" would end it.
    internal static string ScriptSafe(string json) => json.Replace("</", "<\\/", StringComparison.Ordinal);

    /// <summary>A JSON string literal.</summary>
    internal static string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    // hydrate.js keeps comments on lines of their own (see its header), so they can be dropped line by line.
    internal static string StripComments(string js)
    {
        var sb = new StringBuilder(js.Length);
        foreach (var line in js.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                sb.Append(trimmed).Append('\n');
            }
        }

        return sb.ToString();
    }

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes)).Substring(0, 10);

    private static string Write(string dir, string name, string extension, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var file = name + "." + Hash(bytes) + extension;
        File.WriteAllBytes(Path.Combine(dir, file), bytes);
        return "/assets/" + file;
    }

    private static string HashFiles(string dir)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(dir, file).Replace('\\', '/') + "\n"));
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset()).Substring(0, 10);
    }

    internal static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    // for (const path of ["./a.mjs", ...]) { const link = ...; link.rel = "modulepreload"
    // for (const path of ["Site.wasm", ...]) { const url = ...; const response = fetch(url)
    [GeneratedRegex(@"for \(const path of \[(?<items>[^\]]*)\]\)\s*\{\s*const (?:link[^;]*;\s*link\.rel = ""(?<kind>modulepreload)""|url)")]
    private static partial Regex PreloadArray();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex Quoted();
}
