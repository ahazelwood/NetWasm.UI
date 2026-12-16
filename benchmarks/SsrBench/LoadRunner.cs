using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using NetWasm.UI;
using NetWasm.UI.Server;

namespace SsrBench;

/// <summary>What one cell runs: a page, how many requests at once and for how long.</summary>
public sealed class LoadSettings
{
    public string Mode { get; set; } = "direct";
    public string Workload { get; set; } = "sync";
    public int Concurrency { get; set; } = 1;
    public double WarmupSeconds { get; set; } = 2;
    public double DurationSeconds { get; set; } = 5;

    /// <summary>The delay of every load in <c>io</c> and <c>nested</c>, and of fast requests in <c>mixed</c>.</summary>
    public double IoMs { get; set; } = 5;

    /// <summary>The delay of the slow request in <c>mixed</c>.</summary>
    public double SlowMs { get; set; } = 100;

    /// <summary>In <c>mixed</c>, one request in this many is slow.</summary>
    public int SlowEvery { get; set; } = 8;

    public int Rows { get; set; } = 1000;

    public double DelayFor(long n) => Workload switch
    {
        "io" or "nested" => IoMs,
        "mixed" => n % SlowEvery == 0 ? SlowMs : IoMs,
        _ => 0,
    };
}

/// <summary>
/// Closed-loop load: <see cref="LoadSettings.Concurrency"/> workers each send a request, wait for it and send the
/// next. A request counts if it completes inside the measured window (after warm-up); process counters are read at
/// the window's start and end.
/// </summary>
internal static class LoadRunner
{
    private static readonly Func<Component> Root = Workloads.Root;

