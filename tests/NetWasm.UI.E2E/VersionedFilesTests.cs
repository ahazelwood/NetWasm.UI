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

    private string Versioned(string build, string? previous = null, Action<string>? change = null)
    {
        var dir = Copy(build);
        change?.Invoke(dir);
        string[] keep = previous is null ? [] : ["--previous", previous];
        var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "build", "versions.mjs"), "--dir", dir, "--name", "1.0." + build, "--include", "images" }.Concat(keep))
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

    private static string VersionOf(string dir) => File.ReadLines(Path.Combine(dir, "nwui.version.txt")).First()[..16];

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

        // The same version: everything in its folder comes from the browser's cache, and so does the script before the app.
        site.Clear();
        await VisitAsync("1");
        if (KeepsFiles)
        {
            Assert.DoesNotContain(site.Requests, r => r.StartsWith("/v/", StringComparison.Ordinal));
            Assert.DoesNotContain("/nwui.recover.js", site.Requests);
        }

        await Expect(page.Locator("#version")).ToHaveTextAsync("Version 1.0.1");
        site.Folder = Versioned("2");
        await VisitAsync("2");
        await Expect(page.Locator("#version")).ToHaveTextAsync("Version 1.0.2");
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
    public async Task Turning_prerendering_and_preload_links_off_removes_them_from_the_same_folder()
    {
        var routing = Path.Combine(AppServerFixture.FindRepoRoot(), "samples", "Routing");
        site.Folder = Path.Combine(builds.Root, "bare");
        string[] pages = ["index.html", "about.html", "404.html"];
        string Html(string name) => File.ReadAllText(Path.Combine(site.Folder, name));
        await AppServerFixture.PublishAloneAsync(routing, site.Folder, "-p:NetWasmUIVersionedFiles=false", "-p:NetWasmOptimization=O1");
        Assert.All(pages, name => Assert.Contains("nwui:preload", Html(name)));
        Assert.Contains("nwui:prerender", Html("about.html"));

        await AppServerFixture.PublishAloneAsync(routing, site.Folder, "-p:NetWasmUIVersionedFiles=false", "-p:NetWasmOptimization=O1", "-p:NetWasmUIPrerender=false", "-p:NetWasmUIPreload=false");
        Assert.All(pages, name => Assert.DoesNotContain("nwui:", Html(name)));
        Assert.Equal(Html("index.html"), Html("about.html"));
        await page.GotoAsync("/about.html");
        await Expect(page.Locator("#app > *").First).ToBeVisibleAsync();
        Assert.Empty(site.Missing);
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
        // An address from the app's root starts there as well.
        await page.ClickAsync("#nav-home");
        await page.ClickAsync("#show-help");
        await Expect(page.Locator("#help-icon")).ToHaveAttributeAsync("src", $"/shop/v/{VersionOf(site.Folder)}/images/help.svg");
        await Expect(page.Locator("#help-icon")).ToHaveJSPropertyAsync("naturalWidth", 24);
        Assert.All(site.Requests.Where(r => r.Contains("/browser/", StringComparison.Ordinal)), r => Assert.StartsWith("/shop/v/", r));
        Assert.DoesNotContain(site.Missing, r => !r.EndsWith("favicon.ico", StringComparison.Ordinal));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task A_page_that_is_open_loads_its_pieces_from_its_own_version()
    {
        var one = Versioned("1");
        site.Folder = one;
        await VisitAsync("1");

        site.Folder = Versioned("2", previous: one);
        await page.ClickAsync("#nav-user");
        await Expect(page.Locator("#page")).ToHaveTextAsync("User 42");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-app", "1");
        await VisitAsync("2");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Retry_gets_the_new_version_when_the_open_one_is_gone()
    {
        site.Folder = Versioned("1");
        await VisitAsync("1");

        site.Folder = Versioned("2");
        await page.ClickAsync("#nav-user");
        await page.ClickAsync("#retry");
        await Expect(page.Locator("html[data-app=\"2\"] #page")).ToHaveTextAsync("User 42");
    }

    [Fact]
    public async Task A_notice_shows_when_the_page_is_seen_again_after_a_deployment()
    {
        await page.Clock.InstallAsync();
        site.Folder = Versioned("1");
        await VisitAsync("1");
        await SeenAgainAsync();

        // Answers that aren't a version: an error page, a page for every path, nothing at all.
        site.VersionAnswer = (200, "<!doctype html><title>Sign in</title>");
        await SeenAgainAsync();
        site.VersionAnswer = (503, "0123456789abcdef");
        await SeenAgainAsync();
        await context.SetOfflineAsync(true);
        await SeenAgainAsync(asked: false);
        await context.SetOfflineAsync(false);
        await Expect(page.Locator("#new-version")).ToHaveCountAsync(0);

        site.VersionAnswer = null;
        site.Folder = Versioned("2");
        await SeenAgainAsync();
        await page.ClickAsync("#reload");
        await Expect(page.Locator("html[data-app=\"2\"] #page")).ToHaveTextAsync("Home");
        await Expect(page.Locator("#new-version")).ToHaveCountAsync(0);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task A_timed_check_and_an_automatic_reload_work_for_an_app_that_uses_them()
    {
        await page.Clock.InstallAsync();
        var one = Versioned("1");
        var own = File.ReadLines(Path.Combine(one, "nwui.version.txt")).First()[..16];
        // The sample uses neither, so this is AppVersion's module by itself, at the place the build puts it.
        var module = $"/v/{own}/browser/version-test.mjs";
        File.Copy(Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "version.mjs"), Path.Combine(one, module[1..]));
        site.Folder = one;
        await VisitAsync("1");
        await ImportAsync();
        Assert.False(await page.EvaluateAsync<bool>("() => version.reloadPageOnce()"));      // no check found anything yet

        await page.EvaluateAsync("() => { window.found = []; window.watch = version.watchVersion(60000, state => found.push(state)); }");
        await UntilAsync("() => found.length === 1 && found[0] === 0");
        const string Other = "0123456789abcdef 2.0\n";
        site.VersionAnswer = (200, Other + own + " 2999-01-01 1.0\n");
        await page.Clock.FastForwardAsync(61_000);
        await UntilAsync("() => found.at(-1) === 1");       // kept beside the other one
        site.VersionAnswer = (200, Other + own + " 2000-01-01 1.0\n");
        await page.Clock.FastForwardAsync(61_000);
        await UntilAsync("() => found.length === 3 && found.at(-1) === 1");     // past its day, but no publish has removed it
        site.VersionAnswer = (200, Other);
        await page.Clock.FastForwardAsync(61_000);
        await UntilAsync("() => found.at(-1) === 2");       // removed
        await page.EvaluateAsync("() => watch.dispose()");
        site.Clear();
        await page.Clock.FastForwardAsync(61_000);
        await Task.Delay(200);
        Assert.DoesNotContain("/nwui.version.txt", site.Requests);

        Assert.Equal("1.0.1", await page.EvaluateAsync<string>("() => version.versionName()"));
        Assert.Equal(own, await page.EvaluateAsync<string>("() => { document.querySelector('meta[name=nwui-version]').remove(); return version.versionName(); }"));

        // The server keeps sending this version, so only the first call may reload.
        await page.EvaluateAsync("() => { window.before = true; setTimeout(() => version.reloadPageOnce(), 1); }");
        await page.Clock.FastForwardAsync(10);
        await UntilAsync("() => window.before === undefined && document.querySelector('#page') !== null");
        await ImportAsync();
        // A watch that never checks by itself gets what another check finds, before that one's answer.
        site.Clear();
        Assert.Equal("true 2", await page.EvaluateAsync<string>(
            "async () => { let got; const w = version.watchVersion(-1, s => got = s); const other = await version.checkVersion(); w.dispose(); return other + ' ' + got; }"));
        Assert.Single(site.Requests, "/nwui.version.txt");
        Assert.False(await page.EvaluateAsync<bool>("() => version.reloadPageOnce()"));

        // An error in one part of the app keeps nothing from the others; two checks at once are one request; and new watches ask
        // nothing so soon after a check.
        site.Clear();
        Assert.Equal("broken 2,2 true true", await page.EvaluateAsync<string>("""
            async () => {
              // Until something is typed, the page's recovery script (build/recover.js) asks too when it sees an error.
              dispatchEvent(new Event("input"));
              let error;
              addEventListener("error", e => { e.preventDefault(); error = e.error.message; }, { once: true });
              const got = [];
              const watches = [version.watchVersion(-1, () => { throw new Error("broken"); }),
                version.watchVersion(0, s => got.push(s)), version.watchVersion(0, s => got.push(s))];
              const answers = await Promise.all([version.checkVersion(), version.checkVersion()]);
              for (const watch of watches) watch.dispose();
              return [error, got, ...answers].join(" ");
            }
            """));
        Assert.Single(site.Requests, "/nwui.version.txt");

        // Without an answer, only the watch that something may wait on hears of it.
        site.VersionAnswer = (500, "");
        Assert.Equal("-1", await page.EvaluateAsync<string>("""
            async () => {
              const got = [];
              const watches = [version.watchVersion(-1, s => got.push(s)), version.watchVersion(0, s => got.push("timed " + s))];
              version.askVersion();
              await version.checkVersion();
              for (const watch of watches) watch.dispose();
              return got.join(" ");
            }
            """));

        // One that asks while it hears an answer gets another.
        Assert.Equal(2, await page.EvaluateAsync<int>("""
            () => new Promise(resolve => {
              let heard = 0;
              const watch = version.watchVersion(-1, () => {
                if (++heard === 1) return version.askVersion();
                watch.dispose();
                resolve(heard);
              });
              version.askVersion();
            })
            """));
        Assert.Empty(errors);

        Task ImportAsync() => page.EvaluateAsync("async url => { window.version = await import(url); }", module);
    }

    [Fact]
    public async Task The_recovery_script_leaves_other_images_and_typed_text_alone()
    {
        site.Folder = Versioned("1");
        await VisitAsync("1");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        site.Clear();
        await page.EvaluateAsync("""
            () => new Promise(resolve => {
              const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
              const image = document.createElementNS("http://www.w3.org/2000/svg", "image");
              image.addEventListener("error", () => setTimeout(resolve, 100));
              image.setAttribute("href", "/missing.png");
              svg.append(image);
              document.body.append(svg);
            })
            """);
        Assert.Empty(errors);
        Assert.DoesNotContain("/nwui.version.txt", site.Requests);

        // Typed while the script waits for its answer: the page stays, whatever the answer is.
        Assert.Null(await page.EvaluateAsync<string?>("""
            async () => {
              const real = window.fetch;
              let answer;
              window.fetch = () => new Promise(resolve => { answer = resolve; });
              dispatchEvent(new ErrorEvent("error"));
              window.fetch = real;
              dispatchEvent(new Event("input"));
              answer(new Response("ffffffffffffffff 2.0\n"));
              await new Promise(resolve => setTimeout(resolve, 200));
              return sessionStorage.getItem("nwui.reloads");
            }
            """));
    }

    private async Task UntilAsync(string script)
    {
        for (var i = 0; i < 200; i++)
        {
            try
            {
                if (await page.EvaluateAsync<bool>(script))
                {
                    return;
                }
            }
            catch (PlaywrightException)
            {
                // The page is loading again.
            }

            await Task.Delay(50);
        }

        Assert.Fail("Never true: " + script);
    }

    // More than a minute later: the page asks at most once a minute.
    private async Task SeenAgainAsync(bool asked = true)
    {
        site.Clear();
        await page.Clock.FastForwardAsync(61_000);
        await page.EvaluateAsync("() => document.dispatchEvent(new Event('visibilitychange'))");
        for (var i = 0; asked && i < 100 && !site.Requests.Contains("/nwui.version.txt"); i++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(asked, site.Requests.Contains("/nwui.version.txt"));
        await Task.Delay(100);
    }

    [Fact]
    public async Task An_old_page_from_the_cache_reloads_itself_when_its_version_is_gone()
    {
        // The browser keeps the page and the old copy of the script that reloads it, but not the app's files, as after it has
        // cleaned up its cache.
        site.CacheControl = path => path == "/" ? StaticSite.Forever : path == "/nwui.recover.js" ? StaticSite.Versioned(path) : "no-store";
        site.Folder = Versioned("1");
        await VisitAsync("1");

        site.Folder = Versioned("2");
        await VisitAsync("2");
    }

    [Fact]
    public async Task A_server_that_keeps_sending_the_old_page_does_not_make_it_reload_for_ever()
    {
        var one = Versioned("1");
        Directory.Delete(Path.Combine(one, "v"), true);
        site.Folder = one;
        site.VersionAnswer = (200, "0123456789abcdef\n");

        await page.GotoAsync("/");
        await Task.Delay(3000);
        Assert.Equal(2, site.Requests.Count(r => r == "/"));
    }

    [Fact]
    public async Task A_rolled_back_site_starts_the_earlier_version()
    {
        var one = Versioned("1");
        var two = Versioned("2", previous: one);
        site.Folder = two;
        await VisitAsync("2");

        var psi = new ProcessStartInfo("node");
        foreach (var a in new[] { Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "build", "versions.mjs"), "--dir", two, "--rollback", VersionOf(one) })
        {
            psi.ArgumentList.Add(a);
        }

        using (var node = Process.Start(psi)!)
        {
            await node.WaitForExitAsync();
            Assert.Equal(0, node.ExitCode);
        }

        await VisitAsync("1");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task A_changed_stylesheet_reaches_a_browser_that_keeps_the_last_version()
    {
        site.CacheControl = path => path.StartsWith("/v/", StringComparison.Ordinal) ? StaticSite.Forever : "no-cache";
        var one = Versioned("1", change: dir =>
        {
            File.WriteAllText(Path.Combine(dir, "test.css"), "#page { color: rgb(1, 1, 1) }");
            var html = Path.Combine(dir, "index.html");
            File.WriteAllText(html, File.ReadAllText(html).Replace("</head>", "<link rel=\"stylesheet\" href=\"/test.css\"></head>", StringComparison.Ordinal));
        });
        site.Folder = one;
        await VisitAsync("1");
        await Expect(page.Locator("#page")).ToHaveCSSAsync("color", "rgb(1, 1, 1)");

        var css = Path.Combine(one + "-changed.css");
        var list = Path.Combine(one + "-files.txt");
        var two = one + "-two";
        File.WriteAllText(css, "#page { color: rgb(2, 2, 2) }");
        File.WriteAllText(list, css + "|test.css");
        var psi = new ProcessStartInfo("node");
        foreach (var a in new[] { Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", "build", "versions.mjs"), "--dir", two, "--files", list, "--previous", one })
        {
            psi.ArgumentList.Add(a);
        }

        using (var node = Process.Start(psi)!)
        {
            await node.WaitForExitAsync();
            Assert.Equal(0, node.ExitCode);
        }

        site.Folder = two;
        await VisitAsync("1");
        await Expect(page.Locator("#page")).ToHaveCSSAsync("color", "rgb(2, 2, 2)");
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_image_in_a_template_loads_from_the_version_if_it_has_one(bool versioned)
    {
        site.Folder = versioned ? Versioned("1") : Copy("1");
        await VisitAsync("1");
        await page.ClickAsync("#show-help");
        var image = page.Locator("#help-icon");
        await Expect(image).ToHaveAttributeAsync("src", versioned ? $"/v/{VersionOf(site.Folder)}/images/help.svg" : "/images/help.svg");
        await Expect(image).ToHaveJSPropertyAsync("naturalWidth", 24);
        Assert.Contains(await image.GetAttributeAsync("src"), site.Requests);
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

        /// <summary>What to answer for nwui.version.txt instead of the file.</summary>
        public (int Status, string Body)? VersionAnswer { get; set; }

        public string[] Requests { get { lock (requests) { return requests.ToArray(); } } }

        public string[] Missing { get { lock (requests) { return missing.ToArray(); } } }

        public void Clear() { lock (requests) { requests.Clear(); } }

        // What docs/deployment.md tells a host to send.
        public static string Versioned(string path) =>
            path.Contains("/v/", StringComparison.Ordinal) ? Forever
            : path.EndsWith("/nwui.recover.js", StringComparison.Ordinal) ? "public, max-age=86400"
            : "no-cache";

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
            if (VersionAnswer is { } answer && path.EndsWith("/nwui.version.txt", StringComparison.Ordinal))
            {
                response.StatusCode = answer.Status;
                response.OutputStream.Write(System.Text.Encoding.UTF8.GetBytes(answer.Body));
                return;
            }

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
                ".svg" => "image/svg+xml",
                _ => "text/plain",
            };
            response.Headers["Cache-Control"] = CacheControl(path);
            // The script sources of docs/security.md's policy: no inline script.
            response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval' blob:; style-src 'self' 'unsafe-inline'; img-src 'self' data:";
            response.OutputStream.Write(File.ReadAllBytes(file));
        }
    }
}
