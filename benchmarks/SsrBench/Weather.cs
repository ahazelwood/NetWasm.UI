using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace SsrBench;

/// <summary>
/// <c>SsrBench weather</c>: the hosted <c>--ssr</c> reference. Packs this checkout's packages into a local feed,
/// creates <c>dotnet new netwasm-ui-hosted --ssr</c> from it (own template hive and package cache), publishes the
/// server in Release, and loads <c>/weather</c> in headless Chromium with an empty cache: the HTML and its transfer
/// state, every request with its raw, Brotli and transferred bytes, and when the Refresh button first works.
/// <c>--variant functions</c> rewrites the generated app to Server Functions (<see cref="UseServerFunctions"/>): the same
/// page, URL and response, with the hand-written endpoint and HTTP client replaced by generated ones. <c>--variant queries</c>
/// adds NwUi.Data on top (<see cref="UseQueries"/>): the page reads a shared query instead of a keyed resource.
/// <c>--variant fullstack</c> is <c>dotnet new netwasm-ui-hosted --fullstack --ssr</c> as generated (see WeatherChecks.cs for
/// <c>--checks</c> and <c>--throughput</c>).
/// </summary>
internal static partial class Weather
{
    private static readonly string[] Packages =
    [
        "src/NetWasm.UI", "src/NetWasm.UI.Browser", "src/NetWasm.UI.Server", "src/NetWasm.UI.AspNetCore",
        "src/NetWasm.UI.Testing", "src/NetWasm.UI.Workers", "src/NetWasm.UI.ServerFunctions",
        "src/NetWasm.UI.ServerFunctions.Server", "src/NetWasm.UI.ServerFunctions.AspNetCore", "src/NetWasm.UI.Data", "src/NetWasm.UI.Realtime", "src/NetWasm.UI.Realtime.AspNetCore", "src/NetWasm.UI.ServerFunctions.Realtime", "src/NetWasm.UI.ServerFunctions.Realtime.AspNetCore", "tools/DevServer", "templates/NetWasm.UI.Templates",
    ];

    // Runs before the page's scripts: records hydration (app.mjs sets data-ready after app.start) and clicks Refresh
    // from DOMContentLoaded on until a click works: the button turns disabled while loading, or the API is requested.
    private const string Probe = """
        (() => {
          const t = window.__bench = { clicks: 0, api: [] };
          const worked = () => { if (t.lastClick !== undefined && t.interactive === undefined) t.interactive = t.lastClick; };
          new PerformanceObserver(list => {
            for (const e of list.getEntries()) {
              if (e.name.includes('/api/weatherforecast')) { t.api.push(e.startTime); worked(); }
            }
          }).observe({ type: 'resource', buffered: true });
          new MutationObserver(records => {
            for (const r of records) {
              if (r.target === document.documentElement && document.documentElement.dataset.ready && t.ready === undefined) t.ready = performance.now();
              if (r.attributeName === 'disabled' && r.target.matches && r.target.matches('.cta button') && r.target.disabled) worked();
            }
          }).observe(document, { attributes: true, subtree: true, attributeFilter: ['data-ready', 'disabled'] });
          const tick = () => {
            if (t.interactive !== undefined) return;
            const b = document.querySelector('.cta button');
            if (b && !b.disabled) { t.lastClick = performance.now(); t.clicks++; b.click(); }
            setTimeout(tick, 1);
          };
          document.addEventListener('DOMContentLoaded', tick);
        })();
        """;

    private const string Timings = """
        () => {
          const n = performance.getEntriesByType('navigation')[0];
          const fcp = performance.getEntriesByName('first-contentful-paint')[0];
          const t = window.__bench;
          return JSON.stringify({
            ttfbMs: n.responseStart - n.startTime,
            domContentLoadedMs: n.domContentLoadedEventEnd - n.startTime,
            loadMs: n.loadEventEnd - n.startTime,
            firstContentfulPaintMs: fcp ? fcp.startTime : null,
            hydratedMs: t.ready ?? null,
            firstInteractionMs: t.interactive ?? null,
            clicks: t.clicks,
            apiFetchesBeforeInteraction: t.api.filter(x => t.interactive === undefined || x < t.interactive).length,
            rows: document.querySelectorAll('#forecast tbody tr').length,
            error: document.querySelector('.field-error')?.textContent ?? null,
          });
        }
        """;

