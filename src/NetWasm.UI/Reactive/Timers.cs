using System;
using System.Threading.Tasks;

namespace NetWasm.UI.Reactive;

/// <summary>The clock behind <c>Html.After</c> and <c>Html.SetInterval</c>.</summary>
internal static class Timers
{
    internal static readonly Action<int, Action> Real = static (milliseconds, callback) => _ = Wait(milliseconds, callback);

    /// <summary>
    /// Calls the callback once, about the given number of milliseconds later, from the event loop (never during
    /// the call). <c>Task.Delay</c> runs on the browser's <c>setTimeout</c>; tests swap in a fake clock.
    /// </summary>
#if NWUI_ISOLATED
    internal static Action<int, Action> Schedule
    {
        get => RenderState.Current.Schedule;
        set => RenderState.Current.Schedule = value;
    }
#else
    internal static Action<int, Action> Schedule = Real;
#endif

    internal static void Reset() => Schedule = Real;

    private static async Task Wait(int milliseconds, Action callback)
    {
        // Task.Delay(0) completes at once; a timer must not run inside the code that started it.
        await Task.Delay(milliseconds < 1 ? 1 : milliseconds);
        callback();
    }

    /// <summary>Runs a timer callback (see <see cref="Lifecycle.Invoke(Action, Scope?)"/>): timers it starts belong to <paramref name="owner"/>.</summary>
    internal static void Fire(Action action, Scope? owner) => Lifecycle.Invoke(action, owner);
}

/// <summary>A one-shot timer. Created by <c>Html.After</c>.</summary>
internal sealed class OneShotTimer : IDisposable
{
    // The scope the callback runs in, and the one whose disposal skips it (see Start).
    private readonly Scope? owner;
    private readonly Scope? lifetime;
    private Action? action;

    private OneShotTimer(Action action, Scope? owner, Scope? lifetime)
    {
        this.action = action;
        this.owner = owner;
        this.lifetime = lifetime;
    }

    /// <summary>
    /// As <c>Html.After</c>, but started from an event handler it is skipped once that handler's own scope is gone,
    /// with the element the handler is on, rather than when its component is: a debounced <c>@bind</c> write still
    /// waiting when its input goes away is not made.
    /// </summary>
    internal static IDisposable ForElement(int milliseconds, Action action) => Start(milliseconds, action, element: true);

    internal static OneShotTimer Start(int milliseconds, Action action, bool element = false)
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
        // callback, it is skipped when that handler's component or row is gone by the time it fires, not when the branch
        // the handler's element is in is (a button that hides itself and starts a timer), see Scope.HandlerLifetime.
        var effect = Tracker.Current as Effect;
        var owner = Tracker.CurrentOwner ?? effect?.Owner ?? Tracker.HandlerOwner;
        var owned = effect is not null || Tracker.CurrentOwner is not null;
        var timer = new OneShotTimer(action, owner, owned || element ? owner : Scope.HandlerLifetime);
        if (owned)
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
        if (a is not null && lifetime is not { IsDisposed: true })
        {
            // Its branch may be gone: it runs in the nearest scope still there, for Use, Inject and error boundaries.
            Timers.Fire(a, owner is { IsDisposed: true } gone ? gone.Live : owner);
        }
    }
}
