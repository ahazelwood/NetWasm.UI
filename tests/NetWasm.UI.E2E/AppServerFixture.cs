using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Playwright;

namespace NetWasm.UI.E2E;

/// <summary>
/// Publishes and serves a sample (default <c>samples/Counter</c>) with the dev server (once per test run, when the first test that uses it starts)
/// and launches the browser named by <c>E2E_BROWSER</c> (default Chromium).
/// Set <c>NETWASM_UI_E2E_URL</c> (e.g. http://localhost:8765) to test an already running server instead.
/// </summary>
public class AppServerFixture : IAsyncLifetime
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(10);

    // Dev servers publish shared projects; start them one at a time to avoid concurrent builds.
    private static readonly SemaphoreSlim StartGate = new(1, 1);
    private readonly StringBuilder log = new();
    private readonly string sample;
    private Process? server;
    private IPlaywright? playwright;
    private Task? started;

    public AppServerFixture()
        : this("Counter")
    {
    }

    protected AppServerFixture(string sample) => this.sample = sample;

    public string BaseUrl { get; private set; } = string.Empty;

    public IBrowser Browser { get; private set; } = null!;

    /// <summary>Nothing yet: xUnit creates every fixture of a collection, also those no selected test uses.</summary>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>
    /// Starts the server and the browser on the first call; later calls get the same task, so a failed start fails each
    /// test that needs this sample. A collection runs its tests one at a time, so no two calls overlap.
    /// </summary>
    public Task StartAsync() => started ??= StartServerAndBrowserAsync();

    private async Task StartServerAndBrowserAsync()
    {
        var external = sample == "Counter" ? Environment.GetEnvironmentVariable("NETWASM_UI_E2E_URL") : null;
        await StartGate.WaitAsync();
        try
        {
            BaseUrl = string.IsNullOrEmpty(external) ? await StartServerAsync() : external.TrimEnd('/');
        }
        finally
        {
            StartGate.Release();
        }

        playwright = await Playwright.CreateAsync();
        var browserName = BrowserName;
        try
        {
            var options = new BrowserTypeLaunchOptions { Headless = Environment.GetEnvironmentVariable("HEADED") != "1", Channel = Channel };
            Browser = await playwright[browserName].LaunchAsync(options);
        }
        catch (PlaywrightException ex)
        {
            throw new InvalidOperationException(
                $"{browserName} for Playwright is not installed. Run: pwsh tests/NetWasm.UI.E2E/bin/Debug/net10.0/playwright.ps1 install {browserName}",
                ex);
        }
    }

    /// <summary>The Playwright browser to run in: <c>E2E_BROWSER</c> = chromium (default), firefox or webkit.</summary>
    public static string BrowserName =>
        Environment.GetEnvironmentVariable("E2E_BROWSER") is { Length: > 0 } name ? name : "chromium";

    /// <summary>
    /// The browser channel: <c>E2E_CHANNEL</c> = chrome, msedge or chromium (Playwright's own). For Chromium on Windows
    /// ARM64 it defaults to an installed Chrome, else Edge: Playwright's Chromium there is an x64 build that runs
    /// emulated and is too slow for Debug Wasm.
    /// </summary>
    static string? Channel
    {
        get
        {
            var channel = Environment.GetEnvironmentVariable("E2E_CHANNEL") is { Length: > 0 } c ? c : null;
            if (channel is null && BrowserName == "chromium" && OperatingSystem.IsWindows()
                && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64)
            {
                var chromeInstalled = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }
                    .Any(f => File.Exists(Path.Combine(Environment.GetFolderPath(f), "Google", "Chrome", "Application", "chrome.exe")));
                channel = chromeInstalled ? "chrome" : "msedge";
            }

            return channel == "chromium" ? null : channel;
        }
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        playwright?.Dispose();
        if (server is { HasExited: false })
        {
            server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync();
        }

        server?.Dispose();
    }

    /// <summary>Starts the server and returns its address.</summary>
    protected virtual async Task<string> StartServerAsync()
    {
        var root = FindRepoRoot();
        await PrepareAsync(root);
        var port = FreePort();
        var psi = new ProcessStartInfo(ServerFileName)
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        NoNodeReuse(psi);
        foreach (var a in ServerArguments(port))
        {
            psi.ArgumentList.Add(a);
        }

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server = new Process { StartInfo = psi, EnableRaisingEvents = true };
        server.OutputDataReceived += (_, e) => OnLine(e.Data, ready);
        server.ErrorDataReceived += (_, e) => OnLine(e.Data, ready);
        server.Exited += (_, _) => ready.TrySetException(new InvalidOperationException($"Dev server exited ({server.ExitCode}).\n{Log()}"));
        server.Start();
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();

        var done = await Task.WhenAny(ready.Task, Task.Delay(StartupTimeout));
        if (done != ready.Task)
        {
            throw new TimeoutException($"Dev server did not start within {StartupTimeout}.\n{Log()}");
        }

        await ready.Task;
        return $"http://localhost:{port}";
    }

    /// <summary>The server executable: <c>dotnet</c> unless overridden.</summary>
    protected virtual string ServerFileName => "dotnet";

    /// <summary>Runs before the server starts (e.g. to publish what it serves); <paramref name="root"/> is the repo root.</summary>
    protected virtual Task PrepareAsync(string root) => Task.CompletedTask;

    /// <summary>The <see cref="ServerFileName"/> arguments that start the server on <paramref name="port"/>: the dev server for the sample.</summary>
    protected virtual IEnumerable<string> ServerArguments(int port) =>
        ["run", "--project", Path.Combine("tools", "DevServer"), "--", Path.Combine("samples", sample), "--port", port.ToString(), "--no-watch"];

    /// <summary>True for the server's output line that says it accepts requests.</summary>
    protected virtual bool IsReadyLine(string line) => line.StartsWith("Listening:", StringComparison.Ordinal);

    private void OnLine(string? line, TaskCompletionSource ready)
    {
        if (line is null)
        {
            return;
        }

        lock (log)
        {
            log.AppendLine(line);
        }

        if (IsReadyLine(line))
        {
            ready.TrySetResult();
        }
    }

    private string Log()
    {
        lock (log)
        {
            return log.ToString();
        }
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>
    /// Keeps a build from leaving MSBuild nodes behind, or connecting to ones another fixture left: those are in the
    /// process tree of the server that started them and die when it is killed, failing a build still using them
    /// ("Child node exited prematurely").
    /// </summary>
    internal static void NoNodeReuse(ProcessStartInfo psi)
    {
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
    }

    /// <summary><see cref="PublishAsync"/> for a test: not while a fixture builds, maybe the same sample.</summary>
    internal static async Task PublishAloneAsync(string project, string output, params string[] properties)
    {
        await StartGate.WaitAsync();
        try
        {
            await PublishAsync(FindRepoRoot(), project, output, properties);
        }
        finally
        {
            StartGate.Release();
        }
    }

    /// <summary>Publishes <paramref name="project"/> in Release into <paramref name="output"/>.</summary>
    internal static async Task PublishAsync(string root, string project, string output, params string[] properties)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        NoNodeReuse(psi);
        foreach (var a in new[] { "publish", project, "-o", output }.Concat(properties))
        {
            psi.ArgumentList.Add(a);
        }

        using var publish = Process.Start(psi)!;
        var stdout = publish.StandardOutput.ReadToEndAsync();
        var stderr = publish.StandardError.ReadToEndAsync();
        await publish.WaitForExitAsync();
        if (publish.ExitCode != 0)
        {
            throw new InvalidOperationException($"Publishing {project} failed ({publish.ExitCode}).\n{await stdout}\n{await stderr}");
        }
    }

    internal static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find NetWasm.UI.slnx above " + AppContext.BaseDirectory);
    }
}

