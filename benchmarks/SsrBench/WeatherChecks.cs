using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Playwright;

namespace SsrBench;

/// <summary>
/// <c>SsrBench weather --variant fullstack --checks 1</c>: end-to-end checks of the published fullstack template, at
/// <c>/</c> and under a base path (<c>--PathBase /weather-app</c>). The check build adds one hook to the generated
/// WeatherStore (<see cref="UseCheckHooks"/>): it waits <c>SSRBENCH_WEATHER_DELAY_MS</c> before each read, so a server
/// started with it renders partially (the 2 s render timeout passes) and falls back to the shell (no permit within the
/// 1 s queue timeout). The app's admission limits and timeouts stay the template's defaults.
/// <c>--throughput 1</c> (any variant) measures requests/s and server allocations per request of <c>GET /weather</c>.
/// </summary>
internal static partial class Weather
{
    private const string DelayVariable = "SSRBENCH_WEATHER_DELAY_MS";
    private const string ReadsVariable = "Logging__LogLevel__WeatherRef.Server.WeatherStore";
    private const int SlowReadMs = 4000;

    private static Task UseCheckHooks(string app) =>
        EditAsync(app, "WeatherRef.Server/WeatherStore.cs", [(
            "        Reading(logger, DataFile);\n",
            "        Reading(logger, DataFile);\n" +
            "        if (int.TryParse(Environment.GetEnvironmentVariable(\"" + DelayVariable + "\"), out var delay))\n" +
            "        {\n" +
            "            await Task.Delay(delay, ct);\n" +
            "        }\n\n")]);

    private static async Task<List<WeatherCheck>> CheckAsync(string output, IBrowser browser)
    {
        var checks = new List<WeatherCheck>();
        var log = new Dictionary<string, string> { [ReadsVariable] = "Debug" };
        await using (var server = await WeatherServer.StartAsync(output, null, log))
        {
            await PageChecksAsync(checks, server, server.Address, browser, "");
            checks.Add(await ConcurrentUsersAsync(server, 128));
        }

        await using (var server = await WeatherServer.StartAsync(output, "/weather-app", log))
        {
            await PageChecksAsync(checks, server, server.Address + "weather-app/", browser, " (base path /weather-app)");
        }

        await using (var server = await WeatherServer.StartAsync(output, null, new(log) { [DelayVariable] = SlowReadMs.ToString(CultureInfo.InvariantCulture) }))
        {
            checks.Add(await PartialRenderAsync(server, browser));
            checks.Add(await QueueFallbackAsync(server, browser));
        }

        foreach (var check in checks)
        {
            Console.Error.WriteLine($"{(check.Passed ? "PASS" : "FAIL")} {check.Name}: {check.Detail}");
        }

        return checks;
    }

    private static async Task PageChecksAsync(List<WeatherCheck> checks, WeatherServer server, string root, IBrowser browser, string suffix)
    {
        using var http = new HttpClient();

        // Direct SSR: the page has the rows and its transfer state, read once from the store.
        var reads = server.Reads;
        using (var response = await http.GetAsync(root + "weather"))
        {
            var html = await response.Content.ReadAsStringAsync();
            var read = await server.ReadsSinceAsync(reads, 1);
            var cache = response.Headers.CacheControl?.ToString() ?? "";
            var baseHref = suffix.Length == 0 ? "<base href=\"/\"" : "<base href=\"/weather-app/\"";
            checks.Add(new WeatherCheck(
                "Direct SSR: five rows, transfer state, one local read" + suffix,
                response.StatusCode == HttpStatusCode.OK && Rows(html) == 5 && html.Contains("weather.forecast.v1", StringComparison.Ordinal)
                    && html.Contains(baseHref, StringComparison.Ordinal) && read == 1 && cache.Contains("private", StringComparison.Ordinal),
                $"status {(int)response.StatusCode}, {Rows(html)} rows, {read} local read(s), Cache-Control '{cache}', base {(html.Contains(baseHref, StringComparison.Ordinal) ? "ok" : "missing")}"));
        }

        // Without JavaScript the forecast is visible.
        await using (var context = await browser.NewContextAsync(new() { JavaScriptEnabled = false }))
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync(root + "weather");
            var rows = await page.Locator("#forecast tbody tr").CountAsync();
            var text = await page.Locator("#forecast tbody").InnerTextAsync();
            checks.Add(new WeatherCheck("No JavaScript: the forecast is visible" + suffix, rows == 5 && text.Length > 0, $"{rows} rows"));
        }

