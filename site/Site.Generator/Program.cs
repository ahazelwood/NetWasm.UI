using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Server;
using Site.Demos;
using Site.Pages;

namespace Site.Generator;

/// <summary>
/// Builds https://netui.dev into a folder of static files: every page is rendered here with NwUi.Server, docs pages
/// from docs/*.md, and the interactive islands (home, examples) hydrated by the client in the browser.
/// <code>dotnet run --project site/Site.Generator -- [--client DIR] [--out DIR] [--tsp DIR] [--kept-pages DIR] [--darkroom DIR] [--serve [PORT]]</code>
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var root = FindRepoRoot();
        string? client = null;
        string? tsp = null;
        string? keptPages = null;
        string? darkroom = null;
        var outDir = Path.Combine(root, "site", "dist");
        int? port = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--client":
                    client = Path.GetFullPath(args[++i]);
                    break;
                case "--out":
                    outDir = Path.GetFullPath(args[++i]);
                    break;
                case "--tsp":
                    tsp = Path.GetFullPath(args[++i]);
                    break;
                case "--kept-pages":
                    keptPages = Path.GetFullPath(args[++i]);
                    break;
                case "--darkroom":
                    darkroom = Path.GetFullPath(args[++i]);
                    break;
                case "--serve":
                    port = i + 1 < args.Length && int.TryParse(args[i + 1], out var p) ? p : 8080;
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out _))
                    {
                        i++;
                    }

                    break;
                default:
                    Console.Error.WriteLine("Unknown argument " + args[i] + ". Use --client DIR, --out DIR, --tsp DIR, --kept-pages DIR, --darkroom DIR, --serve [PORT].");
                    return 2;
            }
        }

        client ??= Path.Combine(root, "site", "Site.Client", "bin", "Release", "net10.0-netwasm", "publish", "browser");
        if (!File.Exists(Path.Combine(client, "Site.mjs")))
        {
            Console.Error.WriteLine("No client at " + client + ". Publish it first: dotnet publish site/Site.Client -c Release");
            return 1;
        }

        var watch = Stopwatch.StartNew();
        var errors = await new SiteBuilder(root, client, outDir, tsp, keptPages, darkroom).BuildAsync();
        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                Console.Error.WriteLine("error: " + error);
            }

            return 1;
        }

        Console.WriteLine($"Wrote {outDir} in {watch.ElapsedMilliseconds} ms.");
        if (port is { } servePort)
        {
            DevServer.Run(outDir, servePort);
        }

        return 0;
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Run the generator inside the NetWasm.UI repository.");
    }
}

/// <summary>Renders and writes every page and file of the site.</summary>
internal sealed class SiteBuilder(string root, string client, string outDir, string? tsp, string? keptPages, string? darkroom)
{
    private readonly List<string> errors = [];
    private readonly List<(string Url, string Page, string Heading, string Text)> search = [];
    private readonly List<(string Url, string RepoPath)> sitemap = [];
    private readonly Dictionary<string, string> demoSources = DemoSources(root);
    private SiteMap map = null!;
    private PageWriter writer = null!;
    private GeneratorHost host = null!;