/// <summary>Serves <c>samples/Widgets</c>: one Wasm module instantiated several times on one page.</summary>
public sealed class WidgetsServerFixture : AppServerFixture
{
    public WidgetsServerFixture()
        : base("Widgets")
    {
    }
}

/// <summary>Serves <c>samples/Fetch</c>: NetWasm.Browser's fetch + System.Text.Json with Resource and Suspense.</summary>
public sealed class FetchServerFixture : AppServerFixture
{
    public FetchServerFixture()
        : base("Fetch")
    {
    }
}

/// <summary>Serves <c>samples/Interop</c>: a JS library wrapped in a component via [JSImport].</summary>
public sealed class InteropServerFixture : AppServerFixture
{
    public InteropServerFixture()
        : base("Interop")
    {
    }
}

/// <summary>Serves <c>samples/Primitives</c>: dialog, popover, tabs and generic components built on core primitives.</summary>
public sealed class PrimitivesServerFixture : AppServerFixture
{
    public PrimitivesServerFixture()
        : base("Primitives")
    {
    }
}

/// <summary>Serves <c>samples/Board</c>: reactive models ([Reactive] classes, SignalList and SignalDictionary properties, an [EditModel]) beside their source.</summary>
public sealed class BoardServerFixture : AppServerFixture
{
    public BoardServerFixture()
        : base("Board")
    {
    }
}