        // Delayed Wasm: keep the server's nodes, then prove those exact nodes are the hydrated, working app.
        await using (var context = await browser.NewContextAsync())
        {
            var page = await context.NewPageAsync();
            var requests = Watch(page);
            await context.RouteAsync("**/*.wasm", async route =>
            {
                await Task.Delay(1500);
                await route.ContinueAsync();
            });
            reads = server.Reads;
            await page.GotoAsync(root + "weather", new() { WaitUntil = WaitUntilState.Commit });
            await page.WaitForFunctionAsync("() => document.querySelectorAll('#forecast tbody tr').length === 5");
            var before = await page.EvaluateAsync<string>("""
                () => {
                  const app = document.querySelector('#app');
                  window.__saved = { app, root: app.firstElementChild, rows: [...document.querySelectorAll('#forecast tbody tr')], button: document.querySelector('.cta button') };
                  return document.documentElement.dataset.ready ? 'ready' : 'waiting';
                }
                """);
            await page.WaitForFunctionAsync("() => document.documentElement.dataset.ready === 'true'", null, new() { Timeout = 30_000 });
            var same = await page.EvaluateAsync<bool>("""
                () => {
                  const s = window.__saved, app = document.querySelector('#app'), rows = [...document.querySelectorAll('#forecast tbody tr')];
                  return s.app === app && s.root === app.firstElementChild && s.root.isConnected && s.button === document.querySelector('.cta button')
                    && s.button.isConnected && rows.length === s.rows.length && rows.every((r, i) => r === s.rows[i]);
                }
                """);
            var apiOnHydration = requests.Api;
            await page.RunAndWaitForResponseAsync(
                () => page.EvaluateAsync("() => window.__saved.button.click()"),
                r => r.Url.Contains("/api/weatherforecast", StringComparison.Ordinal) && r.Request.Method == "GET");
            await page.WaitForFunctionAsync("() => !document.querySelector('.cta button').disabled && document.querySelectorAll('#forecast tbody tr').length === 5");
            var read = await server.ReadsSinceAsync(reads, 2);
            var apiPath = requests.ApiUrls.FirstOrDefault() is { } u ? new Uri(u).AbsolutePath : "";
            var expectedApi = (suffix.Length == 0 ? "" : "/weather-app") + "/api/weatherforecast";
            checks.Add(new WeatherCheck(
                "Delayed Wasm: the server's root, rows and button are the hydrated app" + suffix,
                before == "waiting" && same,
                $"saved before hydration ({before}), same nodes after: {same}"));
            checks.Add(new WeatherCheck(
                "Requests: 0 API calls on hydration, 1 GET on Refresh, 1 document" + suffix,
                apiOnHydration == 0 && requests.Api == 1 && requests.Documents == 1 && read == 2 && apiPath == expectedApi,
                $"{apiOnHydration} on hydration, {requests.Api} after Refresh ({apiPath}), {requests.Documents} document(s), {read} local reads (page + Refresh)"));
        }