    public static async Task<int> RunAsync(Options options)
    {
        var repo = FindRepo();
        var work = Path.GetFullPath(options.String("work", Path.Combine(Path.GetTempPath(), "ssrbench-weather")));
        var loads = (int)options.Number("loads", 5);
        var feed = Path.GetFullPath(options["feed"] ?? Path.Combine(work, "feed"));
        var variant = options.String("variant", "manual");
        if (variant is not ("manual" or "functions" or "functions-msgpack" or "functions-stream" or "queries" or "queries-cache" or "realtime" or "push" or "push-hold" or "fullstack"))
        {
            throw new ArgumentException("--variant is manual, functions, functions-msgpack, functions-stream, queries, queries-cache, realtime, push, push-hold or fullstack.");
        }

        var checks = options["checks"] is not null;
        if (checks && variant != "fullstack")
        {
            throw new ArgumentException("--checks needs --variant fullstack.");
        }

        var app = Path.Combine(work, variant switch
        {
            "functions" => "WeatherRefFunctions",
            "functions-msgpack" => "WeatherRefFunctionsMessagePack",
            "functions-stream" => "WeatherRefFunctionsStream",
            "queries" => "WeatherRefQueries",
            "queries-cache" => "WeatherRefQueriesCache",
            "realtime" => "WeatherRefRealtime",
            "push" => "WeatherRefPush",
            "push-hold" => "WeatherRefPushHold",
            "fullstack" => checks ? "WeatherRefFullstackChecks" : "WeatherRefFullstack",
            _ => "WeatherRef",
        });
        var env = new Dictionary<string, string>
        {
            ["NUGET_PACKAGES"] = Path.Combine(work, "packages"),
            ["DOTNET_NOLOGO"] = "1",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        };

        var output = Path.Combine(app, "out");
        if (options["no-build"] is null || !Directory.Exists(output))
        {
            await PublishAsync(repo, work, feed, app, options["feed"] is null, env, variant, checks);
        }
        var client = Path.Combine(output, "client");
        var report = new WeatherReport
        {
            Revision = (await Report.RunAsync("git", "rev-parse HEAD", repo)).Trim(),
            Dirty = (await Report.RunAsync("git", "status --porcelain --untracked-files=no", repo)).Trim().Length > 0,
            Date = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
            Environment = await Report.EnvironmentAsync(),
            Variant = variant,
            Command = (variant == "fullstack" ? "dotnet new netwasm-ui-hosted --fullstack --ssr; " : "dotnet new netwasm-ui-hosted --ssr; ") +
                variant switch
                {
                    "functions" => "Server Functions overlay; ",
                    "functions-stream" => "Server Functions overlay with a streaming query; ",
                    "queries" => "Server Functions and queries overlay; ",
                    "queries-cache" => "Server Functions and queries overlay with StaleTime and CacheTime; ",
                    "realtime" => "Server Functions overlay with one realtime event; ",
                    "push" => "Server Functions and queries overlay with server-pushed invalidation; ",
                    "push-hold" => "Server Functions and queries overlay with server-pushed invalidation and one holding reader; ",
                    "fullstack" when checks => $"check hook (WeatherStore waits {DelayVariable}); ",
                    _ => "",
                } +
                "dotnet publish WeatherRef.Server -c Release (template defaults)",
            ClientFiles = ClientFiles(client),
        };
        // The browser gets no ASP.NET Core or server-side Server Functions code.
        var serverCode = report.ClientFiles
            .Where(f => f.Path.Contains("AspNetCore", StringComparison.Ordinal) ||
                (f.Path.EndsWith(".wasm", StringComparison.Ordinal) && Contains(File.ReadAllBytes(Path.Combine(client, f.Path)), "Microsoft.AspNetCore")))
            .Select(f => f.Path)
            .ToList();
        if (serverCode.Count > 0)
        {
            throw new InvalidOperationException("Server code in the client: " + string.Join(", ", serverCode));
        }
        report.ClientWasmRaw = report.ClientFiles.Where(f => f.Path.EndsWith(".wasm", StringComparison.Ordinal)).Sum(f => f.Raw);
        report.ClientWasmBrotli = report.ClientFiles.Where(f => f.Path.EndsWith(".wasm", StringComparison.Ordinal)).Sum(f => f.Brotli);
        report.ClientCodeRaw = report.ClientFiles.Where(f => IsCode(f.Path)).Sum(f => f.Raw);
        report.ClientCodeBrotli = report.ClientFiles.Where(f => IsCode(f.Path)).Sum(f => f.Brotli);
        if (options["publish-only"] is not null)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{variant}: .wasm {report.ClientWasmRaw} / {report.ClientWasmBrotli} B (raw / Brotli 11), .wasm + .mjs + .js {report.ClientCodeRaw} / {report.ClientCodeBrotli} B"));
            return 0;
        }