/// <summary>Serves <c>samples/Routing</c>: the router's opt-in features, prerendered at publish time.</summary>
public sealed class RoutingServerFixture : AppServerFixture
{
    public RoutingServerFixture()
        : base("Routing")
    {
    }
}

/// <summary>Serves <c>samples/KeptPages</c>: pages that keep their state, and a route table that changes.</summary>
public sealed class KeptPagesServerFixture : AppServerFixture
{
    public KeptPagesServerFixture()
        : base("KeptPages")
    {
    }
}

/// <summary>Serves <c>samples/LazyRouting</c>: lazy routes and views, built with NetWasm code splitting.</summary>
public sealed class LazyRoutingServerFixture : AppServerFixture
{
    public LazyRoutingServerFixture()
        : base("LazyRouting")
    {
    }
}

/// <summary>Serves <c>samples/AppBuilder</c>: two roots of one NetWasmApp sharing a singleton, routed and hydrated.</summary>
public sealed class AppBuilderServerFixture : AppServerFixture
{
    public AppBuilderServerFixture()
        : base("AppBuilder")
    {
    }
}

/// <summary>Serves <c>samples/Workers</c>: CPU work in NwUi.Workers web workers and a worker pool.</summary>
public sealed class WorkersServerFixture : AppServerFixture
{
    public WorkersServerFixture()
        : base("Workers")
    {
    }
}

/// <summary>Serves <c>samples/Tsp</c>: a route optimizer streaming tours from a pool of workers.</summary>
public sealed class TspServerFixture : AppServerFixture
{
    public TspServerFixture()
        : base("Tsp")
    {
    }
}

/// <summary>
/// Runs <c>samples/Ssr/Ssr.AspNetCore</c>: pages rendered to HTML by ASP.NET Core (NwUi.Server) and hydrated by the
/// browser app.
/// </summary>
public sealed class SsrServerFixture : AppServerFixture
{
    public SsrServerFixture()
        : base("Ssr")
    {
    }

    protected override IEnumerable<string> ServerArguments(int port) =>
        ["run", "--project", Path.Combine("samples", "Ssr", "Ssr.AspNetCore"), "--urls", $"http://localhost:{port}"];

    protected override bool IsReadyLine(string line) => line.Contains("Now listening on:", StringComparison.Ordinal);
}

/// <summary>
/// Runs <c>samples/Ssr/Ssr.AspNetCore</c> as <c>dotnet publish</c> leaves it, for what only a published server has: the
/// client at <c>Oz</c> with its precompressed files.
/// </summary>
public sealed class PublishedSsrServerFixture : AppServerFixture
{
    private string server = string.Empty;

    public PublishedSsrServerFixture()
        : base("Ssr")
    {
    }

    protected override async Task PrepareAsync(string root)
    {
        var project = Path.Combine(root, "samples", "Ssr", "Ssr.AspNetCore");
        var output = Path.Combine(project, "bin", "e2e");
        await PublishAsync(root, project, output);
        server = Path.Combine(output, "Ssr.AspNetCore.dll");
    }