        // An uncached client-side visit is one GET and no document; back and forward stay in the page.
        await using (var context = await browser.NewContextAsync())
        {
            var page = await context.NewPageAsync();
            var requests = Watch(page);
            await page.GotoAsync(root);
            await page.WaitForFunctionAsync("() => document.documentElement.dataset.ready === 'true'", null, new() { Timeout = 30_000 });
            var homeApi = requests.Api;
            await page.Locator("a[href$='/weather']").First.ClickAsync();
            await page.WaitForFunctionAsync("() => document.querySelectorAll('#forecast tbody tr').length === 5");
            var visitApi = requests.Api - homeApi;
            var visitUrl = page.Url;
            await page.GoBackAsync(new() { WaitUntil = WaitUntilState.Commit });
            await page.WaitForFunctionAsync("() => !document.querySelector('#forecast') && !!document.querySelector(\"a[href$='/weather']\")");
            var backUrl = page.Url;
            await page.GoForwardAsync(new() { WaitUntil = WaitUntilState.Commit });
            await page.WaitForFunctionAsync("() => document.querySelectorAll('#forecast tbody tr').length === 5");
            var forwardApi = requests.Api - homeApi - visitApi;
            checks.Add(new WeatherCheck(
                "Client visit: 1 GET, no document request" + suffix,
                homeApi == 0 && visitApi == 1 && requests.Documents == 1 && visitUrl == root + "weather",
                $"{visitApi} GET(s) on the visit to {new Uri(visitUrl).AbsolutePath}, {requests.Documents} document(s)"));
            checks.Add(new WeatherCheck(
                "History: back and forward without a document request" + suffix,
                backUrl == root && page.Url == root + "weather" && requests.Documents == 1,
                $"back to {new Uri(backUrl).AbsolutePath}, forward to {new Uri(page.Url).AbsolutePath}, {requests.Documents} document(s), {forwardApi} GET(s) on forward (inactive queries are not cached)"));
        }
    }

    private static async Task<WeatherCheck> ConcurrentUsersAsync(WeatherServer server, int users)
    {
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = users });
        var reads = server.Reads;
        var pages = await Task.WhenAll(Enumerable.Range(0, users).Select(async _ =>
        {
            using var response = await http.GetAsync(server.Address + "weather");
            return (response.StatusCode, Html: await response.Content.ReadAsStringAsync());
        }));
        var read = await server.ReadsSinceAsync(reads, users);
        var full = pages.Count(p => p.StatusCode == HttpStatusCode.OK && Rows(p.Html) == 5 && p.Html.Contains("weather.forecast.v1", StringComparison.Ordinal));
        return new WeatherCheck($"Concurrent users: {users} at once, each rendered with its own read",
            full == users && read == users, $"{full} full pages, {read} local reads");
    }

    private static async Task<WeatherCheck> PartialRenderAsync(WeatherServer server, IBrowser browser)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var requests = Watch(page);
        var document = await page.GotoAsync(server.Address + "weather", new() { WaitUntil = WaitUntilState.Commit });
        var html = await document!.TextAsync();
        await page.WaitForFunctionAsync("() => document.querySelectorAll('#forecast tbody tr').length === 5", null, new() { Timeout = 30_000 });
        var kind = Kind(html);
        return new WeatherCheck($"Partial render: a {SlowReadMs} ms read passes the 2 s render timeout",
            kind == "partial" && requests.Api == 1 && requests.Documents == 1,
            $"the page was {kind}; the browser loaded the forecast with {requests.Api} GET(s)");
    }

    private static async Task<WeatherCheck> QueueFallbackAsync(WeatherServer server, IBrowser browser)
    {
        // 64 slow renders take every permit; the next page waits 1 s in the queue and gets the shell.
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 64 });
        var reads = server.Reads;
        var flood = Enumerable.Range(0, 64).Select(_ => http.GetStringAsync(server.Address + "weather")).ToList();
        await server.ReadsSinceAsync(reads, 64);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var requests = Watch(page);
        var document = await page.GotoAsync(server.Address + "weather", new() { WaitUntil = WaitUntilState.Commit });
        var html = await document!.TextAsync();
        await page.WaitForFunctionAsync("() => document.querySelectorAll('#forecast tbody tr').length === 5", null, new() { Timeout = 30_000 });
        var others = (await Task.WhenAll(flood)).Select(Kind).GroupBy(k => k).Select(g => $"{g.Count()} {g.Key}");
        var kind = Kind(html);
        return new WeatherCheck("Queue fallback: no permit within the queue timeout gives the shell",
            kind == "shell" && requests.Api == 1 && requests.Documents == 1,
            $"the page was {kind} ({string.Join(", ", others)} while it waited); the browser rendered it with {requests.Api} GET(s)");
    }

    private static string Kind(string html) =>
        Rows(html) > 0 ? "full" : html.Contains("id=\"loading\"", StringComparison.Ordinal) ? "partial" : "shell";

    private static int Rows(string html)
    {
        var start = html.IndexOf("<tbody", StringComparison.Ordinal);
        var end = start < 0 ? -1 : html.IndexOf("</tbody>", start, StringComparison.Ordinal);
        if (end < 0)
        {
            return 0;
        }

        var rows = 0;
        for (var at = html.IndexOf("<tr", start, StringComparison.Ordinal); at >= 0 && at < end; at = html.IndexOf("<tr", at + 3, StringComparison.Ordinal))
        {
            rows++;
        }

        return rows;
    }

    private static RequestCounter Watch(IPage page)
    {
        var counter = new RequestCounter();
        page.Request += (_, request) => counter.Add(request);
        return counter;
    }

    /// <summary>
    /// Closed-loop <c>GET /weather</c> at each concurrency (warm-up, then a measured window) without response
    /// compression. Allocations are the server process's (<c>GC.GetTotalAllocatedBytes</c>, read through
    /// <see cref="global::StartupHook"/>), so they include Kestrel; the client runs in this process.
    /// </summary>
    private static async Task<List<WeatherThroughput>> ThroughputAsync(string output, int[] concurrencies, double warmup, double duration)
    {
        var results = new List<WeatherThroughput>();
        var hook = new Dictionary<string, string>
        {
            ["DOTNET_STARTUP_HOOKS"] = typeof(Weather).Assembly.Location,
            [StartupHook.Variable] = "1",
        };
        await using var server = await WeatherServer.StartAsync(output, null, hook);
        foreach (var concurrency in concurrencies)
        {
            using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = concurrency, PooledConnectionLifetime = Timeout.InfiniteTimeSpan });
            var url = server.Address + "weather";
            await LoopAsync(http, url, concurrency, TimeSpan.FromSeconds(warmup));
            var allocated = await server.AllocatedAsync();
            var watch = Stopwatch.StartNew();
            var (latencies, errors) = await LoopAsync(http, url, concurrency, TimeSpan.FromSeconds(duration));
            var elapsed = watch.Elapsed.TotalSeconds;
            allocated = await server.AllocatedAsync() - allocated;
            latencies.Sort();
            var result = new WeatherThroughput
            {
                Concurrency = concurrency,
                Requests = latencies.Count,
                Errors = errors,
                RequestsPerSecond = Math.Round(latencies.Count / elapsed, 1),
                LatencyP50Ms = Math.Round(Percentile(latencies, 0.5), 2),
                LatencyP95Ms = Math.Round(Percentile(latencies, 0.95), 2),
                AllocKBPerRequest = latencies.Count == 0 ? 0 : Math.Round(allocated / 1024.0 / (latencies.Count + errors), 1),
            };
            results.Add(result);
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"throughput x{concurrency}: {result.RequestsPerSecond} req/s, p50 {result.LatencyP50Ms} ms, p95 {result.LatencyP95Ms} ms, {result.AllocKBPerRequest} KB/request, {errors} errors"));
        }

        return results;
    }

    private static async Task<(List<double> Latencies, int Errors)> LoopAsync(HttpClient http, string url, int concurrency, TimeSpan duration)
    {
        var end = Stopwatch.GetTimestamp() + (long)(duration.TotalSeconds * Stopwatch.Frequency);
        var errors = 0;
        var all = await Task.WhenAll(Enumerable.Range(0, concurrency).Select(async _ =>
        {
            var latencies = new List<double>();
            while (Stopwatch.GetTimestamp() < end)
            {
                var start = Stopwatch.GetTimestamp();
                using var response = await http.GetAsync(url);
                var html = await response.Content.ReadAsStringAsync();
                if (response.StatusCode == HttpStatusCode.OK && html.Contains("id=\"forecast\"", StringComparison.Ordinal))
                {
                    latencies.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
                else
                {
                    Interlocked.Increment(ref errors);
                }
            }

            return latencies;
        }));
        return ([.. all.SelectMany(l => l)], errors);
    }

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

    private sealed class RequestCounter
    {
        private readonly List<string> api = [];
        private int documents;

        public int Documents => Volatile.Read(ref documents);

        public int Api
        {
            get
            {
                lock (api)
                {
                    return api.Count;
                }
            }
        }

        public List<string> ApiUrls
        {
            get
            {
                lock (api)
                {
                    return [.. api];
                }
            }
        }

        public void Add(IRequest request)
        {
            if (request.ResourceType == "document")
            {
                Interlocked.Increment(ref documents);
            }
            else if (request.Url.Contains("/api/weatherforecast", StringComparison.Ordinal))
            {
                lock (api)
                {
                    api.Add(request.Url);
                }
            }
        }
    }
}

