using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SsrBench;

/// <summary>A whole baseline: where and how it was measured, and every cell's repeated runs.</summary>
public sealed class BaselineReport
{
    public string Tool { get; set; } = "SsrBench";
    public string Revision { get; set; } = "";
    public bool Dirty { get; set; }
    public string Date { get; set; } = "";
    public EnvironmentInfo Environment { get; set; } = new();
    public RunSettings Settings { get; set; } = new();

    /// <summary>
    /// The smallest change (in percent) a comparison against this baseline treats as real: 5 %, or the 90th
    /// percentile of the cells' run-to-run spread of full renders/s and p95 latency if that is larger.
    /// </summary>
    public double NoiseThresholdPercent { get; set; }

    public List<CellReport> Cells { get; set; } = [];
}

public sealed class RunSettings
{
    public string[] Modes { get; set; } = [];
    public string[] Workloads { get; set; } = [];
    public int[] Concurrency { get; set; } = [];
    public int Repeats { get; set; }
    public double WarmupSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public double IoMs { get; set; }
    public double SlowMs { get; set; }
    public int SlowEvery { get; set; }
    public int Rows { get; set; }
    public string QueueTimeout { get; set; } = "default (1 s)";
    public string RenderTimeout { get; set; } = "default (2 s)";

    /// <summary>The endpoint's admission limits (<c>NetWasmUIOptions</c>); empty in baselines from before they existed (one render per process).</summary>
    public string Admission { get; set; } = "";
}

public sealed class EnvironmentInfo
{
    public string Os { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string Cpu { get; set; } = "";
    public int LogicalCores { get; set; }
    public double MemoryGB { get; set; }
    public string Runtime { get; set; } = "";
    public string Sdk { get; set; } = "";
    public bool ServerGc { get; set; }
    public string IoClock { get; set; } = "";

    /// <summary>Median lateness of the I/O clock releasing a 5 ms load: the floor of every <c>io</c> delay.</summary>
    public double IoClockLatenessMs { get; set; }

    public string Load { get; set; } = "";
}

public sealed class CellReport
{
    public string Mode { get; set; } = "";
    public string Workload { get; set; } = "";
    public int Concurrency { get; set; }
    public RunMetrics Median { get; set; } = new();

    /// <summary>(max − min) / median of the runs, in percent, per metric.</summary>
    public Dictionary<string, double> SpreadPercent { get; set; } = [];

    public List<RunMetrics> Runs { get; set; } = [];

    public string Key => Mode + "/" + Workload + "/" + Concurrency.ToString(CultureInfo.InvariantCulture);
}

internal static class Report
{
    /// <summary>The metrics a comparison looks at: name, getter, and whether higher is better.</summary>
    public static readonly (string Name, Func<RunMetrics, double?> Get, bool HigherIsBetter)[] Compared =
    [
        ("fullPerSecond", m => m.FullPerSecond, true),
        ("latencyP50Ms", m => m.LatencyP50Ms, false),
        ("latencyP95Ms", m => m.LatencyP95Ms, false),
        ("latencyP99Ms", m => m.LatencyP99Ms, false),
        ("ttfbP95Ms", m => m.TtfbP95Ms, false),
        ("queueP95Ms", m => m.QueueP95Ms, false),
        ("cpuMsPerFull", m => m.CpuMsPerFull, false),
        ("allocatedBytesPerFull", m => m.AllocatedBytesPerFull, false),
        ("peakWorkingSetMB", m => m.PeakWorkingSetMB, false),
        ("idleHeapMB", m => m.IdleHeapMB, false),
    ];

    public const double MinimumNoisePercent = 5;

    public static CellReport Cell(string mode, string workload, int concurrency, List<RunMetrics> runs)
    {
        var cell = new CellReport { Mode = mode, Workload = workload, Concurrency = concurrency, Runs = runs, Median = Median(runs) };
        foreach (var (name, get, _) in Compared)
        {
            var values = runs.Select(get).Where(v => v is { } d && !double.IsNaN(d)).Select(v => v!.Value).ToList();
            if (values.Count > 1)
            {
                var median = MedianOf(values);
                if (median != 0)
                {
                    cell.SpreadPercent[name] = Math.Round((values.Max() - values.Min()) / Math.Abs(median) * 100, 1);
                }
            }
        }

        return cell;
    }

    public static double NoiseThreshold(IEnumerable<CellReport> cells)
    {
        var spreads = cells
            .SelectMany(c => new[] { "fullPerSecond", "latencyP95Ms" }.Select(k => c.SpreadPercent.TryGetValue(k, out var s) ? s : double.NaN))
            .Where(s => !double.IsNaN(s))
            .Order()
            .ToList();
        if (spreads.Count == 0)
        {
            return MinimumNoisePercent;
        }

        var p90 = spreads[Math.Clamp((int)Math.Ceiling(0.9 * spreads.Count) - 1, 0, spreads.Count - 1)];
        return Math.Round(Math.Max(MinimumNoisePercent, p90), 1);
    }