    protected override IEnumerable<string> ServerArguments(int port) => [server, "--urls", $"http://localhost:{port}"];

    protected override bool IsReadyLine(string line) => line.Contains("Now listening on:", StringComparison.Ordinal);
}

/// <summary>
/// Runs <c>samples/LiveOrders/LiveOrders.Server</c>: server functions with push invalidation over NwUi.Realtime.
/// </summary>
public sealed class LiveOrdersServerFixture : AppServerFixture
{
    public LiveOrdersServerFixture()
        : base("LiveOrders")
    {
    }

    protected override IEnumerable<string> ServerArguments(int port) =>
        ["run", "--project", Path.Combine("samples", "LiveOrders", "LiveOrders.Server"), "--urls", $"http://localhost:{port}"];

    protected override bool IsReadyLine(string line) => line.Contains("Now listening on:", StringComparison.Ordinal);
}
/// <summary>
/// Runs <c>samples/Realtime/Realtime.Server</c>: ASP.NET Core with NwUi.Realtime, serving the Realtime.Client chat.
/// </summary>
public sealed class RealtimeServerFixture : AppServerFixture
{
    public RealtimeServerFixture()
        : base("Realtime")
    {
    }

    protected override IEnumerable<string> ServerArguments(int port) =>
        ["run", "--project", Path.Combine("samples", "Realtime", "Realtime.Server"), "--urls", $"http://localhost:{port}"];

    protected override bool IsReadyLine(string line) => line.Contains("Now listening on:", StringComparison.Ordinal);
}
/// <summary>
/// Runs <c>samples/Ssr/Ssr.Wasi</c>: the same app rendered by a NetWasm wasi:http component under <c>wasmtime serve</c>.
/// </summary>
public sealed class WasiSsrServerFixture() : WasmtimeServerFixture(Path.Combine("samples", "Ssr", "Ssr.Wasi"), "Ssr.Wasi");

/// <summary>Runs <c>tests/NetWasm.UI.WasiRender</c>, the component that overlaps server renders inside one instance.</summary>
public sealed class WasiRenderServerFixture() : WasmtimeServerFixture(Path.Combine("tests", "NetWasm.UI.WasiRender"), "NetWasm.UI.WasiRender");

/// <summary>
/// Publishes the wasi:http component <paramref name="project"/> (a path from the repo root) and serves it with
/// <c>wasmtime serve</c>, as its default configuration does (wasmtime from <c>WASMTIME</c>, the PATH or its default
/// Windows install folder).
/// </summary>
public abstract class WasmtimeServerFixture(string project, string name) : AppServerFixture("Ssr")
{
    private string component = string.Empty;

    protected override string ServerFileName => FindWasmtime();

    protected override async Task PrepareAsync(string root)
    {
        var output = Path.Combine(root, project, "bin", "e2e");
        await PublishAsync(root, project, output);
        component = Path.Combine(output, name + ".wasm");
    }

    protected override IEnumerable<string> ServerArguments(int port) =>
        ["serve", "-Sp3", "-Scli", "--addr", $"127.0.0.1:{port}", component];

    protected override bool IsReadyLine(string line) => line.StartsWith("Serving HTTP on", StringComparison.Ordinal);

    private static string FindWasmtime()
    {
        if (Environment.GetEnvironmentVariable("WASMTIME") is { Length: > 0 } configured)
        {
            return configured;
        }

        var exe = OperatingSystem.IsWindows() ? "wasmtime.exe" : "wasmtime";
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Wasmtime", "bin"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wasmtime", "bin"));
        return candidates.Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("wasmtime is not installed (https://wasmtime.dev); set WASMTIME to its path.");
    }
}

/// <summary>samples/Ssr runs its own servers, apart from the dev-server samples.</summary>
[CollectionDefinition(Name)]
public sealed class SsrCollection : ICollectionFixture<SsrServerFixture>, ICollectionFixture<PublishedSsrServerFixture>
{
    public const string Name = "ssr";
}