/// <summary>The published WeatherRef.Server in its own process, with its log read for listening, store reads and allocations.</summary>
internal sealed class WeatherServer : IAsyncDisposable
{
    private readonly Process process;
    private readonly TaskCompletionSource<string> listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task pump;
    private TaskCompletionSource<long>? allocated;
    private int reads;

    private WeatherServer(Process process)
    {
        this.process = process;
        pump = Task.Run(PumpAsync);
    }

    /// <summary>The server's root URL, ending in '/'.</summary>
    public string Address { get; private set; } = "";

    /// <summary>"Reading the forecast" lines so far (the fullstack WeatherStore at Debug level).</summary>
    public int Reads => Volatile.Read(ref reads);

    public static async Task<WeatherServer> StartAsync(string output, string? pathBase, Dictionary<string, string>? environment)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = output,
        };
        info.ArgumentList.Add(Path.Combine(output, "WeatherRef.Server.dll"));
        info.ArgumentList.Add("--urls");
        info.ArgumentList.Add("http://127.0.0.1:0");
        if (pathBase is not null)
        {
            info.ArgumentList.Add("--PathBase");
            info.ArgumentList.Add(pathBase);
        }

        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        foreach (var (key, value) in environment ?? [])
        {
            info.Environment[key] = value;
        }

        var server = new WeatherServer(Process.Start(info)!);
        try
        {
            server.Address = await server.listening.Task.WaitAsync(TimeSpan.FromMinutes(1));
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    /// <summary>Store reads since <paramref name="start"/>, once <paramref name="expected"/> arrived (or 5 s passed) and the log settled.</summary>
    public async Task<int> ReadsSinceAsync(int start, int expected)
    {
        var deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while (Reads - start < expected && Stopwatch.GetTimestamp() < deadline)
        {
            await Task.Delay(10);
        }

        await Task.Delay(250);
        return Reads - start;
    }

    /// <summary>The server process's allocated bytes so far (needs <see cref="global::StartupHook"/>).</summary>
    public async Task<long> AllocatedAsync()
    {
        var answer = allocated = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        await process.StandardInput.WriteLineAsync("alloc");
        await process.StandardInput.FlushAsync();
        return await answer.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private async Task PumpAsync()
    {
        const string Listening = "Now listening on: ";
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.StartsWith(StartupHook.Prefix, StringComparison.Ordinal))
            {
                allocated?.TrySetResult(long.Parse(line.AsSpan(StartupHook.Prefix.Length), CultureInfo.InvariantCulture));
            }
            else if (line.Contains("Reading the forecast", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref reads);
            }
            else if (line.IndexOf(Listening, StringComparison.Ordinal) is var at and >= 0)
            {
                listening.TrySetResult(line[(at + Listening.Length)..].Trim().TrimEnd('/') + "/");
            }
        }

        listening.TrySetException(new InvalidOperationException("The Weather server exited without listening."));
        allocated?.TrySetException(new InvalidOperationException("The Weather server exited."));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }

        await pump;
        process.Dispose();
    }
}

public sealed record WeatherCheck(string Name, bool Passed, string Detail);

public sealed class WeatherThroughput
{
    public int Concurrency { get; set; }
    public int Requests { get; set; }
    public int Errors { get; set; }
    public double RequestsPerSecond { get; set; }
    public double LatencyP50Ms { get; set; }
    public double LatencyP95Ms { get; set; }
    public double AllocKBPerRequest { get; set; }
}
