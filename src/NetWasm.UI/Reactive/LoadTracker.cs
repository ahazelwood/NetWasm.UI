using System;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Connects a data reader that a library creates while a component builds (as <see cref="Resource{T}"/> is connected)
/// to that component: its loads count toward the nearest <see cref="Suspense"/> and toward the loads a server render
/// waits for, and the reader is disposed with the component. For data libraries such as NwUi.Data; apps use
/// <see cref="Resource"/> or those libraries.
/// </summary>
/// <remarks>Single-threaded, like the rest of the reactive runtime. It allocates nothing after construction.</remarks>
public sealed class LoadTracker
{
    private readonly SuspenseRegistry? suspense;
    private int render;
    private bool loading;

    /// <summary>
    /// Creates a tracker for the component that is building (none outside one: then loads count nowhere).
    /// <paramref name="disposeWith"/> is disposed with that component.
    /// </summary>
    public LoadTracker(IDisposable? disposeWith = null)
    {
        if (Scope.Current is { } scope)
        {
            if (scope.TryGetContext(SuspenseRegistry.Key, out var registry))
            {
                suspense = (SuspenseRegistry?)registry;
            }

            if (disposeWith is not null)
            {
                scope.Register(disposeWith);
            }
        }
    }

    /// <summary>True between <see cref="Begin"/> and <see cref="End"/>.</summary>
    public bool IsLoading => loading;

    /// <summary>Starts counting a load; does nothing while one is counted.</summary>
    public void Begin()
    {
        if (loading)
        {
            return;
        }

        loading = true;
        suspense?.Add();
        render = ServerRendering.LoadStarted();
    }

    /// <summary>
    /// Stops counting the load; does nothing when none is counted. Call it after the reader's value has changed (in the
    /// same <see cref="Scheduler.Batch"/>), so a waiting <see cref="Suspense"/> or server render sees the value.
    /// </summary>
    public void End()
    {
        if (!loading)
        {
            return;
        }

        loading = false;
        var started = render;
        render = 0;
        suspense?.Done();
        ServerRendering.LoadFinished(started);
    }
}