    /// <summary>The per-field median of repeated runs (counts included), so one slow run does not move the baseline.</summary>
    private static RunMetrics Median(List<RunMetrics> runs)
    {
        var median = new RunMetrics();
        foreach (var property in typeof(RunMetrics).GetProperties())
        {
            var values = runs.Select(r => property.GetValue(r)).Where(v => v is not null).Select(v => Convert.ToDouble(v, CultureInfo.InvariantCulture))
                .Where(v => !double.IsNaN(v)).ToList();
            if (values.Count == 0)
            {
                continue;
            }

            var m = MedianOf(values);
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            property.SetValue(median, type == typeof(int) ? (object)(int)Math.Round(m) : Math.Round(m, 4));
        }

        return median;
    }

    private static double MedianOf(List<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    public static string Markdown(BaselineReport report)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Revision `{report.Revision}`{(report.Dirty ? " (with uncommitted changes)" : "")}, {report.Date}. ");
        var e = report.Environment;
        sb.AppendLine(CultureInfo.InvariantCulture, $"{e.Os}, {e.Architecture}, {e.Cpu}, {e.LogicalCores} logical cores, {e.MemoryGB} GB; {e.Runtime}, SDK {e.Sdk}, server GC {(e.ServerGc ? "on" : "off")}.");
        var s = report.Settings;
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"Warm-up {s.WarmupSeconds} s, measured {s.DurationSeconds} s, {s.Repeats} runs per cell (median shown), I/O {s.IoMs} ms (mixed: one in {s.SlowEvery} at {s.SlowMs} ms), list {s.Rows} rows; I/O clock {e.IoClock}, {e.IoClockLatenessMs} ms late. Noise threshold {report.NoiseThresholdPercent} %.");
        sb.AppendLine();
        foreach (var mode in report.Cells.Select(c => c.Mode).Distinct())
        {
            sb.AppendLine(mode == "direct" ? "`ServerRenderer.RenderAsync` (in process):"
                : s.Admission.Length == 0 ? "`MapNetWasmUI` endpoint (Kestrel, loopback):"
                : $"`MapNetWasmUI` endpoint (Kestrel, loopback; {s.Admission}):");
            sb.AppendLine();
            sb.AppendLine("| Page | Conc. | Full/s | Full / partial / fallback / abort / error | TTFB p50 / p95 / p99 ms | Latency p50 / p95 / p99 ms | Queue p50 / p95 / p99 ms | CPU ms / full | Alloc KB / full | Peak MB | Idle MB | Spread full/s, p95 |");
            sb.AppendLine("|---|---:|---:|---|---|---|---|---:|---:|---:|---:|---|");
            foreach (var c in report.Cells.Where(c => c.Mode == mode))
            {
                var m = c.Median;
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| {c.Workload} | {c.Concurrency} | {m.FullPerSecond:0.#} | {m.Full} / {m.Partial} / {m.Fallback} / {m.Abort} / {m.Error} | " +
                    $"{Triple(m.TtfbP50Ms, m.TtfbP95Ms, m.TtfbP99Ms)} | {Triple(m.LatencyP50Ms, m.LatencyP95Ms, m.LatencyP99Ms)} | {Triple(m.QueueP50Ms, m.QueueP95Ms, m.QueueP99Ms)} | " +
                    $"{Num(m.CpuMsPerFull, "0.###")} | {Num(m.AllocatedBytesPerFull / 1024, "0.#")} | {m.PeakWorkingSetMB:0} | {Num(m.IdleHeapMB, "0.#")} | {Spread(c, "fullPerSecond")}, {Spread(c, "latencyP95Ms")} |");
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Triple(double? a, double? b, double? c) => a is null ? "–" : $"{Num(a, "0.##")} / {Num(b, "0.##")} / {Num(c, "0.##")}";

    private static string Num(double? value, string format) =>
        value is { } v && !double.IsNaN(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "–";

    private static string Spread(CellReport cell, string metric) =>
        cell.SpreadPercent.TryGetValue(metric, out var s) ? s.ToString("0.#", CultureInfo.InvariantCulture) + " %" : "–";

    /// <summary>
    /// <c>SsrBench compare base.json head.json</c>: the change of every compared metric per cell, flagged when it is
    /// larger than the noise (the larger of the two baselines' thresholds and the cell's own run-to-run spread).
    /// </summary>
    public static int Compare(string basePath, string headPath)
    {
        var a = Load(basePath);
        var b = Load(headPath);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Base `{a.Revision}`{(a.Dirty ? "+dirty" : "")} vs head `{b.Revision}`{(b.Dirty ? "+dirty" : "")}.");
        if (a.Environment.Cpu != b.Environment.Cpu || a.Environment.Os != b.Environment.Os || a.Environment.Runtime != b.Environment.Runtime)
        {
            sb.AppendLine("**Warning:** the two runs come from different machines or runtimes; the comparison is not meaningful.");
        }

        if (a.Settings.WarmupSeconds != b.Settings.WarmupSeconds || a.Settings.DurationSeconds != b.Settings.DurationSeconds ||
            a.Settings.IoMs != b.Settings.IoMs || a.Settings.Rows != b.Settings.Rows || a.Settings.SlowMs != b.Settings.SlowMs)
        {
            sb.AppendLine("**Warning:** the two runs used different settings.");
        }

        if (a.Settings.Admission != b.Settings.Admission)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"Endpoint admission: base {(a.Settings.Admission.Length == 0 ? "one render per process" : a.Settings.Admission)}, head {(b.Settings.Admission.Length == 0 ? "one render per process" : b.Settings.Admission)}.");
        }

        var floor = Math.Max(a.NoiseThresholdPercent, b.NoiseThresholdPercent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"A change counts when it is larger than {floor} % and the cell's own run-to-run spread; **bold** = better, _italic_ = worse.");
        sb.AppendLine();
        sb.AppendLine("| Cell | " + string.Join(" | ", Compared.Select(c => c.Name)) + " |");
        sb.AppendLine("|---|" + string.Concat(Enumerable.Repeat("---:|", Compared.Length)));
        var significant = 0;
        foreach (var head in b.Cells)
        {
            var baseCell = a.Cells.FirstOrDefault(c => c.Key == head.Key);
            if (baseCell is null)
            {
                continue;
            }

            sb.Append("| ").Append(head.Key);
            foreach (var (name, get, higherIsBetter) in Compared)
            {
                var before = get(baseCell.Median);
                var after = get(head.Median);
                if (before is not { } x || after is not { } y || double.IsNaN(x) || double.IsNaN(y) || x == 0)
                {
                    sb.Append(" | –");
                    continue;
                }

                var delta = (y - x) / Math.Abs(x) * 100;
                var noise = Math.Max(floor, Math.Max(baseCell.SpreadPercent.GetValueOrDefault(name), head.SpreadPercent.GetValueOrDefault(name)));
                var text = (delta >= 0 ? "+" : "") + delta.ToString("0.#", CultureInfo.InvariantCulture) + " %";
                if (Math.Abs(delta) > noise)
                {
                    significant++;
                    text = (delta > 0) == higherIsBetter ? "**" + text + "**" : "_" + text + "_";
                }

                sb.Append(" | ").Append(text);
            }

            sb.AppendLine(" |");
        }

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{significant} change(s) above the noise.");
        Console.Write(sb.ToString());
        return 0;
    }

    public static BaselineReport Load(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), BenchJson.Default.BaselineReport)
        ?? throw new InvalidOperationException(path + " is not an SsrBench report.");

    public static async Task<EnvironmentInfo> EnvironmentAsync()
    {
        var info = new EnvironmentInfo
        {
            Os = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            Cpu = Cpu(),
            LogicalCores = System.Environment.ProcessorCount,
            MemoryGB = Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024), 1),
            Runtime = RuntimeInformation.FrameworkDescription,
            Sdk = (await RunAsync("dotnet", "--version")).Trim(),
            ServerGc = GCSettings.IsServerGC,
            IoClock = IoClock.Shared.Kind,
            IoClockLatenessMs = Math.Round(await IoClock.Shared.MeasureAsync(5, 200), 3),
            Load = "closed loop, one fresh process per cell; HTTP cells load the server from this process over loopback",
        };
        return info;
    }

    private static string Cpu()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "unknown";
            }

            if (OperatingSystem.IsLinux())
            {
                var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                return line is null ? "unknown" : line[(line.IndexOf(':') + 1)..].Trim();
            }

            if (OperatingSystem.IsMacOS())
            {
                return RunAsync("sysctl", "-n machdep.cpu.brand_string").GetAwaiter().GetResult().Trim();
            }
        }
        catch (Exception)
        {
        }

        return "unknown";
    }

    public static async Task<string> RunAsync(string file, string arguments, string? workingDirectory = null)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = workingDirectory ?? System.Environment.CurrentDirectory,
            })!;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return await output;
        }
        catch (Exception)
        {
            return "";
        }
    }
}