    // The files of the demos by name: templates, their C# (a model next to its template) and, for JavaScript interop,
    // the browser project's [JSImport] class and module.
    private static Dictionary<string, string> DemoSources(string root)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var project in new[] { "Site.App", "Site.Client" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, "site", project, "Demos")))
            {
                files.Add(Path.GetFileName(file), file);
            }
        }

        return files;
    }

    public async Task<List<string>> BuildAsync()
    {
        map = new SiteMap(root);
        host = new GeneratorHost(demoSources);
        if (Directory.Exists(outDir))
        {
            Directory.Delete(outDir, recursive: true);
        }

        Directory.CreateDirectory(outDir);
        SiteHost.Current = host;
        var wwwroot = Path.Combine(root, "site", "wwwroot");
        writer = new PageWriter(outDir, wwwroot, client, File.ReadAllText(Path.Combine(root, "src", "NetWasm.UI.Browser", "build", "hydrate.js")));

        await HomeAsync();
        await DocsAsync();
        await ExamplesAsync();
        await BenchmarksAsync();
        await NotFoundAsync();
        WriteFiles();
        return errors;
    }

    private async Task HomeAsync()
    {
        const string description = "NetWasm.UI is a signal-driven C# UI framework for the browser, compiled ahead-of-time to WebAssembly: fine-grained updates, .nwui templates, and apps from about 50 KB.";
        var island = await RenderIslandAsync(Islands.Home, "/");
        var jsonLd = "[{\"@context\":\"https://schema.org\",\"@type\":\"WebSite\",\"name\":\"NetWasm.UI\",\"url\":\"" + SiteLinks.Origin + "/\"},"
            + "{\"@context\":\"https://schema.org\",\"@type\":\"SoftwareSourceCode\",\"name\":\"NetWasm.UI\",\"description\":" + PageWriter.Json(description)
            + ",\"codeRepository\":\"" + SiteLinks.Repo + "\",\"programmingLanguage\":\"C#\",\"license\":\"https://opensource.org/licenses/MIT\",\"version\":\"" + SiteInfo.Version + "\"}]";
        await WriteAsync("/", "", description, "", island, jsonLd: jsonLd, repoPath: "site/Site.App");
        search.Add(("/", "NetWasm.UI", "", description));
    }

    private async Task DocsAsync()
    {
        var diagrams = new Diagrams(root, outDir);
        var markdown = new DocMarkdown(map, diagrams);
        var rendered = new Dictionary<string, RenderedPage>(StringComparer.Ordinal);
        var anchored = new List<string>();

        // /docs/: the guides by group, from SiteMap (docs/README.md's table) rather than README's own markup.
        var index = Render("docs/README.md");
        await WriteAsync(
            "/docs/",
            "Documentation",
            "The NetWasm.UI documentation: getting started, components, .nwui templates, signals, routing, forms, SSR, Web Workers, deployment and more.",
            "docs",
            () => Shell.DocsLayout(map, "/docs/", null, [], "docs/README.md", null, map.Docs[0], Shell.DocsIndex(map)),
            jsonLd: Breadcrumbs(("Docs", "/docs/")),
            repoPath: "docs/README.md");
        AddSearch("/docs/", "Documentation", index);

        for (var i = 0; i < map.Docs.Count; i++)
        {
            var doc = map.Docs[i];
            var page = Render(doc.RepoPath);
            var description = "NetWasm.UI " + doc.Label.Replace("`", "") + ": " + doc.Summary.Replace("`", "") + ".";
            Func<Node> layout = () => Shell.DocsLayout(map, doc.Url, doc.Group, page.Headings, doc.RepoPath, i > 0 ? map.Docs[i - 1] : null, i + 1 < map.Docs.Count ? map.Docs[i + 1] : null);
            var jsonLd = "[{\"@context\":\"https://schema.org\",\"@type\":\"TechArticle\",\"headline\":" + PageWriter.Json(page.Title)
                + ",\"description\":" + PageWriter.Json(description) + ",\"url\":\"" + SiteLinks.Origin + doc.Url + "\""
                + (GitDate(doc.RepoPath) is { } date ? ",\"dateModified\":\"" + date + "\"" : "")
                + ",\"isPartOf\":{\"@type\":\"WebSite\",\"name\":\"NetWasm.UI\",\"url\":\"" + SiteLinks.Origin + "/\"}},"
                + Breadcrumbs(("Docs", "/docs/"), (doc.Label, doc.Url)).TrimStart('[');
            await WriteAsync(doc.Url, page.Title, description, "docs", layout, html: page.Html, jsonLd: jsonLd, repoPath: doc.RepoPath, type: "article");
            AddSearch(doc.Url, page.Title, page);
        }

        // The changelog: only its versions in the table of contents.
        var changelog = Render("CHANGELOG.md");
        var versions = changelog.Headings.Where(h => h.Level == 2).ToList();
        await WriteAsync(
            "/changelog/",
            "Changelog",
            "What changed in each NetWasm.UI release.",
            "",
            () => Shell.DocsLayout(map, "/changelog/", null, versions, "CHANGELOG.md", null, null),
            html: changelog.Html,
            jsonLd: Breadcrumbs(("Changelog", "/changelog/")),
            repoPath: "CHANGELOG.md");
        foreach (var section in changelog.Sections)
        {
            if (section.Heading.Length > 0 && section.Heading[0] == '[')
            {
                search.Add(("/changelog/#" + section.Id, "Changelog", section.Heading, section.Text));
            }
        }

        diagrams.Prune();
        foreach (var warning in diagrams.Warnings)
        {
            Console.WriteLine("warning: " + warning);
        }

        // Links to a heading on another page need that page rendered first.
        foreach (var link in anchored)
        {
            var newline = link.IndexOf('\n');
            var from = link.Substring(0, newline);
            var url = link.Substring(newline + 1);
            var hash = url.IndexOf('#');
            var page = url.Substring(0, hash);
            var id = url.Substring(hash + 1);
            if (!renderedByUrl.TryGetValue(page, out var targetPage) || !targetPage.Ids.Contains(id))
            {
                errors.Add($"{from}: {url}: no such heading");
            }
        }

        RenderedPage Render(string repoPath)
        {
            var page = markdown.Render(repoPath, File.ReadAllText(map.RepoFile(repoPath)), errors);
            rendered[repoPath] = page;
            if (map.UrlOf(repoPath) is { } url)
            {
                renderedByUrl[url] = page;
            }

            anchored.AddRange(page.Anchored);
            return page;
        }
    }

    private readonly Dictionary<string, RenderedPage> renderedByUrl = new(StringComparer.Ordinal);

    private void AddSearch(string url, string title, RenderedPage page)
    {
        foreach (var section in page.Sections)
        {
            search.Add((section.Id.Length == 0 ? url : url + "#" + section.Id, title, section.Heading, section.Text));
        }
    }

    private static string Breadcrumbs(params (string Name, string Url)[] items)
    {
        var sb = new StringBuilder("[{\"@context\":\"https://schema.org\",\"@type\":\"BreadcrumbList\",\"itemListElement\":[");
        for (var i = 0; i < items.Length; i++)
        {
            sb.Append(i == 0 ? "" : ",").Append("{\"@type\":\"ListItem\",\"position\":").Append(i + 1)
                .Append(",\"name\":").Append(PageWriter.Json(items[i].Name))
                .Append(",\"item\":\"").Append(SiteLinks.Origin).Append(items[i].Url).Append("\"}");
        }

        return sb.Append("]}]").ToString();
    }

    private async Task ExamplesAsync()
    {
        foreach (var (path, description) in ExamplesPage.Pages())
        {
            host.Title = null;
            var island = await RenderIslandAsync(Islands.Examples, path);
            var title = host.Title ?? throw new InvalidOperationException(path + " set no title.");
            const string suffix = " – NetWasm.UI";
            if (title.EndsWith(suffix, StringComparison.Ordinal))
            {
                title = title.Substring(0, title.Length - suffix.Length);
            }

            await WriteAsync(path, title, description, "examples", island, repoPath: "site/Site.App");
            search.Add((path, title, "", description));
        }
    }

    private async Task BenchmarksAsync()
    {
        const string description = "NetWasm.UI benchmarks: js-framework-benchmark results next to Solid, Svelte, Vue and Blazor, reactive workloads, startup time and download size.";
        await WriteAsync("/benchmarks/", "Benchmarks", description, "benchmarks", () => new BenchmarksPage().Render(), repoPath: "site/Site.App/Pages/BenchmarksPage.nwui");
        search.Add(("/benchmarks/", "Benchmarks", "", description));
    }

    private async Task NotFoundAsync() =>
        await WriteAsync("/404.html", "Page not found", "This page does not exist.", "", Shell.NotFound, noIndex: true);

    private sealed record Island(string Name, string Html, string? State);

    private async Task<Island> RenderIslandAsync(string name, string path)
    {
        var result = await ServerRenderer.RenderAsync(
            () => Islands.Create(name)!,
            new ServerRenderOptions
            {
                Path = path,
                Services = new Services().Add<IThreeJs>(new NoThreeJs()),
                Timeout = TimeSpan.FromSeconds(30),
                QueueTimeout = TimeSpan.FromSeconds(30),
            });
        if (!result.Rendered || result.TimedOut)
        {
            throw new InvalidOperationException($"The {name} island did not render at {path}.");
        }

        return new Island(name, result.Html, result.State);
    }

    private Task WriteAsync(string route, string title, string description, string active, Island island, string? jsonLd = null, string? repoPath = null) =>
        WriteAsync(
            route,
            title,
            description,
            active,
            Shell.Slot,
            html: "<div id=\"island\" data-island=\"" + island.Name + "\" " + ServerRenderer.HydrateAttribute + ">" + island.Html + "</div>",
            state: island.State,
            jsonLd: jsonLd,
            repoPath: repoPath);

    private async Task WriteAsync(
        string route,
        string title,
        string description,
        string active,
        Func<Node> main,
        string? html = null,
        string? state = null,
        string? jsonLd = null,
        string? repoPath = null,
        string type = "website",
        bool noIndex = false)
    {
        if (description.Length == 0)
        {
            errors.Add(route + ": no description");
        }

        var result = await ServerRenderer.RenderAsync(() => Shell.Page(active, main));
        if (!result.Rendered)
        {
            throw new InvalidOperationException("The shell did not render at " + route + ".");
        }

        var body = result.Html;
        if (html is not null)
        {
            var slot = body.IndexOf(Shell.SlotHtml, StringComparison.Ordinal);
            if (slot < 0)
            {
                throw new InvalidOperationException(route + ": the shell has no slot.");
            }

            body = string.Concat(body.AsSpan(0, slot), html, body.AsSpan(slot + Shell.SlotHtml.Length));
        }

        writer.Write(new PageInfo
        {
            Route = route,
            Title = title,
            Description = description,
            Body = body,
            Island = state is not null || html?.Contains(ServerRenderer.HydrateAttribute, StringComparison.Ordinal) == true,
            State = state,
            JsonLd = jsonLd,
            NoIndex = noIndex,
            Type = type,
        });
        if (!noIndex)
        {
            sitemap.Add((route, repoPath ?? "site"));
        }
    }

    private void WriteFiles()
    {
        // The demos' sources, which the examples show (a SourceView fetches them when it was not in the page's state).
        var sources = Path.Combine(outDir, "source");
        Directory.CreateDirectory(sources);
        foreach (var (name, file) in demoSources)
        {
            File.WriteAllText(Path.Combine(sources, name + ".txt"), File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal));
        }

        PageWriter.CopyDirectory(Path.Combine(root, "docs", "images"), Path.Combine(outDir, "docs", "images"));
        if (tsp is not null)
        {
            WriteApp(tsp, "tsp", "samples/Tsp");
        }

        if (keptPages is not null)
        {
            WriteApp(keptPages, "kept-pages", "samples/KeptPages", "stock", "report", "change", "chat", "tabs", "long", "admin");
        }

        if (darkroom is not null)
        {
            WriteApp(darkroom, "darkroom", "samples/Darkroom");
        }

        WriteSearchIndex();
        WriteLlms();
        WriteSitemap();
        File.WriteAllText(Path.Combine(outDir, "robots.txt"), "User-agent: *\nAllow: /\n\nSitemap: " + SiteLinks.Origin + "/sitemap.xml\n");
        File.Copy(Path.Combine(root, "site", "staticwebapp.config.json"), Path.Combine(outDir, "staticwebapp.config.json"), overwrite: true);
    }

    /// <summary>Copies the published <paramref name="sample"/> to <paramref name="folder"/>.</summary>
    /// <param name="published">The sample's publish folder.</param>
    /// <param name="folder">Where it goes, from the site root.</param>
    /// <param name="sample">The sample, for error messages.</param>
    /// <param name="pages">
    /// The app's own addresses. Each gets a copy of index.html, so a page can be reloaded or opened from a link: the
    /// site is static files and answers any other address with 404.html.
    /// </param>
    private void WriteApp(string published, string folder, string sample, params string[] pages)
    {
        var target = Path.Combine(outDir, folder);
        foreach (var file in Directory.GetFiles(published, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".dll", StringComparison.Ordinal) || file.EndsWith(".pdb", StringComparison.Ordinal))
            {
                continue;
            }

            var to = Path.Combine(target, Path.GetRelativePath(published, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, overwrite: true);
        }

        var index = Path.Combine(target, "index.html");
        var html = File.ReadAllText(index);
        const string baseHref = "<base href=\"/\" />";
        if (!html.Contains(baseHref, StringComparison.Ordinal))
        {
            errors.Add(sample + ": index.html has no " + baseHref);
        }

        html = html.Replace(baseHref, "<base href=\"/" + folder + "/\" />", StringComparison.Ordinal);
        File.WriteAllText(index, html);
        foreach (var page in pages)
        {
            Directory.CreateDirectory(Path.Combine(target, page));
            File.WriteAllText(Path.Combine(target, page, "index.html"), html);
        }
    }

    private void WriteSearchIndex()
    {
        var sb = new StringBuilder();
        foreach (var (url, page, heading, text) in search)
        {
            sb.Append(url).Append('\t').Append(Clean(page)).Append('\t').Append(Clean(heading)).Append('\t').Append(Clean(text)).Append('\n');
        }

        File.WriteAllText(Path.Combine(outDir, "search-index.txt"), sb.ToString());

        static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
    }

    private void WriteLlms()
    {
        // llms.txt (the repository's, for AI coding agents) and llms-full.txt: README and every guide in one file.
        var llms = File.ReadAllText(Path.Combine(root, "llms.txt")).Replace("\r\n", "\n", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(outDir, "llms.txt"), llms);
        var head = llms.IndexOf("\n## Docs", StringComparison.Ordinal);
        var full = new StringBuilder(head < 0 ? llms : llms.Substring(0, head + 1));
        foreach (var file in new[] { "README.md" }.Concat(map.TableOrder.Select(slug => "docs/" + slug + ".md")))
        {
            full.Append("\n---\n\n<!-- Source: ").Append(SiteLinks.Repo).Append("/blob/main/").Append(file).Append(" -->\n\n")
                .Append(File.ReadAllText(map.RepoFile(file)).Replace("\r\n", "\n", StringComparison.Ordinal));
        }

        File.WriteAllText(Path.Combine(outDir, "llms-full.txt"), full.ToString());
    }

    private void WriteSitemap()
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
        foreach (var (url, repoPath) in sitemap)
        {
            sb.Append("<url><loc>").Append(SiteLinks.Origin).Append(url).Append("</loc>");
            if (GitDate(repoPath) is { } date)
            {
                sb.Append("<lastmod>").Append(date).Append("</lastmod>");
            }

            sb.Append("</url>\n");
        }

        File.WriteAllText(Path.Combine(outDir, "sitemap.xml"), sb.Append("</urlset>\n").ToString());
    }

    private readonly Dictionary<string, string?> gitDates = new(StringComparer.Ordinal);

    // The date of the last commit that changed repoPath, or null outside a git checkout.
    private string? GitDate(string repoPath)
    {
        if (gitDates.TryGetValue(repoPath, out var cached))
        {
            return cached;
        }

        string? date = null;
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", ["log", "-1", "--format=%cI", "--", repoPath])
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            var output = git.StandardOutput.ReadToEnd().Trim();
            git.WaitForExit();
            date = git.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }

        return gitDates[repoPath] = date;
    }
}