/// <summary>samples/LiveOrders runs its own ASP.NET Core server.</summary>
[CollectionDefinition(Name)]
public sealed class LiveOrdersCollection : ICollectionFixture<LiveOrdersServerFixture>
{
    public const string Name = "live-orders";
}
/// <summary>samples/Realtime runs its own ASP.NET Core server.</summary>
[CollectionDefinition(Name)]
public sealed class RealtimeCollection : ICollectionFixture<RealtimeServerFixture>
{
    public const string Name = "realtime";
}
/// <summary>samples/Ssr under wasmtime.</summary>
[CollectionDefinition(Name)]
public sealed class WasiSsrCollection : ICollectionFixture<WasiSsrServerFixture>
{
    public const string Name = "ssr-wasi";
}
/// <summary>tests/NetWasm.UI.WasiRender under wasmtime.</summary>
[CollectionDefinition(Name)]
public sealed class WasiRenderCollection : ICollectionFixture<WasiRenderServerFixture>
{
    public const string Name = "wasi-render";
}

[CollectionDefinition(Name)]
public sealed class AppCollection : ICollectionFixture<AppServerFixture>, ICollectionFixture<WidgetsServerFixture>, ICollectionFixture<FetchServerFixture>, ICollectionFixture<InteropServerFixture>, ICollectionFixture<PrimitivesServerFixture>, ICollectionFixture<BoardServerFixture>, ICollectionFixture<RoutingServerFixture>, ICollectionFixture<KeptPagesServerFixture>, ICollectionFixture<LazyRoutingServerFixture>, ICollectionFixture<AppBuilderServerFixture>, ICollectionFixture<WorkersServerFixture>, ICollectionFixture<TspServerFixture>
{
    public const string Name = "app";
}

/// <summary>Base class: a fresh browser context per test, failing the test on any console error or page error.</summary>
[Collection(AppCollection.Name)]
public abstract class PageTest : IAsyncLifetime
{
    private readonly List<string> errors = new();
    private readonly List<string> allowed = new();
    private readonly List<string> allowedPageErrors = new();
    private IBrowserContext context = null!;

    protected PageTest(AppServerFixture app) => App = app;

    protected AppServerFixture App { get; }

    protected IPage Page { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await App.StartAsync();
        context = await App.Browser.NewContextAsync(new() { BaseURL = App.BaseUrl });
        context.SetDefaultTimeout(15_000);
        Page = await context.NewPageAsync();
        Page.Console += (_, m) =>
        {
            // Chrome and Edge (the defaults on Windows ARM64) request /favicon.ico, which the samples don't ship.
            if (m.Type == "error" && !m.Location.Contains("/favicon.ico", StringComparison.Ordinal)
                && !allowed.Exists(a => m.Text.Contains(a, StringComparison.Ordinal)))
            {
                errors.Add("console: " + m.Text + " (" + m.Location + ")");
            }
        };
        Page.PageError += (_, e) =>
        {
            if (!allowedPageErrors.Exists(a => e.Contains(a, StringComparison.Ordinal)))
            {
                errors.Add("pageerror: " + e);
            }
        };
    }

    public async Task DisposeAsync()
    {
        await context.DisposeAsync();
        Assert.True(errors.Count == 0, "Browser errors:\n" + string.Join("\n", errors));
    }

    /// <summary>Navigates and waits until the app has mounted (the nav is rendered by Wasm, not prerendered).</summary>
    protected async Task OpenAsync(string path)
    {
        await Page.GotoAsync(path);
        await Page.Locator("#app:not([data-nwui-prerender]) nav a").First.WaitForAsync();
    }

    protected ILocator Nav(string href) => Page.Locator($"nav a[href=\"{href}\"]");

    /// <summary>Ignores console errors containing <paramref name="text"/> (e.g. a deliberate 404).</summary>
    protected void AllowConsoleError(string text) => allowed.Add(text);

    /// <summary>Ignores page errors (uncaught errors) containing <paramref name="text"/>.</summary>
    protected void AllowPageError(string text) => allowedPageErrors.Add(text);
}