    public static async Task<RunMetrics> DirectAsync(LoadSettings settings)
    {
        var samples = new Samples();
        long counter = 0;
        var clock = Window.Start(settings);
        var snapshots = clock.SnapshotsAsync(() => Task.FromResult(ProcessSnapshot.Take()));
        var workers = new Task[settings.Concurrency];
        for (var w = 0; w < workers.Length; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                while (!clock.Over)
                {
                    var n = Interlocked.Increment(ref counter);
                    var request = new BenchRequest(Classify.UserId(n), settings.Workload) { DelayMs = settings.DelayFor(n), Rows = settings.Rows };
                    var begin = Stopwatch.GetTimestamp();
                    Outcome outcome;
                    try
                    {
                        var result = await ServerRenderer.RenderAsync(Root, new ServerRenderOptions
                        {
                            Path = "/" + settings.Workload,
                            Services = new Services().Add(request),
                        });
                        outcome = Classify.Render(request.User, settings.Workload, result.Rendered, result.TimedOut, result.Html, result.State);
                    }
                    catch (OperationCanceledException)
                    {
                        outcome = Outcome.Abort;
                    }
                    catch (Exception)
                    {
                        outcome = Outcome.Error;
                    }

                    var end = Stopwatch.GetTimestamp();
                    if (clock.Counts(end))
                    {
                        samples.Add(outcome, Stopwatch.GetElapsedTime(begin, end).TotalMilliseconds, double.NaN, request.QueueMs);
                    }
                }
            });
        }

        await Task.WhenAll(workers);
        var (start, stop) = await snapshots;
        return samples.ToMetrics(settings.DurationSeconds, start, stop, await ProcessSnapshot.TakeIdleAsync());
    }

    public static HttpClient Client(int connections) => new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = connections,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
    })
    { Timeout = TimeSpan.FromMinutes(2) };

    public static string Url(Uri server, LoadSettings settings, string user, double delayMs, string extra = "") =>
        server + settings.Workload + "?user=" + user + "&io=" + delayMs.ToString(CultureInfo.InvariantCulture) +
        "&rows=" + settings.Rows.ToString(CultureInfo.InvariantCulture) + extra;

    public static async Task<RunMetrics> HttpAsync(Uri server, LoadSettings settings)
    {
        using var client = Client(settings.Concurrency);
        var samples = new Samples();
        long counter = 0;
        var clock = Window.Start(settings);
        var snapshots = clock.SnapshotsAsync(() => StatsAsync(client, server));
        var workers = new Task[settings.Concurrency];
        for (var w = 0; w < workers.Length; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                while (!clock.Over)
                {
                    var n = Interlocked.Increment(ref counter);
                    var user = Classify.UserId(n);
                    var begin = Stopwatch.GetTimestamp();
                    var page = await GetAsync(client, Url(server, settings, user, settings.DelayFor(n)), begin, CancellationToken.None);
                    var end = Stopwatch.GetTimestamp();
                    if (clock.Counts(end))
                    {
                        var outcome = page.Status == 0 ? Outcome.Error : Classify.Page(user, settings.Workload, page.Status, page.Body);
                        samples.Add(outcome, Stopwatch.GetElapsedTime(begin, end).TotalMilliseconds, page.TtfbMs, page.QueueMs);
                    }
                }
            });
        }

        await Task.WhenAll(workers);
        var (start, stop) = await snapshots;
        if (stop.Aborts != start.Aborts || stop.Errors != start.Errors)
        {
            Console.Error.WriteLine($"server: {stop.Aborts - start.Aborts} aborts, {stop.Errors - start.Errors} errors in the window");
        }

        return samples.ToMetrics(settings.DurationSeconds, start, stop, await StatsAsync(client, server, "_bench/idle"));
    }

    public static async Task<ProcessSnapshot> StatsAsync(HttpClient client, Uri server, string path = "_bench/stats")
    {
        var json = await client.GetStringAsync(server + path);
        return JsonSerializer.Deserialize(json, BenchJson.Default.ProcessSnapshot)!;
    }

    public readonly record struct Page(int Status, string Body, double TtfbMs, double QueueMs);

    /// <summary>GETs a page: time to the first body byte, the whole body and the server's queue time.</summary>
    public static async Task<Page> GetAsync(HttpClient client, string url, long begin, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                var length = await stream.ReadAsync(buffer, cancellationToken);
                var ttfb = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                using var body = new MemoryStream();
                while (length > 0)
                {
                    body.Write(buffer, 0, length);
                    length = await stream.ReadAsync(buffer, cancellationToken);
                }

                var queue = double.NaN;
                if (response.Headers.TryGetValues("Server-Timing", out var timing))
                {
                    var value = timing.First();
                    var at = value.IndexOf("dur=", StringComparison.Ordinal);
                    if (at >= 0)
                    {
                        queue = double.Parse(value.AsSpan(at + 4), NumberStyles.Float, CultureInfo.InvariantCulture);
                    }
                }

                return new Page((int)response.StatusCode, Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length), ttfb, queue);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (HttpRequestException)
        {
            return new Page(0, "", double.NaN, double.NaN);
        }
    }

    /// <summary>The warm-up and measured window of a cell.</summary>
    private sealed class Window
    {
        private long measureFrom;
        private long measureTo;

        public static Window Start(LoadSettings settings)
        {
            var now = Stopwatch.GetTimestamp();
            var from = now + (long)(settings.WarmupSeconds * Stopwatch.Frequency);
            return new Window { measureFrom = from, measureTo = from + (long)(settings.DurationSeconds * Stopwatch.Frequency) };
        }

        public bool Over => Stopwatch.GetTimestamp() >= measureTo;

        public bool Counts(long completedAt) => completedAt >= measureFrom && completedAt < measureTo;

        public async Task<(ProcessSnapshot Start, ProcessSnapshot Stop)> SnapshotsAsync(Func<Task<ProcessSnapshot>> take)
        {
            await Task.Delay(Until(measureFrom));
            var start = await take();
            await Task.Delay(Until(measureTo));
            var stop = await take();
            return (start, stop);
        }

        private static TimeSpan Until(long timestamp)
        {
            var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), timestamp);
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
    }
}
