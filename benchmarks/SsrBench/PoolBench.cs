using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace SsrBench;

/// <summary>
/// <c>SsrBench pool</c>: Rent + Return of the render-state pool (#209) on its own, for the pool designs compared in
/// docs/benchmarks.md. Each design is a copy of the algorithm over the same items, so they run side by side in one
/// process: the real <c>RenderState</c> (its allocation and <c>Clear</c>, through reflection) or a bare object.
/// </summary>
internal static class PoolBench
{
    private sealed record Scenario(string Name, int Threads, int Parked);

    public static int Run(Options options)
    {
        var duration = TimeSpan.FromSeconds(options.Number("duration", 2));
        var warmup = TimeSpan.FromSeconds(options.Number("warmup", 0.5));
        var repeats = (int)options.Number("repeats", 3);
        var items = options.List("items", "renderstate,object");
        var designs = options.List("designs", "linear8,linear64,linear256,hint64,queue64,stack64,current");

        // x64 parked: 64 renders in flight, 56 of them waiting on I/O with their state, 8 running pool operations,
        // so the pool is nearly drained (the scan of an O(capacity) pool finds mostly empty slots).
        Scenario[] scenarios = [new("x1", 1, 0), new("x8", 8, 0), new("x64", 64, 0), new("x64 parked", 8, 56)];

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Rent + Return, CPU ns per pair (wall × min(threads, cores) / pairs; median of {repeats} × {duration.TotalSeconds} s), allocated bytes per pair. {Environment.ProcessorCount} logical cores."));
        foreach (var item in items)
        {
            var (create, clear) = Items(item);
            Console.WriteLine();
            Console.WriteLine($"Items: {item}");
            Console.WriteLine();
            Console.WriteLine("| Design | " + string.Join(" | ", scenarios.Select(s => s.Name)) + " |");
            Console.WriteLine("|---|" + string.Concat(scenarios.Select(_ => "---:|")));
            foreach (var design in designs)
            {
                var cells = new List<string>();
                foreach (var scenario in scenarios)
                {
                    var runs = new List<(double Ns, double Bytes)>();
                    for (var r = 0; r < repeats; r++)
                    {
                        runs.Add(Measure(Pool(design, create, clear), scenario, warmup, duration));
                    }

                    var median = runs.OrderBy(x => x.Ns).ElementAt(runs.Count / 2);
                    cells.Add(string.Create(CultureInfo.InvariantCulture, $"{median.Ns:0.0} ns, {median.Bytes:0} B"));
                }

                Console.WriteLine($"| {design} | " + string.Join(" | ", cells) + " |");
            }
        }

        return 0;
    }

    private static (double Ns, double Bytes) Measure(IPool pool, Scenario scenario, TimeSpan warmup, TimeSpan duration)
    {
        var parked = new object[scenario.Parked];
        for (var i = 0; i < parked.Length; i++)
        {
            parked[i] = pool.Rent();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        var counts = new long[scenario.Threads * 16];
        var bytes = new long[scenario.Threads * 16];
        var phase = 0; // 0 warm-up, 1 measuring, 2 stop
        using var ready = new Barrier(scenario.Threads + 1);
        var threads = new Thread[scenario.Threads];
        for (var t = 0; t < threads.Length; t++)
        {
            var slot = t * 16;
            threads[t] = new Thread(() =>
            {
                ready.SignalAndWait();
                long n = 0, start = 0;
                var measuring = false;
                while (true)
                {
                    for (var k = 0; k < 64; k++)
                    {
                        pool.Return(pool.Rent());
                    }

                    if (measuring)
                    {
                        n += 64;
                    }

                    var p = Volatile.Read(ref phase);
                    if (p == 2)
                    {
                        break;
                    }

                    if (p == 1 && !measuring)
                    {
                        measuring = true;
                        start = GC.GetAllocatedBytesForCurrentThread();
                    }
                }

                counts[slot] = n;
                bytes[slot] = measuring ? GC.GetAllocatedBytesForCurrentThread() - start : 0;
            }) { IsBackground = true };
            threads[t].Start();
        }

        ready.SignalAndWait();
        Thread.Sleep(warmup);
        var clock = Stopwatch.StartNew();
        Volatile.Write(ref phase, 1);
        Thread.Sleep(duration);
        Volatile.Write(ref phase, 2);
        var elapsed = clock.Elapsed;
        foreach (var thread in threads)
        {
            thread.Join();
        }

        GC.KeepAlive(parked);
        var pairs = Math.Max(1, counts.Sum());
        // CPU time per pair: wall time × the threads that can run at once, so x64 on fewer cores is not inflated by waiting.
        return (elapsed.TotalNanoseconds * Math.Min(scenario.Threads, Environment.ProcessorCount) / pairs, (double)bytes.Sum() / pairs);
    }

    private static (Func<object> Create, Action<object> Clear) Items(string item)
    {
        if (item == "object")
        {
            return (static () => new object(), static _ => { });
        }

        var type = typeof(NetWasm.UI.Component).Assembly.GetType("NetWasm.UI.RenderState", throwOnError: true)!;
        var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)!;
        var clear = type.GetMethod("Clear", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var state = Expression.Parameter(typeof(object));
        return (Expression.Lambda<Func<object>>(Expression.New(ctor)).Compile(),
            Expression.Lambda<Action<object>>(Expression.Call(Expression.Convert(state, type), clear), state).Compile());
    }

    private static IPool Pool(string design, Func<object> create, Action<object> clear) => design switch
    {
        "linear8" => new LinearPool(8, create, clear),
        "linear64" => new LinearPool(64, create, clear),
        "linear256" => new LinearPool(256, create, clear),
        "queue64" => new QueuePool(64, create, clear),
        "stack64" => new StackPool(64, create, clear),
        "hint64" => new HintedPool(64, create, clear),
        "current" => RealPool.Instance,
        _ => throw new ArgumentException("unknown design " + design),
    };

    private interface IPool
    {
        object Rent();

        void Return(object item);
    }

    // The shipped RenderState.Rent and Return (through reflection: NwUi has no InternalsVisibleTo for the bench), with
    // the pool grown to the default permit limit as MapNetWasmUI does.
    private sealed class RealPool : IPool
    {
        public static readonly RealPool Instance = new();

        private readonly Func<object> rent;
        private readonly Action<object> giveBack;

        private RealPool()
        {
            var type = typeof(NetWasm.UI.Component).Assembly.GetType("NetWasm.UI.RenderState", throwOnError: true)!;
            const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
            type.GetMethod("EnsurePoolCapacity", Static)!.Invoke(null, [64]);
            var state = Expression.Parameter(typeof(object));
            rent = Expression.Lambda<Func<object>>(Expression.Call(type.GetMethod("Rent", Static)!)).Compile();
            giveBack = Expression.Lambda<Action<object>>(
                Expression.Call(type.GetMethod("Return", Static)!, Expression.Convert(state, type)), state).Compile();
        }

        public object Rent() => rent();

        public void Return(object item) => giveBack(item);
    }

    // RenderState's pool before and in the first commit of #209: scan for a full slot, and for an empty one.
    private sealed class LinearPool(int capacity, Func<object> create, Action<object> clear) : IPool
    {
        private readonly object?[] slots = new object?[capacity];

        public object Rent()
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (Volatile.Read(ref slots[i]) is not null && Interlocked.Exchange(ref slots[i], null) is { } item)
                {
                    return item;
                }
            }

            return create();
        }

