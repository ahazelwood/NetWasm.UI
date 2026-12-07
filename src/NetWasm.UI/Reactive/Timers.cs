using System;
using System.Threading.Tasks;

namespace NetWasm.UI.Reactive;

/// <summary>The clock behind <c>Html.After</c> and <c>Html.SetInterval</c>.</summary>
internal static class Timers
{
    private static readonly Action<int, Action> Real = static (milliseconds, callback) => _ = Wait(milliseconds, callback);

    /// <summary>
    /// Calls the callback once, about the given number of milliseconds later, from the event loop (never during
    /// the call). <c>Task.Delay</c> runs on the browser's <c>setTimeout</c>; tests swap in a fake clock.
    /// </summary>
    internal static Action<int, Action> Schedule = Real;

    internal static void Reset() => Schedule = Real;

    private static async Task Wait(int milliseconds, Action callback)
    {
        // Task.Delay(0) completes at once; a timer must not run inside the code that started it.
        await Task.Delay(milliseconds < 1 ? 1 : milliseconds);
        callback();
    }

    /// <summary>
    /// Runs a timer callback as one batched, untracked update. Timers it starts belong to <paramref name="owner"/>,
    /// and an exception goes to the nearest error boundary of <paramref name="owner"/>.
    /// </summary>
    internal static void Fire(Action action, Scope? owner)
    {
        var previous = Tracker.HandlerOwner;
        Tracker.HandlerOwner = owner;
        try
        {
            Scheduler.Batch(() => Tracker.Untracked(action));
        }
        catch (Exception ex)
        {
            ErrorHandling.Report(ex, owner);
        }
        finally
        {
            Tracker.HandlerOwner = previous;
        }
    }
}

/// <summary>A one-shot timer. Created by <c>Html.After</c>.</summary>
internal sealed class OneShotTimer : IDisposable
{
    private readonly Scope? owner;
    private Action? action;

    private OneShotTimer(Action action, Scope? owner)
    {
        this.action = action;
        this.owner = owner;
    }

    internal static OneShotTimer Start(int milliseconds, Action action)
    {
        if (action is null)
        {
            throw new ArgumentNullException(nameof(action));
        }

        if (milliseconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds), "The delay cannot be negative.");
        }

        // While building or in an effect, the scope or effect run cancels it. From an event handler or another timer
        // callback, it is skipped when that handler's scope is gone by the time it fires.
        var effect = Tracker.Current as Effect;
        var timer = new OneShotTimer(action, Tracker.CurrentOwner ?? effect?.Owner ?? Tracker.HandlerOwner);
        if (effect is not null || Tracker.CurrentOwner is not null)
        {
            Lifecycle.OnCleanup(timer.Dispose);
        }

        Timers.Schedule(milliseconds, timer.Elapsed);
        return timer;
    }

    // Dropping the action also releases what the callback captured while the delay is still pending.
    public void Dispose() => action = null;

    private void Elapsed()
    {
        var a = action;
        action = null;
        if (a is not null && owner is not { IsDisposed: true })
        {
            Timers.Fire(a, owner);
        }
    }
}