        using (var playwright = await Playwright.CreateAsync())
        {
            var (launched, browserName) = await LaunchAsync(playwright, options["channel"]);
            await using var browser = launched;
            report.Browser = browserName;
            if (checks)
            {
                report.Checks = await CheckAsync(output, browser);
            }
            else if (loads > 0)
            {
                await using var server = await WeatherServer.StartAsync(output, null, null);
                report.Url = server.Address + "weather";
                // One load warms the server (JIT, first file reads); the measured loads follow, each with an empty cache.
                for (var i = 0; i <= loads; i++)
                {
                    var load = await LoadAsync(browser, report.Url);
                    if (i > 0)
                    {
                        report.Loads.Add(load);
                    }

                    Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{(i == 0 ? "warm-up" : "load " + i)}: {load.Requests.Count} requests, html {load.HtmlRaw} B (state {load.StateRaw} B), " +
                        $"ttfb {load.TtfbMs:0.#} ms, hydrated {load.HydratedMs:0.#} ms, first interaction {load.FirstInteractionMs:0.#} ms"));
                }
            }
        }

        if (options["throughput"] is not null)
        {
            report.Throughput = await ThroughputAsync(output,
                options.List("concurrency", "1,8,64").Select(c => int.Parse(c, CultureInfo.InvariantCulture)).ToArray(),
                options.Number("warmup", 2), options.Number("duration", 5));
        }

        var json = JsonSerializer.Serialize(report, WeatherJson.Default.WeatherReport);
        if (options["out"] is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(path, json + "\n");
            Console.Error.WriteLine("wrote " + path);
        }

        Console.Write(Markdown(report));
        return report.Loads.All(l => l.FirstInteractionMs is not null && l.Rows == 5 && l.Error is null && l.Hydrated && l.ApiFetchesBeforeInteraction == 0)
            && (report.Checks ?? []).All(c => c.Passed)
            && (report.Throughput ?? []).All(t => t.Errors == 0 && t.Requests > 0) ? 0 : 1;
    }

    private static bool Contains(byte[] bytes, string ascii) =>
        bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(ascii)) >= 0;

    private static async Task PublishAsync(string repo, string work, string feed, string app, bool pack, Dictionary<string, string> env, string variant, bool checks)
    {
        Delete(app);
        if (pack)
        {
            Delete(feed);
            foreach (var project in Packages)
            {
                await Exec("dotnet", ["pack", Path.Combine(repo, project), "-c", "Release", "-o", feed], repo);
            }
        }

        // The packages keep their version between checkouts: drop the cached copies so restore takes this feed's.
        foreach (var cached in Directory.Exists(env["NUGET_PACKAGES"]) ? Directory.GetDirectories(env["NUGET_PACKAGES"], "nwui.*") : [])
        {
            Delete(cached);
        }

        var hive = Path.Combine(work, "hive");
        Delete(hive);
        // The template and its packages come from this checkout only: own template hive, package cache and NwUi* source.
        var templates = Directory.GetFiles(feed, "NwUi.Templates.*.nupkg").Single();
        await Exec("dotnet", ["new", "install", templates, "--debug:custom-hive", hive], work, env);
        await Exec("dotnet", ["new", "netwasm-ui-hosted", "-n", "WeatherRef", "-o", app, "--ssr", .. (variant == "fullstack" ? (string[])["--fullstack"] : []), "--skipRestore", "--debug:custom-hive", hive], work, env);
        await File.WriteAllTextAsync(Path.Combine(app, "nuget.config"), $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                <add key="local" value="{feed}" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="local"><package pattern="NwUi*" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);
        if (variant is "functions" or "functions-msgpack" or "functions-stream" or "queries" or "queries-cache" or "realtime" or "push" or "push-hold")
        {
            await UseServerFunctions(app);
        }

        if (variant == "functions-stream")
        {
            await UseStreaming(app);
        }

        if (variant == "functions-msgpack")
        {
            await UseMessagePack(app);
        }

        if (variant == "realtime")
        {
            await UseRealtime(app);
        }

        if (variant is "queries" or "queries-cache" or "push" or "push-hold")
        {
            await UseQueries(app);
        }

        if (variant is "push" or "push-hold")
        {
            await UsePush(app, hold: variant == "push-hold");
        }

        if (variant == "queries-cache")
        {
            // The client cache: kept 5 minutes after the page leaves, fresh for 30 seconds.
            await EditAsync(app, "WeatherRef.Shared/WeatherApi.cs",
                [("Path = \"/api/weatherforecast\", Transfer = true)]", "Path = \"/api/weatherforecast\", Transfer = true, StaleTime = 30, CacheTime = 300)]")]);
        }

        if (checks)
        {
            await UseCheckHooks(app);
        }

        await Exec("dotnet", ["publish", "WeatherRef.Server", "-c", "Release", "-o", Path.Combine(app, "out")], app, env);
    }

    /// <summary>
    /// The migration in docs/server-functions.md, applied to the generated app: IWeatherApi becomes an IServerContract,
    /// the server registers WeatherStore behind its guard and maps the generated endpoint (same URL and JSON), the SSR
    /// render injects the guarded service, and the client registers the generated proxy instead of HttpWeatherApi.
    /// Every edit must match the template, so a template change fails here instead of measuring something else.
    /// </summary>
    private static async Task UseServerFunctions(string app)
    {
        var version = await PackageVersionAsync(app);
        string Package(string id) => $"<PackageReference Include=\"{id}\" Version=\"{version}\" />";

        await Edit("WeatherRef.Shared/WeatherRef.Shared.csproj", (Package("NwUi"), Package("NwUi") + Package("NwUi.ServerFunctions")));
        await Edit("WeatherRef.Shared/WeatherApi.cs",
            ("using System.Threading.Tasks;", "using System.Threading.Tasks;\nusing NetWasm.UI.ServerFunctions;"),
            ("public interface IWeatherApi\n{\n", "public interface IWeatherApi : IServerContract\n{\n    [Query(\"weather.forecast.v1\", Path = \"/api/weatherforecast\", Transfer = true)]\n"));

        await Edit("WeatherRef.Server/WeatherRef.Server.csproj",
            (Package("NwUi.AspNetCore"), Package("NwUi.AspNetCore") + Package("NwUi.ServerFunctions.AspNetCore")));
        await Edit("WeatherRef.Server/Program.cs",
            ("var builder = WebApplication.CreateBuilder(args);\n",
                "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());\n"),
            ("app.MapGet(\"/api/weatherforecast\", () => Results.Text(ApiJson.Serialize(WeatherStore.Forecast()), \"application/json\"));", "app.MapServerFunctions();"),
            ("configure: (_, options) => options.Services = new Services().Add<IWeatherApi>(new WeatherStore()));",
                "configure: (context, options) => options.Services = new Services().Add(context.RequestServices.GetRequiredService<IWeatherApi>()));"));

        await Edit("WeatherRef.Client/WeatherRef.Client.csproj", (Package("NwUi.Browser"), Package("NwUi.Browser") + Package("NwUi.ServerFunctions")));
        await Edit("WeatherRef.Client/Program.cs",
            ("using NetWasm.UI.Browser;", "using NetWasm.UI.Browser;\nusing NetWasm.UI.ServerFunctions;"),
            ("        // The browser's fetch (NetWasm.Browser) rather than HttpClient, which would add about 200 KB to the download.\n        builder.Services.Add<IWeatherApi>(new HttpWeatherApi(Fetch.Default, origin + \"/\"));",
                "        builder.Services.AddServerClient<IWeatherApi>();"));
        File.Delete(Path.Combine(app, "WeatherRef.Client", "WeatherApi.cs"));

        Task Edit(string file, params (string Old, string New)[] edits) => EditAsync(app, file, edits);
    }

    /// <summary>
    /// <see cref="UseServerFunctions"/> with MessagePack: the client asks for it, and the server render writes the page's
    /// transfer state in it. Same endpoint and DTOs; only the bytes on the wire and the codecs in the Wasm change.
    /// </summary>
    private static async Task UseMessagePack(string app)
    {
        await EditAsync(app, "WeatherRef.Server/Program.cs",
            [("options => options.AllowAnonymous());", "options => options.AllowAnonymous().UseMessagePack());")]);
        await EditAsync(app, "WeatherRef.Client/Program.cs",
            [("builder.Services.AddServerClient<IWeatherApi>();", "builder.Services.AddServerClient<IWeatherApi>(o => o.UseMessagePack());")]);
    }
    /// <summary>
    /// A streaming query on top of <see cref="UseServerFunctions"/>: the contract gains
    /// <c>IAsyncEnumerable&lt;WeatherForecast&gt; StreamForecastAsync</c>, and the page gets a Stream button that reads it
    /// with <c>await foreach</c>. Measures what an app that does stream pays (the frame reader and writer, the stream proxy).
    /// </summary>
    private static async Task UseStreaming(string app)
    {
        await EditAsync(app, "WeatherRef.Shared/WeatherApi.cs",
        [
            ("using System;\n", "using System;\nusing System.Collections.Generic;\nusing System.Runtime.CompilerServices;\n"),
            ("    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);\n",
                "    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);\n\n" +
                "    [Query(\"weather.stream.v1\", Path = \"/api/weatherstream\")]\n" +
                "    IAsyncEnumerable<WeatherForecast> StreamForecastAsync(CancellationToken ct);\n"),
            ("    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct) => Task.FromResult(Forecast());\n",
                "    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct) => Task.FromResult(Forecast());\n\n" +
                "    public async IAsyncEnumerable<WeatherForecast> StreamForecastAsync([EnumeratorCancellation] CancellationToken ct)\n" +
                "    {\n" +
                "        foreach (var forecast in Forecast())\n" +
                "        {\n" +
                "            await Task.Yield();\n" +
                "            yield return forecast;\n" +
                "        }\n" +
                "    }\n"),
        ]);
        await EditAsync(app, "WeatherRef.Shared/Pages/WeatherPage.nwui",
        [
            ("    <div class=\"cta\">\n",
                "    <p id=\"streamed\">@streamed.Value</p>\n    <button id=\"stream\" @onclick=\"() => _ = StreamAsync()\">Stream</button>\n    <div class=\"cta\">\n"),
            ("@code {\n",
                "@code {\n" +
                "    private readonly Signal<int> streamed = new(0);\n\n" +
                "    private async Task StreamAsync()\n" +
                "    {\n" +
                "        streamed.Value = 0;\n" +
                "        await foreach (var forecast in Api.StreamForecastAsync(default))\n" +
                "        {\n" +
                "            streamed.Value++;\n" +
                "        }\n" +
                "    }\n\n"),
        ]);
    }

    /// <summary>
    /// One realtime event on top of <see cref="UseServerFunctions"/> (docs/realtime.md): the shared project gains
    /// <c>ForecastUpdated : IRealtimeEvent</c>, the page refetches when it arrives, the browser app adds
    /// <c>AddRealtime()</c> and the server <c>AddRealtime</c> and <c>MapRealtime</c>. Measures what an app that does
    /// use realtime pays (the SSE module, the client, one event type's codecs).
    /// </summary>
    private static async Task UseRealtime(string app)
    {
        var version = await PackageVersionAsync(app);
        string Package(string id) => $"<PackageReference Include=\"{id}\" Version=\"{version}\" />";

        await Edit("WeatherRef.Shared/WeatherRef.Shared.csproj", (Package("NwUi.ServerFunctions"), Package("NwUi.ServerFunctions") + Package("NwUi.Realtime")));
        await Edit("WeatherRef.Shared/WeatherApi.cs",
            ("using NetWasm.UI.ServerFunctions;", "using NetWasm.UI.ServerFunctions;\nusing NetWasm.UI.Realtime;"),
            ("public interface IWeatherApi : IServerContract\n", "public sealed record ForecastUpdated(int Version) : IRealtimeEvent;\n\npublic interface IWeatherApi : IServerContract\n"));
        await Edit("WeatherRef.Shared/Pages/WeatherPage.nwui",
            ("@inject IWeatherApi Api", "@inject IWeatherApi Api\n@inject EventChannel<ForecastUpdated> Updates"),
            ("    partial void OnInit() =>\n        forecasts = Resource.Create(\"weather\", Api.GetForecastAsync, ApiJson.Serialize, ApiJson.Deserialize);",
                "    partial void OnInit()\n    {\n        forecasts = Resource.Create(\"weather\", Api.GetForecastAsync, ApiJson.Serialize, ApiJson.Deserialize);\n" +
                "        Updates.Subscribe(_ => forecasts.Refetch());\n    }"));

        await Edit("WeatherRef.Server/WeatherRef.Server.csproj",
            (Package("NwUi.ServerFunctions.AspNetCore"), Package("NwUi.ServerFunctions.AspNetCore") + Package("NwUi.Realtime.AspNetCore")));
        await Edit("WeatherRef.Server/Program.cs",
            ("builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());\n",
                "builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());\nbuilder.Services.AddRealtime(options => options.AllowAnonymous());\n"),
            ("app.MapServerFunctions();", "app.MapServerFunctions();\napp.MapRealtime();"),
            (".Add(context.RequestServices.GetRequiredService<IWeatherApi>()));",
                ".Add(context.RequestServices.GetRequiredService<IWeatherApi>()).Add(new NetWasm.UI.Reactive.EventChannel<ForecastUpdated>()));"));

        await Edit("WeatherRef.Client/WeatherRef.Client.csproj", (Package("NwUi.ServerFunctions"), Package("NwUi.ServerFunctions") + Package("NwUi.Realtime")));
        await Edit("WeatherRef.Client/Program.cs",
            ("using NetWasm.UI.ServerFunctions;", "using NetWasm.UI.ServerFunctions;\nusing NetWasm.UI.Realtime;"),
            ("builder.Services.AddServerClient<IWeatherApi>();", "builder.Services.AddServerClient<IWeatherApi>();\n        builder.Services.AddRealtime();"));

        Task Edit(string file, params (string Old, string New)[] edits) => EditAsync(app, file, edits);
    }
    /// <summary>
    /// Server-pushed invalidation on top of <see cref="UseQueries"/> (docs/data.md): the contract gains a command that
    /// invalidates the forecast, the browser app adds <c>AddRealtime()</c> and <c>AddServerInvalidation()</c>, and the server
    /// <c>AddRealtime</c>, <c>AddServerInvalidation</c> and <c>MapRealtime</c>. Measures what an app that does use push pays
    /// (the realtime client, the invalidation event and receiver, the command's client filter). With
    /// <paramref name="hold"/> the page also holds its query (<c>HoldRemoteChanges()</c>) and shows when it changed: what
    /// one holding reader adds.
    /// </summary>
    private static async Task UsePush(string app, bool hold)
    {
        var version = await PackageVersionAsync(app);
        string Package(string id) => $"<PackageReference Include=\"{id}\" Version=\"{version}\" />";

        await Edit("WeatherRef.Shared/WeatherRef.Shared.csproj", (Package("NwUi.Data"), Package("NwUi.Data") + Package("NwUi.ServerFunctions.Realtime")));
        await Edit("WeatherRef.Shared/WeatherApi.cs",
            ("    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);\n",
                "    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);\n\n    [Invalidates(nameof(GetForecastAsync))]\n    Task RefreshForecastAsync(CancellationToken ct);\n"),
            ("    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct) => Task.FromResult(Forecast());\n",
                "    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct) => Task.FromResult(Forecast());\n\n" +
                "    public Task RefreshForecastAsync(CancellationToken ct) => Task.CompletedTask;\n"));
        if (hold)
        {
            await Edit("WeatherRef.Shared/Pages/WeatherPage.nwui",
                ("@using NetWasm.UI.Data", "@using NetWasm.UI.Data\n@using NetWasm.UI.ServerFunctions.Realtime"),
                ("    <div class=\"cta\">\n", "    @if (held.Changed) {\n        <p class=\"notice\">The forecast changed.</p>\n    }\n    <div class=\"cta\">\n"),
                ("private Query<WeatherForecast[]> forecasts = null!;", "private Query<WeatherForecast[]> forecasts = null!;\n    private HeldQuery<WeatherForecast[]> held = null!;"),
                ("forecasts = Api.GetForecastQuery();", "held = (forecasts = Api.GetForecastQuery()).HoldRemoteChanges();"));
        }

        await Edit("WeatherRef.Server/WeatherRef.Server.csproj",
            (Package("NwUi.ServerFunctions.AspNetCore"), Package("NwUi.ServerFunctions.AspNetCore") + Package("NwUi.ServerFunctions.Realtime.AspNetCore")));
        await Edit("WeatherRef.Server/Program.cs",
            ("builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());\n",
                "builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());\n" +
                "builder.Services.AddRealtime(options => options.AllowAnonymous());\nbuilder.Services.AddServerInvalidation();\n"),
            ("app.MapServerFunctions();", "app.MapServerFunctions();\napp.MapRealtime();"));

        await Edit("WeatherRef.Client/WeatherRef.Client.csproj", (Package("NwUi.ServerFunctions"), Package("NwUi.ServerFunctions") + Package("NwUi.ServerFunctions.Realtime")));
        await Edit("WeatherRef.Client/Program.cs",
            ("using NetWasm.UI.Data;", "using NetWasm.UI.Data;\nusing NetWasm.UI.Realtime;\nusing NetWasm.UI.ServerFunctions.Realtime;"),
            ("        builder.AddQueries();", "        builder.AddQueries();\n        builder.Services.AddRealtime();\n        builder.AddServerInvalidation();"));

        Task Edit(string file, params (string Old, string New)[] edits) => EditAsync(app, file, edits);
    }

    /// <summary>
    /// NwUi.Data on top of <see cref="UseServerFunctions"/> (docs/data.md): the page reads the generated
    /// <c>GetForecastQuery()</c> instead of a keyed resource, and the browser app adds queries. The server render gets its
    /// own QueryClient without registering one.
    /// </summary>
    private static async Task UseQueries(string app)
    {
        var version = await PackageVersionAsync(app);
        string Package(string id) => $"<PackageReference Include=\"{id}\" Version=\"{version}\" />";

        await Edit("WeatherRef.Shared/WeatherRef.Shared.csproj", (Package("NwUi"), Package("NwUi") + Package("NwUi.Data")));
        await Edit("WeatherRef.Client/Program.cs",
            ("using NetWasm.UI.Browser;", "using NetWasm.UI.Browser;\nusing NetWasm.UI.Data;"),
            ("builder.Services.AddServerClient<IWeatherApi>();", "builder.Services.AddServerClient<IWeatherApi>();\n        builder.AddQueries();"));
        await Edit("WeatherRef.Shared/Pages/WeatherPage.nwui",
            ("@using WeatherRef.Shared", "@using WeatherRef.Shared\n@using NetWasm.UI.Data"),
            ("private Resource<WeatherForecast[]> forecasts = null!;", "private Query<WeatherForecast[]> forecasts = null!;"),
            ("forecasts = Resource.Create(\"weather\", Api.GetForecastAsync, ApiJson.Serialize, ApiJson.Deserialize);", "forecasts = Api.GetForecastQuery();"));

        Task Edit(string file, params (string Old, string New)[] edits) => EditAsync(app, file, edits);
    }

    private static async Task<string> PackageVersionAsync(string app) =>
        Regex.Match(await File.ReadAllTextAsync(Path.Combine(app, "WeatherRef.Shared", "WeatherRef.Shared.csproj")),
            "<PackageReference Include=\"NwUi\" Version=\"([^\"]+)\" />").Groups[1].Value;

    private static async Task EditAsync(string app, string file, (string Old, string New)[] edits)
    {
        var path = Path.Combine(app, file);
        var text = (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (var (old, replacement) in edits)
        {
            if (!text.Contains(old, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The template changed: '{old}' is not in {file}.");
            }

            text = text.Replace(old, replacement, StringComparison.Ordinal);
        }

        await File.WriteAllTextAsync(path, text);
    }

    private static void Delete(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static bool IsCode(string path) =>
        path.EndsWith(".wasm", StringComparison.Ordinal) || path.EndsWith(".mjs", StringComparison.Ordinal) || path.EndsWith(".js", StringComparison.Ordinal);

    /// <summary>
    /// Playwright's Chromium, or <paramref name="channel"/>. As in benchmarks/Runner, Windows ARM64 defaults to the
    /// installed Chrome (or Edge): Playwright only ships an x64 Chromium there, which would run emulated.
    /// </summary>
    private static async Task<(IBrowser Browser, string Name)> LaunchAsync(IPlaywright playwright, string? channel)
    {
        if (channel is null && OperatingSystem.IsWindows()
            && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64)
        {
            var chromeInstalled = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }
                .Any(f => File.Exists(Path.Combine(Environment.GetFolderPath(f), "Google", "Chrome", "Application", "chrome.exe")));
            channel = chromeInstalled ? "chrome" : "msedge";
        }

        var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true, Channel = channel == "chromium" ? null : channel });
        var name = channel switch { "chrome" => "Chrome", "msedge" => "Edge", _ => "Chromium" };
        return (browser, name + " " + browser.Version + " (headless)");
    }

    private static async Task<WeatherLoad> LoadAsync(IBrowser browser, string url)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync(Probe);
        var responses = new List<IResponse>();
        page.Response += (_, r) =>
        {
            lock (responses)
            {
                responses.Add(r);
            }
        };

        var document = await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.Load });
        try
        {
            await page.WaitForFunctionAsync("() => window.__bench.interactive !== undefined", null, new() { Timeout = 30_000, PollingInterval = 5 });
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("no working click: " + await page.EvaluateAsync<string>("() => JSON.stringify(window.__bench)") +
                " " + await page.EvaluateAsync<string>("() => document.querySelector('.cta')?.outerHTML ?? 'no .cta'"));
            throw;
        }
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var load = JsonSerializer.Deserialize(await page.EvaluateAsync<string>(Timings), WeatherJson.Default.WeatherLoad)!;
        var html = await document!.TextAsync();
        var state = StatePattern().Match(html);
        load.HtmlRaw = Encoding.UTF8.GetByteCount(html);
        load.HtmlBrotli = Brotli(Encoding.UTF8.GetBytes(html));
        load.StateRaw = state.Success ? Encoding.UTF8.GetByteCount(state.Groups[1].Value) : 0;
        load.Hydrated = html.Contains("data-nwui-hydrate", StringComparison.Ordinal);

        List<IResponse> all;
        lock (responses)
        {
            all = [.. responses];
        }

        foreach (var response in all)
        {
            // blob: and data: URLs are not network requests (the runtime instantiates the adapter from a blob).
            if (!response.Url.StartsWith("http", StringComparison.Ordinal))
            {
                continue;
            }

            var body = await response.BodyAsync();
            var sizes = await response.Request.SizesAsync();
            var path = new Uri(response.Url).PathAndQuery;
            var request = new WeatherRequest
            {
                Path = path,
                Status = response.Status,
                Encoding = response.Headers.TryGetValue("content-encoding", out var e) ? e : "",
                Raw = body.Length,
                Brotli = Brotli(body),
                Transferred = sizes.ResponseBodySize + sizes.ResponseHeadersSize,
            };
            (path.Contains("/api/", StringComparison.Ordinal) ? load.InteractionRequests : load.Requests).Add(request);
        }

        load.Requests.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        load.TotalRaw = load.Requests.Sum(r => r.Raw);
        load.TotalBrotli = load.Requests.Sum(r => r.Brotli);
        load.TotalTransferred = load.Requests.Sum(r => r.Transferred);
        return load;
    }

    private static List<WeatherFile> ClientFiles(string client) =>
        Directory.EnumerateFiles(client, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".br", StringComparison.Ordinal) && !f.EndsWith(".gz", StringComparison.Ordinal))
            .Select(f =>
            {
                var bytes = File.ReadAllBytes(f);
                return new WeatherFile { Path = Path.GetRelativePath(client, f).Replace('\\', '/'), Raw = bytes.Length, Brotli = Brotli(bytes) };
            })
            .OrderByDescending(f => f.Brotli)
            .ToList();

    /// <summary>Brotli quality 11, window 22: the setting of tools/size-report (Node's default window).</summary>
    public static long Brotli(byte[] bytes)
    {
        using var encoder = new BrotliEncoder(11, 22);
        var output = new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length)];
        encoder.Compress(bytes, output, out _, out var written, isFinalBlock: true);
        return written;
    }

    private static async Task Exec(string file, string[] arguments, string directory, Dictionary<string, string>? environment = null)
    {
        Console.Error.WriteLine("> " + file + " " + string.Join(' ', arguments));
        var info = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in environment ?? [])
        {
            info.Environment[key] = value;
        }

        Directory.CreateDirectory(directory);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine(await stdout);
            Console.Error.WriteLine(await stderr);
            throw new InvalidOperationException($"'{file} {string.Join(' ', arguments)}' failed ({process.ExitCode}).");
        }
    }

    private static string FindRepo()
    {
        for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Run SsrBench weather from inside the NetWasm.UI checkout.");
    }

    [GeneratedRegex("<script type=\"application/json\" id=\"nwui-state\">(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex StatePattern();

    private static string Markdown(WeatherReport report)
    {
        static string Range(IEnumerable<double?> values, string format)
        {
            var v = values.Where(x => x is not null).Select(x => x!.Value).Order().ToList();
            if (v.Count == 0)
            {
                return "–";
            }

            var median = v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
            var text = median.ToString(format, CultureInfo.InvariantCulture);
            return v[0] == v[^1] ? text : text + " (" + v[0].ToString(format, CultureInfo.InvariantCulture) + "–" + v[^1].ToString(format, CultureInfo.InvariantCulture) + ")";
        }

        var sb = new StringBuilder();
        var loadsText = report.Loads.Count > 0 ? $", {report.Loads.Count} loads of {report.Url} with an empty cache (median, range)." : ".";
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"Revision `{report.Revision}`{(report.Dirty ? " (with uncommitted changes)" : "")}, {report.Variant} variant, {report.Date}, {report.Browser}{loadsText}");
        sb.AppendLine();
        sb.AppendLine("| Client file | Raw | Brotli 11 |");
        sb.AppendLine("|---|---:|---:|");
        foreach (var f in report.ClientFiles)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {f.Path} | {f.Raw} | {f.Brotli} |");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"| **.wasm** | {report.ClientWasmRaw} | {report.ClientWasmBrotli} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| **.wasm + .mjs + .js** | {report.ClientCodeRaw} | {report.ClientCodeBrotli} |");
        sb.AppendLine();
        if (report.Checks is { } checks)
        {
            sb.AppendLine("| Check | Result | Detail |");
            sb.AppendLine("|---|---|---|");
            foreach (var c in checks)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {c.Name} | {(c.Passed ? "pass" : "**FAIL**")} | {c.Detail} |");
            }

            sb.AppendLine();
        }

        if (report.Throughput is { } throughput)
        {
            sb.AppendLine("| GET /weather, concurrency | Requests/s | Latency p50 / p95 ms | Server alloc KB / request | Errors |");
            sb.AppendLine("|---:|---:|---|---:|---:|");
            foreach (var t in throughput)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {t.Concurrency} | {t.RequestsPerSecond} | {t.LatencyP50Ms} / {t.LatencyP95Ms} | {t.AllocKBPerRequest} | {t.Errors} |");
            }

            sb.AppendLine();
        }

        if (report.Loads.Count == 0)
        {
            return sb.ToString();
        }

        var first = report.Loads[0];
        sb.AppendLine("| Request (first measured load) | Status | Encoding | Raw | Brotli 11 | Transferred |");
        sb.AppendLine("|---|---:|---|---:|---:|---:|");
        foreach (var r in first.Requests.Concat(first.InteractionRequests))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {r.Path} | {r.Status} | {(r.Encoding.Length == 0 ? "–" : r.Encoding)} | {r.Raw} | {r.Brotli} | {r.Transferred} |");
        }

        sb.AppendLine();
        var l = report.Loads;
        sb.AppendLine("| Per load | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Requests until the first interaction | {Range(l.Select(x => (double?)x.Requests.Count), "0")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| HTML raw / Brotli bytes | {Range(l.Select(x => (double?)x.HtmlRaw), "0")} / {Range(l.Select(x => (double?)x.HtmlBrotli), "0")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Transfer state bytes (inside the HTML) | {Range(l.Select(x => (double?)x.StateRaw), "0")} |");
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"| Total raw / Brotli / transferred bytes | {Range(l.Select(x => (double?)x.TotalRaw), "0")} / {Range(l.Select(x => (double?)x.TotalBrotli), "0")} / {Range(l.Select(x => (double?)x.TotalTransferred), "0")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| API fetches before the first interaction | {Range(l.Select(x => (double?)x.ApiFetchesBeforeInteraction), "0")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| TTFB ms | {Range(l.Select(x => x.TtfbMs), "0.#")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| First contentful paint ms | {Range(l.Select(x => x.FirstContentfulPaintMs), "0.#")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| DOMContentLoaded / load ms | {Range(l.Select(x => x.DomContentLoadedMs), "0.#")} / {Range(l.Select(x => x.LoadMs), "0.#")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Hydrated (app.start returned) ms | {Range(l.Select(x => x.HydratedMs), "0.#")} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| First working Refresh click ms | {Range(l.Select(x => x.FirstInteractionMs), "0.#")} |");
        return sb.ToString();
    }
}

