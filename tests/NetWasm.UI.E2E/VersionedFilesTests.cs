using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace NetWasm.UI.E2E;

/// <summary>
/// Two builds of samples/LazyRouting without versioned files, and samples with a worker and with prerendered pages, all as
/// <c>dotnet publish</c> leaves them. The tests make versions of the first two with build/versions.mjs, as its targets do.
/// </summary>
public sealed class VersionedBuildsFixture() : AppServerFixture("LazyRouting")
{
    private Task? built;

    public string Root { get; } = Directory.CreateTempSubdirectory("nwui versions-").FullName;

    public string Build(string name) => Path.Combine(Root, "build-" + name);

    public Task BuildAsync() => built ??= PublishAllAsync();

    /// <summary>Only the browser: every test has a server of its own.</summary>
    protected override Task<string> StartServerAsync() => Task.FromResult("http://localhost");

    private async Task PublishAllAsync()
    {
        var root = FindRepoRoot();
        var lazy = Path.Combine(root, "samples", "LazyRouting");
        // Two optimization levels: the same app with other bytes in every Wasm file.
        await PublishAsync(root, lazy, Build("1"), "-p:NetWasmUIVersionedFiles=false", "-p:NetWasmOptimization=O1");
        await PublishAsync(root, lazy, Build("2"), "-p:NetWasmUIVersionedFiles=false", "-p:NetWasmOptimization=O2");
        await PublishAsync(root, Path.Combine(root, "samples", "Workers"), Build("workers"), "-p:NetWasmUIVersionedFiles=true", "-p:NetWasmOptimization=O1");
        await PublishAsync(root, Path.Combine(root, "samples", "Routing"), Build("routing"), "-p:NetWasmUIVersionedFiles=true", "-p:NetWasmOptimization=O1");
        foreach (var n in new[] { "1", "2" })
        {
            await File.AppendAllTextAsync(Path.Combine(Build(n), "app.mjs"), $"document.documentElement.dataset.app = \"{n}\";\n");
        }
    }
}

[CollectionDefinition(Name)]
public sealed class VersionedFilesCollection : ICollectionFixture<VersionedBuildsFixture>
{
    public const string Name = "versioned-files";
}

/// <summary>A deployment while a browser has the app open or in its cache, with and without versioned files.</summary>
[Collection(VersionedFilesCollection.Name)]
public sealed class VersionedFilesTests(VersionedBuildsFixture builds) : IAsyncLifetime
{
    private readonly StaticSite site = new();
    private readonly List<string> errors = new();
    private IBrowserContext context = null!;
    private IPage page = null!;
    private int folders;

    public async Task InitializeAsync()
    {
        await builds.StartAsync();
        await builds.BuildAsync();
        context = await builds.Browser.NewContextAsync(new() { BaseURL = site.Url });
        context.SetDefaultTimeout(15_000);
        page = await context.NewPageAsync();
        page.PageError += (_, e) => errors.Add(e);
    }

    public async Task DisposeAsync()
    {
        await context.DisposeAsync();
        site.Dispose();
    }

    private string Copy(string build)
    {
        var to = Path.Combine(builds.Root, "site-" + Guid.NewGuid().ToString("N")[..8] + "-" + folders++);
        foreach (var file in Directory.EnumerateFiles(builds.Build(build), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(builds.Build(build), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return to;
    }

    private string Versioned(string build, Action<string>? change = null)
    {
        var dir = Copy(build);
        change?.Invoke(dir);
        var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "build", "versions.mjs"), "--dir", dir })
        {
            psi.ArgumentList.Add(a);
        }

        using var node = Process.Start(psi)!;
        var error = node.StandardError.ReadToEndAsync();
        var output = node.StandardOutput.ReadToEnd();
        node.WaitForExit();
        Assert.True(node.ExitCode == 0, output + error.Result);
        return dir;
    }

    /// <summary>A visit as from a bookmark: the browser uses its cache, unlike for a reload.</summary>
    private async Task VisitAsync(string app, string path = "/")
    {
        await page.GotoAsync("about:blank");
        await page.GotoAsync(path);
        await Expect(page.Locator($"html[data-app=\"{app}\"] #page")).ToHaveTextAsync("Home");
    }

