using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SsrBench;

// SsrBench: the server-rendering baseline (docs/benchmarks.md#server-rendering).
//   verify                     deterministic gate and outcome checks (CI)
//   run [options]              the timed matrix; one fresh process per cell
//   compare base.json head.json
//   weather [options]          the hosted --ssr Weather reference (bytes, requests, first interaction)
//   cell / serve               used by run
var command = args.Length > 0 ? args[0] : "help";
var options = Options.Parse(args.AsSpan(1).ToArray());
return command switch
{
    "verify" => await Verify.RunAsync(),
    "run" => await Orchestrator.RunAsync(options),
    "cell" => await Orchestrator.CellAsync(options),
    "serve" => await BenchServer.ServeAsync(options),
    "compare" when options.Positional.Count == 2 => Report.Compare(options.Positional[0], options.Positional[1]),
    "report" when options.Positional.Count == 1 => PrintReport(options.Positional[0]),
    "weather" => await Weather.RunAsync(options),
    "pool" => PoolBench.Run(options),
    "help" or "--help" or "-h" => Help(0),
    _ => Help(2),
};

static int Help(int exitCode)
{
    Console.WriteLine("""
        usage: SsrBench <command> [options]

          verify                                 deterministic gate and outcome checks (run in CI)
          run [--modes direct,http] [--workloads sync,list,form,io,nested,mixed] [--concurrency 1,8,64]
              [--repeats 3] [--warmup 2] [--duration 5] [--io 5] [--slow 100] [--slow-every 8] [--rows 1000]
              [--permits N] [--queue-limit N]    the endpoint's admission limits (default: NetWasmUIOptions')
              [--out file.json]                  the timed matrix, one fresh process per cell
          compare <base.json> <head.json>        change per cell, flagged above the noise threshold
          report <file.json>                     the Markdown tables of a saved run
          weather [--loads 5] [--out file.json]  the hosted --ssr Weather reference
                  [--work dir] [--feed dir] [--no-build 1] [--channel chrome|msedge|chromium]
                  [--variant manual|functions|functions-msgpack|functions-stream|queries|fullstack]
                                                 functions, functions-msgpack, queries: the --ssr app migrated;
                                                 functions-stream: functions plus one streaming query; fullstack: --fullstack --ssr
                  [--publish-only 1]             publish and check the client (no server code), no browser
                  [--checks 1]                   fullstack only: end-to-end hydration, request and fallback checks
                  [--throughput 1] [--concurrency 1,8,64] [--warmup 2] [--duration 5]
                                                 GET /weather req/s and server allocations per request
          pool [--items renderstate,object] [--designs linear8,linear64,linear256,queue64,stack64]
               [--repeats 3] [--warmup 0.5] [--duration 2]
                                                 render-state pool Rent + Return, ns per pair at 1, 8, 64 threads
        """);
    return exitCode;
}

static int PrintReport(string path)
{
    Console.Write(Report.Markdown(Report.Load(path)));
    return 0;
}

internal sealed class Options
{
    private readonly Dictionary<string, string> named = [];

    public List<string> Positional { get; } = [];

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                options.named[args[i][2..]] = args[++i];
            }
            else
            {
                options.Positional.Add(args[i]);
            }
        }

        return options;
    }

    public string? this[string name] => named.TryGetValue(name, out var v) ? v : null;

    public string String(string name, string fallback) => this[name] ?? fallback;

    public double Number(string name, double fallback) =>
        this[name] is { } v ? double.Parse(v, CultureInfo.InvariantCulture) : fallback;

    public string[] List(string name, string fallback) => String(name, fallback).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The endpoint's admission limits from <c>--permits</c> and <c>--queue-limit</c>; the defaults otherwise.</summary>
    public NetWasm.UI.AspNetCore.NetWasmUIOptions Admission()
    {
        var admission = new NetWasm.UI.AspNetCore.NetWasmUIOptions();
        admission.PermitLimit = (int)Number("permits", admission.PermitLimit);
        admission.QueueLimit = (int)Number("queue-limit", admission.QueueLimit);
        return admission;
    }

    /// <summary>The arguments that pass <see cref="Admission"/> on to <c>serve</c>.</summary>
    public string[] AdmissionArguments()
    {
        var admission = Admission();
        return ["--permits", admission.PermitLimit.ToString(CultureInfo.InvariantCulture), "--queue-limit", admission.QueueLimit.ToString(CultureInfo.InvariantCulture)];
    }

    public LoadSettings Load() => new()
    {
        Mode = String("mode", "direct"),
        Workload = String("workload", "sync"),
        Concurrency = (int)Number("concurrency", 1),
        WarmupSeconds = Number("warmup", 2),
        DurationSeconds = Number("duration", 5),
        IoMs = Number("io", 5),
        SlowMs = Number("slow", 100),
        SlowEvery = (int)Number("slow-every", 8),
        Rows = (int)Number("rows", 1000),
    };
}

internal static class Orchestrator
{
    private const string ResultMarker = "SSRBENCH_RESULT ";
    private const string ListeningMarker = "SSRBENCH_LISTENING ";