public sealed class WeatherReport
{
    public string Tool { get; set; } = "SsrBench weather";
    public string Revision { get; set; } = "";
    public bool Dirty { get; set; }
    public string Date { get; set; } = "";
    public EnvironmentInfo Environment { get; set; } = new();
    public string Browser { get; set; } = "";
    public string Variant { get; set; } = "manual";
    public string Command { get; set; } = "";
    public string Url { get; set; } = "";
    public long ClientWasmRaw { get; set; }
    public long ClientWasmBrotli { get; set; }
    public long ClientCodeRaw { get; set; }
    public long ClientCodeBrotli { get; set; }
    public List<WeatherFile> ClientFiles { get; set; } = [];
    public List<WeatherLoad> Loads { get; set; } = [];
    public List<WeatherCheck>? Checks { get; set; }
    public List<WeatherThroughput>? Throughput { get; set; }
}

public sealed class WeatherFile
{
    public string Path { get; set; } = "";
    public long Raw { get; set; }
    public long Brotli { get; set; }
}

public sealed class WeatherLoad
{
    public double? TtfbMs { get; set; }
    public double? DomContentLoadedMs { get; set; }
    public double? LoadMs { get; set; }
    public double? FirstContentfulPaintMs { get; set; }
    public double? HydratedMs { get; set; }
    public double? FirstInteractionMs { get; set; }
    public int Clicks { get; set; }
    public int ApiFetchesBeforeInteraction { get; set; }
    public int Rows { get; set; }
    public string? Error { get; set; }
    public bool Hydrated { get; set; }
    public long HtmlRaw { get; set; }
    public long HtmlBrotli { get; set; }
    public long StateRaw { get; set; }
    public long TotalRaw { get; set; }
    public long TotalBrotli { get; set; }
    public long TotalTransferred { get; set; }
    public List<WeatherRequest> Requests { get; set; } = [];
    public List<WeatherRequest> InteractionRequests { get; set; } = [];
}

public sealed class WeatherRequest
{
    public string Path { get; set; } = "";
    public int Status { get; set; }
    public string Encoding { get; set; } = "";
    public long Raw { get; set; }
    public long Brotli { get; set; }
    public long Transferred { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WeatherReport))]
internal sealed partial class WeatherJson : JsonSerializerContext;
