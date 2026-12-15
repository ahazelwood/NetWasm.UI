using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SsrBench;

/// <summary>
/// Releases the harness's simulated I/O: each load's barrier is a task the clock completes after its delay, on the
/// clock's own thread, so the render genuinely suspends and resumes from outside, like a socket completing. One
/// thread serves every request (no timer per load). On Windows it waits on a high-resolution waitable timer, so a
/// 5 ms load is not rounded up to the 15.6 ms system tick.
/// </summary>
internal sealed class IoClock
{
    public static readonly IoClock Shared = new();

    private readonly PriorityQueue<(TaskCompletionSource<string> Load, string Value), long> queue = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly WaitHandle timer;
    private readonly bool highResolution;

    private IoClock()
    {
        if (OperatingSystem.IsWindows() && HighResolutionTimer.TryCreate(out var handle))
        {
            timer = handle;
            highResolution = true;
        }
        else
        {
            timer = new ManualResetEvent(false);
        }

        new Thread(Run) { IsBackground = true, Name = "SsrBench I/O clock", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public string Kind => highResolution ? "high-resolution waitable timer" : "event wait (1 ms)";

    public void Release(TaskCompletionSource<string> load, string value, double delayMs)
    {
        var due = Stopwatch.GetTimestamp() + (long)(delayMs * Stopwatch.Frequency / 1000);
        bool first;
        lock (queue)
        {
            first = !queue.TryPeek(out _, out var head) || due < head;
            queue.Enqueue((load, value), due);
        }

        if (first)
        {
            wake.Set();
        }
    }

    /// <summary>Measures how late the clock releases a load of <paramref name="delayMs"/> (median of <paramref name="count"/>).</summary>
    public async Task<double> MeasureAsync(double delayMs, int count)
    {
        var late = new double[count];
        for (var i = 0; i < count; i++)
        {
            var load = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var start = Stopwatch.GetTimestamp();
            Release(load, "", delayMs);
            await load.Task;
            late[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds - delayMs;
        }

        Array.Sort(late);
        return late[count / 2];
    }

    private void Run()
    {
        var due = new List<(TaskCompletionSource<string> Load, string Value)>();
        WaitHandle[] handles = [wake, timer];
        while (true)
        {
            long wait;
            lock (queue)
            {
                var now = Stopwatch.GetTimestamp();
                while (queue.TryPeek(out var item, out var at) && at <= now)
                {
                    queue.Dequeue();
                    due.Add(item);
                }

                wait = queue.TryPeek(out _, out var next) ? next - now : -1;
            }

            foreach (var (load, value) in due)
            {
                load.TrySetResult(value);
            }

            due.Clear();
            if (wait < 0)
            {
                wake.WaitOne();
            }
            else if (highResolution)
            {
                HighResolutionTimer.Arm((HighResolutionTimer)timer, wait);
                WaitHandle.WaitAny(handles);
            }
            else
            {
                wake.WaitOne(TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, wait * TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
            }
        }
    }

    private sealed class HighResolutionTimer : WaitHandle
    {
        private const uint CreateWaitableTimerHighResolution = 0x2;
        private const uint TimerAllAccess = 0x1F0003;

        public static bool TryCreate(out HighResolutionTimer timer)
        {
            var handle = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
            timer = new HighResolutionTimer { SafeWaitHandle = handle };
            return !handle.IsInvalid;
        }

        public static void Arm(HighResolutionTimer timer, long stopwatchTicks)
        {
            // Negative: relative, in 100 ns units.
            var relative = -Math.Max(1, stopwatchTicks * 10_000_000 / Stopwatch.Frequency);
            SetWaitableTimer(timer.SafeWaitHandle, ref relative, 0, IntPtr.Zero, IntPtr.Zero, false);
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, [MarshalAs(UnmanagedType.Bool)] bool resume);
    }
}
