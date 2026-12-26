using System;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// A running NetWasm.UI app, made by <see cref="NetWasmAppBuilder.Build"/>. It owns one app scope that holds the
/// singletons, and each mounted root gets a child scope of it, so every root and page shares the same services.
/// </summary>
/// <remarks>
/// One app runs per Wasm instance at a time. The first <see cref="Mount(Component, string)"/> starts it (runs the start
/// callbacks, such as installing history); <see cref="Stop"/> unmounts its roots, runs the stop callbacks and disposes
/// the singletons it owns. A stopped app cannot be mounted again: build a new one, which gets new singletons.
/// </remarks>
public sealed class NetWasmApplication
{
    private static NetWasmApplication? running;

    private readonly Services? services;
    private readonly NetWasmAppBuilder.Hook? starts;
    private readonly NetWasmAppBuilder.Hook? stops;
    private Scope? scope;
    private bool stopped;

    internal NetWasmApplication(Services? services, NetWasmAppBuilder.Hook? starts, NetWasmAppBuilder.Hook? stops)
    {
        this.services = services;
        this.starts = starts;
        this.stops = stops;
    }

    /// <summary>True from the first mount until <see cref="Stop"/>.</summary>
    public bool IsRunning => scope is not null && !stopped;

    /// <summary>
    /// Builds <paramref name="root"/> in a child scope of the app scope and mounts it under the element matching
    /// <paramref name="selector"/>. The first call starts the app. When the element was prerendered with a hydration
    /// marker, the root adopts the server markup instead of replacing it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app has been stopped, or another app is running in this Wasm instance.</exception>
    public NetWasmApplication Mount(Component root, string selector = "#app")
    {
        if (root is null)
        {
            throw new ArgumentNullException(nameof(root));
        }

        App.MountInApp(root, selector, Start());
        return this;
    }

    /// <summary>Creates a <typeparamref name="TRoot"/> and mounts it. See <see cref="Mount(Component, string)"/>.</summary>
    public NetWasmApplication Mount<TRoot>(string selector = "#app")
        where TRoot : Component, new() => Mount(new TRoot(), selector);

    /// <summary>
    /// Unmounts every root, runs the stop callbacks and disposes the singletons the app created (never instances it was
    /// given). Calling it again, or on an app that never started, does nothing.
    /// </summary>
    public void Stop()
    {
        if (stopped)
        {
            return;
        }

        stopped = true;
        var appScope = scope;
        if (appScope is null)
        {
            return;
        }

        // Kept rather than left to a finally: an error of a stop callback, which comes later, would replace it there.
        ExceptionDispatchInfo? error = null;
        try
        {
            App.Unmount();
        }
        catch (Exception ex)
        {
            error = ExceptionDispatchInfo.Capture(ex);
        }

        error = Release(appScope, error);

        // An error of a singleton's Dispose or of an OnCleanup, with no App.OnError, waits for the end of an update. An
        // empty one ends here, or the next app's first update would throw it. Inside an event handler, its own update does.
        Scheduler.BeginBatch();
        try
        {
            Scheduler.EndBatch();
        }
        catch (Exception ex)
        {
            error ??= ExceptionDispatchInfo.Capture(ex);
        }

        error?.Throw();
    }

    // Runs the stop callbacks and disposes the app scope. A failed start comes here directly: it mounted nothing, and
    // only Stop() reaches App.Unmount, so apps that never call Stop() don't carry the unmount code. A callback that throws
    // does not keep the others from running or the next app from starting; the first error is returned, which is
    // the given one if there is one.
    private ExceptionDispatchInfo? Release(Scope appScope, ExceptionDispatchInfo? error)
    {
        var previous = Tracker.CurrentOwner;
        Tracker.CurrentOwner = appScope;
        for (var h = stops; h is not null; h = h.Next)
        {
            error = Scope.TryDispose(h, error);
        }

        Tracker.CurrentOwner = previous;
        error = appScope.DisposeAll(error);
        running = null;
        return error;
    }

    private Scope Start()
    {
        if (stopped)
        {
            throw new InvalidOperationException("The app has been stopped. Build a new one to start again.");
        }

        if (scope is { } started)
        {
            return started;
        }

        if (running is not null)
        {
            throw new InvalidOperationException("Another NetWasmApplication is running in this Wasm instance. Stop it before starting this one.");
        }

        running = this;
        var appScope = new Scope((Scope?)null);
        scope = appScope;
        try
        {
            services?.ApplyTo(appScope);
            RunAll(starts, appScope);
        }
        catch
        {
            stopped = true;
            // The start's own error goes on, also when stopping throws too.
            _ = Release(appScope, null);
            if (!Scheduler.Updating)
            {
                // One a cleanup left for the end of an update (see Stop) would come out of the next app's first one.
                _ = ErrorHandling.TakePending();
            }

            throw;
        }

        return appScope;
    }

    // Scope.Run for each callback, without a delegate per call: one owner switch for the whole list.
    private static void RunAll(NetWasmAppBuilder.Hook? hooks, Scope appScope)
    {
        var previous = Tracker.CurrentOwner;
        Tracker.CurrentOwner = appScope;
        try
        {
            for (var h = hooks; h is not null; h = h.Next)
            {
                h.Run();
            }
        }
        finally
        {
            Tracker.CurrentOwner = previous;
        }
    }

    /// <summary>Forgets the running app without stopping it. For tests, alongside <c>Renderer.Reset</c>.</summary>
    internal static void ForgetRunning() => running = null;
}
