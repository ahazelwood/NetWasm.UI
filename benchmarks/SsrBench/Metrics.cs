using System.Diagnostics;
using System.Text.Json.Serialization;

namespace SsrBench;

/// <summary>One measured window of one cell (mode × workload × concurrency) in a fresh process.</summary>
public sealed class RunMetrics
{
    public int Requests { get; set; }
    public int Full { get; set; }
    public int Partial { get; set; }
    public int Fallback { get; set; }
    public int Abort { get; set; }
    public int Error { get; set; }
    public int Foreign { get; set; }
    public double Seconds { get; set; }
    public double FullPerSecond { get; set; }

    /// <summary>Time to the first byte of the body (HTTP only).</summary>
    public double? TtfbP50Ms { get; set; }
    public double? TtfbP95Ms { get; set; }
    public double? TtfbP99Ms { get; set; }

    /// <summary>Request start to complete response (HTTP) or to RenderAsync's result (direct), every outcome.</summary>
    public double LatencyP50Ms { get; set; }
    public double LatencyP95Ms { get; set; }
    public double LatencyP99Ms { get; set; }

    /// <summary>Arrival to admission, for requests that were admitted.</summary>
    public double? QueueP50Ms { get; set; }
    public double? QueueP95Ms { get; set; }
    public double? QueueP99Ms { get; set; }

    /// <summary>Process CPU time in the window per full render, and average cores busy.</summary>
    public double? CpuMsPerFull { get; set; }
    public double CpuCores { get; set; }

    /// <summary>Bytes allocated by the whole rendering process in the window per full render.</summary>
    public double? AllocatedBytesPerFull { get; set; }

    /// <summary>The rendering process's peak working set over its lifetime (warm-up included).</summary>
    public double PeakWorkingSetMB { get; set; }

    /// <summary>
    /// The rendering process's live managed heap after the load (once in-flight renders have finished, after a full
    /// compacting GC): what the process keeps between bursts, such as pooled render states. Null in older baselines.
    /// </summary>
    public double? IdleHeapMB { get; set; }

    public int Gen0 { get; set; }
    public int Gen1 { get; set; }
    public int Gen2 { get; set; }
}

/// <summary>Counters a rendering process reports at the start and end of the measured window.</summary>
public sealed class ProcessSnapshot
{
    public double CpuMs { get; set; }
    public long Allocated { get; set; }
    public long PeakWorkingSet { get; set; }
    public int Gen0 { get; set; }
    public int Gen1 { get; set; }
    public int Gen2 { get; set; }
    public long Aborts { get; set; }
    public long Errors { get; set; }

    /// <summary>The live heap after a full compacting GC (see <see cref="TakeIdleAsync"/>); 0 in other snapshots.</summary>
    public long IdleHeap { get; set; }

    /// <summary>
    /// A snapshot once the load has stopped: waits for renders still finishing their loads to give their state
    /// back, then collects everything collectable and reads the live heap.
    /// </summary>
    public static async Task<ProcessSnapshot> TakeIdleAsync(long aborts = 0, long errors = 0)
    {
        await Task.Delay(500);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        var snapshot = Take(aborts, errors);
        snapshot.IdleHeap = GC.GetTotalMemory(forceFullCollection: false);
        return snapshot;
    }

    public static ProcessSnapshot Take(long aborts = 0, long errors = 0)
    {
        using var process = Process.GetCurrentProcess();
        return new ProcessSnapshot
        {
            CpuMs = process.TotalProcessorTime.TotalMilliseconds,
            Allocated = GC.GetTotalAllocatedBytes(precise: true),
            PeakWorkingSet = process.PeakWorkingSet64,
            Gen0 = GC.CollectionCount(0),
            Gen1 = GC.CollectionCount(1),
            Gen2 = GC.CollectionCount(2),
            Aborts = aborts,
            Errors = errors,
        };
    }
}

/// <summary>Raw samples of one window, turned into <see cref="RunMetrics"/>.</summary>
internal sealed class Samples
{
    private readonly List<double> latency = [];
    private readonly List<double> ttfb = [];
    private readonly List<double> queue = [];
    private readonly int[] outcomes = new int[Enum.GetValues<Outcome>().Length];

    public void Add(Outcome outcome, double latencyMs, double ttfbMs, double queueMs)
    {
        lock (latency)
        {
            outcomes[(int)outcome]++;
            latency.Add(latencyMs);
            if (!double.IsNaN(ttfbMs))
            {
                ttfb.Add(ttfbMs);
            }

            if (!double.IsNaN(queueMs))
            {
                queue.Add(queueMs);
            }
        }
    }

    public int this[Outcome outcome] => outcomes[(int)outcome];

    public RunMetrics ToMetrics(double seconds, ProcessSnapshot start, ProcessSnapshot end, ProcessSnapshot? idle = null)
    {
        var full = this[Outcome.Full];
        var cpu = end.CpuMs - start.CpuMs;
        var metrics = new RunMetrics
        {
            Requests = latency.Count,
            Full = full,
            Partial = this[Outcome.Partial],
            Fallback = this[Outcome.Fallback],
            Abort = this[Outcome.Abort],
            Error = this[Outcome.Error],
            Foreign = this[Outcome.Foreign],
            Seconds = Math.Round(seconds, 3),
            FullPerSecond = Math.Round(full / seconds, 1),
            LatencyP50Ms = Percentile(latency, 50),
            LatencyP95Ms = Percentile(latency, 95),
            LatencyP99Ms = Percentile(latency, 99),
            CpuCores = Math.Round(cpu / (seconds * 1000), 3),
            CpuMsPerFull = full == 0 ? null : Math.Round(cpu / full, 4),
            AllocatedBytesPerFull = full == 0 ? null : Math.Round((double)(end.Allocated - start.Allocated) / full),
            PeakWorkingSetMB = Math.Round(end.PeakWorkingSet / (1024.0 * 1024.0), 1),
            IdleHeapMB = idle is null ? null : Math.Round(idle.IdleHeap / (1024.0 * 1024.0), 2),
            Gen0 = end.Gen0 - start.Gen0,
            Gen1 = end.Gen1 - start.Gen1,
            Gen2 = end.Gen2 - start.Gen2,
        };
        if (ttfb.Count > 0)
        {
            metrics.TtfbP50Ms = Percentile(ttfb, 50);
            metrics.TtfbP95Ms = Percentile(ttfb, 95);
            metrics.TtfbP99Ms = Percentile(ttfb, 99);
        }

        if (queue.Count > 0)
        {
            metrics.QueueP50Ms = Percentile(queue, 50);
            metrics.QueueP95Ms = Percentile(queue, 95);
            metrics.QueueP99Ms = Percentile(queue, 99);
        }

        return metrics;
    }

    /// <summary>Nearest-rank percentile, in milliseconds rounded to 0.001.</summary>
    public static double Percentile(List<double> values, double p)
    {
        if (values.Count == 0)
        {
            return double.NaN;
        }

        values.Sort();
        var rank = (int)Math.Ceiling(p / 100 * values.Count) - 1;
        return Math.Round(values[Math.Clamp(rank, 0, values.Count - 1)], 3);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(RunMetrics))]
[JsonSerializable(typeof(ProcessSnapshot))]
[JsonSerializable(typeof(BaselineReport))]
internal sealed partial class BenchJson : System.Text.Json.Serialization.JsonSerializerContext;