/// <summary>Serves the built site on localhost the way Azure Static Web Apps does (folders, 404.html).</summary>
internal static class DevServer
{
    public static void Run(string dir, int port)
    {
        // The headers Azure Static Web Apps sends (staticwebapp.config.json), so the CSP is tested locally.
        using (var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "staticwebapp.config.json"))))
        {
            foreach (var header in config.RootElement.GetProperty("globalHeaders").EnumerateObject())
            {
                Headers[header.Name] = header.Value.GetString()!;
            }
        }

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        Console.WriteLine($"Serving {dir} at http://localhost:{port}/ (Ctrl+C to stop).");
        while (true)
        {
            var context = listener.GetContext();
            _ = Task.Run(() => Serve(dir, context));
        }
    }

    private static readonly Dictionary<string, string> Headers = new(StringComparer.Ordinal);

    private static void Serve(string dir, HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            var path = Uri.UnescapeDataString(context.Request.Url!.AbsolutePath);
            var file = Path.GetFullPath(Path.Combine(dir, path.TrimStart('/')));
            if (!file.StartsWith(Path.GetFullPath(dir), StringComparison.Ordinal))
            {
                response.StatusCode = 400;
                return;
            }

            if (Directory.Exists(file))
            {
                if (!path.EndsWith('/'))
                {
                    response.Redirect(path + "/");
                    return;
                }

                file = Path.Combine(file, "index.html");
            }

            if (!File.Exists(file))
            {
                response.StatusCode = 404;
                file = Path.Combine(dir, "404.html");
            }

            response.ContentType = Path.GetExtension(file) switch
            {
                ".html" => "text/html; charset=utf-8",
                ".css" => "text/css",
                ".js" or ".mjs" => "text/javascript",
                ".json" => "application/json",
                ".wasm" => "application/wasm",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                ".xml" => "application/xml",
                ".txt" => "text/plain; charset=utf-8",
                _ => "application/octet-stream",
            };
            foreach (var (name, value) in Headers)
            {
                response.Headers[name] = value;
            }

            response.Headers["Cache-Control"] = "no-cache";
            var bytes = File.ReadAllBytes(file);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
        }
        finally
        {
            response.Close();
        }
    }
}