        public void Return(object item)
        {
            clear(item);
            for (var i = 0; i < slots.Length; i++)
            {
                if (Volatile.Read(ref slots[i]) is null && Interlocked.CompareExchange(ref slots[i], item, null) is null)
                {
                    return;
                }
            }
        }
    }

    // The linear scan, but starting at a slot picked from the current processor (a cache line apart), so threads on
    // different cores neither fight over slot 0 nor walk the same lines. Still O(capacity) when the pool is drained.
    private sealed class HintedPool(int capacity, Func<object> create, Action<object> clear) : IPool
    {
        private readonly object?[] slots = new object?[capacity];

        private int Start() => Thread.GetCurrentProcessorId() * 8 % slots.Length;

        public object Rent()
        {
            var i = Start();
            for (var n = 0; n < slots.Length; n++, i = i + 1 == slots.Length ? 0 : i + 1)
            {
                if (Volatile.Read(ref slots[i]) is not null && Interlocked.Exchange(ref slots[i], null) is { } item)
                {
                    return item;
                }
            }

            return create();
        }

        public void Return(object item)
        {
            clear(item);
            var i = Start();
            for (var n = 0; n < slots.Length; n++, i = i + 1 == slots.Length ? 0 : i + 1)
            {
                if (Volatile.Read(ref slots[i]) is null && Interlocked.CompareExchange(ref slots[i], item, null) is null)
                {
                    return;
                }
            }
        }
    }

    // A ConcurrentQueue with a count guard, so it never holds more than its capacity.
    private sealed class QueuePool(int capacity, Func<object> create, Action<object> clear) : IPool
    {
        private readonly ConcurrentQueue<object> items = new();
        private int count;

        public object Rent()
        {
            if (items.TryDequeue(out var item))
            {
                Interlocked.Decrement(ref count);
                return item;
            }

            return create();
        }

        public void Return(object item)
        {
            clear(item);
            if (Interlocked.Increment(ref count) <= capacity)
            {
                items.Enqueue(item);
            }
            else
            {
                Interlocked.Decrement(ref count);
            }
        }
    }

    // A bounded array stack under a lock: O(1), the most recently returned (warmest) state first.
    private sealed class StackPool(int capacity, Func<object> create, Action<object> clear) : IPool
    {
        private readonly object?[] items = new object?[capacity];
        private int top;

        public object Rent()
        {
            lock (items)
            {
                if (top > 0)
                {
                    var item = items[--top]!;
                    items[top] = null;
                    return item;
                }
            }

            return create();
        }

        public void Return(object item)
        {
            clear(item);
            lock (items)
            {
                if (top < items.Length)
                {
                    items[top++] = item;
                }
            }
        }
    }
}