    public static async Task<int> RunAsync(Options options)
    {
        var template = options.Load();
        var modes = options.List("modes", "direct,http");
        var workloads = options.List("workloads", string.Join(',', Workloads.All));
        var concurrency = options.List("concurrency", "1,8,64").Select(c => int.Parse(c, CultureInfo.InvariantCulture)).ToArray();
        var repeats = (int)options.Number("repeats", 3);

        var report = new BaselineReport
        {
            Revision = (await Report.RunAsync("git", "rev-parse HEAD")).Trim(),
            Dirty = (await Report.RunAsync("git", "status --porcelain --untracked-files=no")).Trim().Length > 0,
            Date = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
            Environment = await Report.EnvironmentAsync(),
            Settings = new RunSettings
            {
                Modes = modes,
                Workloads = workloads,
                Concurrency = concurrency,
                Repeats = repeats,
                WarmupSeconds = template.WarmupSeconds,
                DurationSeconds = template.DurationSeconds,
                IoMs = template.IoMs,
                SlowMs = template.SlowMs,
                SlowEvery = template.SlowEvery,
                Rows = template.Rows,
                Admission = Describe(options.Admission()),
            },
        };

        var cells = (from mode in modes from workload in workloads from c in concurrency select (mode, workload, c)).ToList();
        var runs = cells.ToDictionary(c => c, _ => new List<RunMetrics>());
        var total = cells.Count * repeats;
        var done = 0;
        for (var r = 0; r < repeats; r++)
        {
            // Every pass runs each cell once, starting at a different cell, so drift (thermal, background work) is
            // spread over all cells instead of landing on the last ones.
            for (var i = 0; i < cells.Count; i++)
            {
                var cell = cells[(i + r * cells.Count / Math.Max(1, repeats)) % cells.Count];
                var settings = options.Load();
                settings.Mode = cell.mode;
                settings.Workload = cell.workload;
                settings.Concurrency = cell.c;
                var metrics = cell.mode == "http" ? await HttpCellAsync(settings, options.AdmissionArguments()) : await DirectCellAsync(settings);
                runs[cell].Add(metrics);
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"[{++done}/{total}] {cell.mode} {cell.workload} x{cell.c}: {metrics.FullPerSecond} full/s, p95 {metrics.LatencyP95Ms} ms, " +
                    $"full {metrics.Full} partial {metrics.Partial} fallback {metrics.Fallback} abort {metrics.Abort} error {metrics.Error} foreign {metrics.Foreign}"));
            }
        }

        report.Cells = cells.Select(c => Report.Cell(c.mode, c.workload, c.c, runs[c])).ToList();
        report.NoiseThresholdPercent = Report.NoiseThreshold(report.Cells);
        var json = JsonSerializer.Serialize(report, BenchJson.Default.BaselineReport);
        if (options["out"] is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(path, json + "\n");
            Console.Error.WriteLine("wrote " + path);
        }

        Console.Write(Report.Markdown(report));
        return report.Cells.Any(c => c.Runs.Any(r => r.Foreign > 0)) ? 1 : 0;
    }

    /// <summary><c>SsrBench cell</c>: one <c>RenderAsync</c> cell in this (fresh) process.</summary>
    public static async Task<int> CellAsync(Options options)
    {
        var metrics = await LoadRunner.DirectAsync(options.Load());
        Console.WriteLine(ResultMarker + JsonSerializer.Serialize(metrics, BenchJson.Default.RunMetrics).ReplaceLineEndings(""));
        return 0;
    }

    private static async Task<RunMetrics> DirectCellAsync(LoadSettings settings)
    {
        using var process = Start("cell",
            "--workload", settings.Workload,
            "--concurrency", Invariant(settings.Concurrency),
            "--warmup", Invariant(settings.WarmupSeconds),
            "--duration", Invariant(settings.DurationSeconds),
            "--io", Invariant(settings.IoMs),
            "--slow", Invariant(settings.SlowMs),
            "--slow-every", Invariant(settings.SlowEvery),
            "--rows", Invariant(settings.Rows));
        var line = await ReadUntilAsync(process, ResultMarker);
        await process.WaitForExitAsync();
        return JsonSerializer.Deserialize(line, BenchJson.Default.RunMetrics)!;
    }

    private static string Describe(NetWasm.UI.AspNetCore.NetWasmUIOptions admission) =>
        string.Create(CultureInfo.InvariantCulture, $"{admission.PermitLimit} permits, queue {admission.QueueLimit}");

    private static async Task<RunMetrics> HttpCellAsync(LoadSettings settings, string[] admission)
    {
        using var process = Start(["serve", .. admission]);
        try
        {
            var server = new Uri(await ReadUntilAsync(process, ListeningMarker));
            return await LoadRunner.HttpAsync(server, settings);
        }
        finally
        {
            try
            {
                process.StandardInput.WriteLine();
                process.StandardInput.Close();
                if (!process.WaitForExit(10_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    private static Process Start(params string[] arguments)
    {
        var self = Environment.ProcessPath!;
        var info = new ProcessStartInfo(self)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add(typeof(Orchestrator).Assembly.Location);
        }

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return Process.Start(info)!;
    }

    private static async Task<string> ReadUntilAsync(Process process, string marker)
    {
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.StartsWith(marker, StringComparison.Ordinal))
            {
                return line[marker.Length..];
            }
        }

        await process.WaitForExitAsync();
        throw new InvalidOperationException($"The child process exited ({process.ExitCode}) without '{marker.Trim()}'.");
    }

    private static string Invariant(double value) => value.ToString(CultureInfo.InvariantCulture);
}
