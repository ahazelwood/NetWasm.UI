using System;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Counts the loads of a data library as <see cref="Resource{T}"/> counts its own: toward the loads a server render
/// waits for and, for a reader created with <see cref="ForComponent"/> while a component builds, toward the nearest
/// <see cref="Suspense"/>. For data libraries such as NwUi.Data; apps use <see cref="Resource"/> or those libraries.
/// </summary>
/// <remarks>Single-threaded, like the rest of the reactive runtime. It allocates nothing after construction.</remarks>
public sealed class LoadTracker
{
    private readonly SuspenseRegistry? suspense;
    private int render;
    private bool loading;

    /// <summary>
    /// Creates a tracker that counts only toward the loads a server render waits for: for work shared by several
    /// readers, which must keep the render (and its request) alive until it finishes even when its readers are gone.
    /// </summary>
    public LoadTracker()
    {
    }

    private LoadTracker(SuspenseRegistry? suspense) => this.suspense = suspense;

    /// <summary>
    /// Creates a tracker for the component that is building (outside one, it counts only toward the server render):
    /// its loads also count toward the nearest <see cref="Suspense"/>, and <paramref name="disposeWith"/> is disposed
    /// with the component.
    /// </summary>
    public static LoadTracker ForComponent(IDisposable? disposeWith = null)
    {
        SuspenseRegistry? suspense = null;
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

        return new LoadTracker(suspense);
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