    // Playwright's WebKit loads every file again on each visit, whatever the server allows, so it has no old files to show.
    private static bool KeepsFiles => AppServerFixture.BrowserName != "webkit";

    [Fact]
    public async Task Without_versions_a_browser_that_keeps_files_stays_on_the_old_app()
    {
        if (!KeepsFiles)
        {
            return;
        }

        site.CacheControl = path => path == "/" ? "no-cache" : StaticSite.Forever;
        site.Folder = Copy("1");
        await VisitAsync("1");

        site.Folder = Copy("2");
        await VisitAsync("1");      // the new page, with the old app: what versioned files are for
    }

    [Fact]
    public async Task With_versions_the_next_visit_gets_the_new_app_and_nothing_twice()
    {
        site.Folder = Versioned("1");
        await VisitAsync("1");
        Assert.Contains(site.Requests, r => r.StartsWith("/v/", StringComparison.Ordinal));

        // The same version: everything in its folder comes from the browser's cache.
        site.Clear();
        await VisitAsync("1");
        if (KeepsFiles)
        {
            Assert.DoesNotContain(site.Requests, r => r.StartsWith("/v/", StringComparison.Ordinal));
        }

        site.Folder = Versioned("2");
        await VisitAsync("2");
        await page.ClickAsync("#nav-reports");
        await Expect(page.Locator("#page")).ToHaveTextAsync("Reports");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Turning_versions_on_leaves_the_old_files_in_the_cache_behind()
    {
        site.CacheControl = path => path == "/" ? "no-cache" : StaticSite.Forever;
        site.Folder = Copy("1");
        await VisitAsync("1");

        site.CacheControl = StaticSite.Versioned;
        site.Folder = Versioned("2");
        await VisitAsync("2");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Turning_versions_off_again_publishes_the_new_app_to_the_same_folder()
    {
        var counter = Path.Combine(AppServerFixture.FindRepoRoot(), "samples", "Counter");
        site.Folder = Path.Combine(builds.Root, "off");
        await AppServerFixture.PublishAloneAsync(counter, site.Folder, "-p:NetWasmUIVersionedFiles=true", "-p:NetWasmOptimization=O1");
        await page.GotoAsync("/counter");
        await page.ClickAsync("#inc");
        await Expect(page.Locator("#count")).ToHaveTextAsync("1");
        Assert.Contains(site.Requests, r => r.StartsWith("/v/", StringComparison.Ordinal) && r.EndsWith("/Counter.wasm", StringComparison.Ordinal));
        Assert.DoesNotContain(site.Requests, r => r.StartsWith("/browser/", StringComparison.Ordinal));

        await AppServerFixture.PublishAloneAsync(counter, site.Folder, "-p:NetWasmUIVersionedFiles=false", "-p:NetWasmOptimization=O1");
        Assert.False(Directory.Exists(Path.Combine(site.Folder, "v")));
        Assert.False(File.Exists(Path.Combine(site.Folder, "nwui.version.txt")));
        site.Clear();
        await page.GotoAsync("about:blank");
        await page.GotoAsync("/counter");
        await page.ClickAsync("#inc");
        await Expect(page.Locator("#count")).ToHaveTextAsync("1");
        Assert.Contains("/browser/Counter.wasm", site.Requests);
        Assert.DoesNotContain(site.Requests, r => r.StartsWith("/v/", StringComparison.Ordinal));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task An_app_below_the_root_is_versioned_too()
    {
        site.Base = "/shop/";
        site.Folder = Versioned("1", change: dir =>
        {
            Replace(Path.Combine(dir, "index.html"), "<head>", "<head><base href=\"/shop/\">", "\"/app.mjs\"", "\"app.mjs\"", "=\"/browser/", "=\"browser/");
            Replace(Path.Combine(dir, "app.mjs"), "\"/browser/", "\"./browser/");
        });
        await page.GotoAsync("/shop/");
        // The sample has no route for /shop/: that the app started is what counts.
        await Expect(page.Locator("html[data-app=\"1\"] #page")).ToBeVisibleAsync();
        Assert.All(site.Requests.Where(r => r.Contains("/browser/", StringComparison.Ordinal)), r => Assert.StartsWith("/shop/v/", r));
        Assert.DoesNotContain(site.Missing, r => !r.EndsWith("favicon.ico", StringComparison.Ordinal));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task A_worker_loads_from_the_version()
    {
        site.Folder = builds.Build("workers");
        await page.GotoAsync("/");
        await page.Locator("body[data-ready=true]").WaitForAsync();
        await page.ClickAsync("#small");
        await Expect(page.Locator("#status")).ToHaveTextAsync("78498 primes up to 1000000.", new() { Timeout = 60_000 });
        Assert.Contains(site.Requests, r => r.StartsWith("/v/", StringComparison.Ordinal) && r.Contains("/browser/workers/Workers.Primes/", StringComparison.Ordinal));
        Assert.DoesNotContain(site.Requests, r => r.StartsWith("/browser/", StringComparison.Ordinal));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Prerendered_pages_start_the_app_from_the_version()
    {
        site.Folder = builds.Build("routing");
        Assert.Contains("nwui:prerender", File.ReadAllText(Path.Combine(site.Folder, "index.html")));
        await page.GotoAsync("/");
        await page.Locator("#app:not([data-nwui-prerender]) nav a").First.WaitForAsync();
        Assert.DoesNotContain(site.Requests, r => r.StartsWith("/browser/", StringComparison.Ordinal));
        Assert.Empty(errors);
    }

    private static void Replace(string file, params string[] pairs)
    {
        var text = File.ReadAllText(file);
        for (var i = 0; i < pairs.Length; i += 2)
        {
            Assert.Contains(pairs[i], text);
            text = text.Replace(pairs[i], pairs[i + 1]);
        }

        File.WriteAllText(file, text);
    }

    /// <summary>A static host: files of <see cref="Folder"/>, which a test replaces to deploy, with a strict policy.</summary>
    private sealed class StaticSite : IDisposable
    {
        public const string Forever = "public, max-age=31536000, immutable";

        private readonly HttpListener listener = new();
        private readonly List<string> requests = new();
        private readonly List<string> missing = new();

        public StaticSite()
        {
            using (var l = new TcpListener(IPAddress.Loopback, 0))
            {
                l.Start();
                Url = $"http://localhost:{((IPEndPoint)l.LocalEndpoint).Port}";
            }

            listener.Prefixes.Add(Url + "/");
            listener.Start();
            _ = ServeAsync();
        }

        public string Url { get; }

        public string Base { get; set; } = "/";

        public string Folder { get; set; } = "";

        public Func<string, string> CacheControl { get; set; } = Versioned;

        public string[] Requests { get { lock (requests) { return requests.ToArray(); } } }

        public string[] Missing { get { lock (requests) { return missing.ToArray(); } } }

        public void Clear() { lock (requests) { requests.Clear(); } }

        // What docs/deployment.md tells a host to send.
        public static string Versioned(string path) => path.Contains("/v/", StringComparison.Ordinal) ? Forever : "no-cache";

        public void Dispose() => listener.Close();

        private async Task ServeAsync()
        {
            while (listener.IsListening)
            {
                HttpListenerContext http;
                try
                {
                    http = await listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                try
                {
                    Answer(http);
                    http.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or InvalidOperationException or IOException)
                {
                    // The browser left before it had the file.
                }
            }
        }

        private void Answer(HttpListenerContext http)
        {
            var path = http.Request.Url!.AbsolutePath;
            lock (requests)
            {
                requests.Add(path);
            }

            var response = http.Response;
            var name = path.StartsWith(Base, StringComparison.Ordinal) ? path[Base.Length..] : path;
            var file = Path.Combine(Folder, Path.HasExtension(name) ? name : "index.html");
            if (!File.Exists(file))
            {
                lock (requests)
                {
                    missing.Add(path);
                }

                response.StatusCode = 404;
                return;
            }

            response.ContentType = Path.GetExtension(file) switch
            {
                ".html" => "text/html",
                ".js" or ".mjs" => "text/javascript",
                ".wasm" => "application/wasm",
                ".json" => "application/json",
                ".css" => "text/css",
                _ => "text/plain",
            };
            response.Headers["Cache-Control"] = CacheControl(path);
            // The script sources of docs/security.md's policy: no inline script.
            response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval' blob:; style-src 'self' 'unsafe-inline'; img-src 'self' data:";
            response.OutputStream.Write(File.ReadAllBytes(file));
        }
    }
}
