using System;

namespace NetWasm.UI;

/// <summary>
/// State of a server render (NwUi.Server's <c>ServerRenderer</c>): <c>OnMount</c> callbacks are skipped (there is no
/// document; they run in the browser after hydration), and the renderer waits for the async loads counted here.
/// </summary>
internal static class ServerRendering
{
#if NWUI_ISOLATED
    // Per server render (see RenderState); the fields below mirror the static members of the other builds.
    internal sealed class State
    {
        internal bool Active;
        internal int PendingLoads;
        internal int Generation;
        internal Action? Idle;
    }

    /// <summary>True while a server render runs.</summary>
    internal static bool Active
    {
        get => RenderState.Current.Server.Active;
        set => RenderState.Current.Server.Active = value;
    }

    /// <summary>Resource loads of the current render that have started and not finished.</summary>
    internal static int PendingLoads
    {
        get => RenderState.Current.Server.PendingLoads;
        private set => RenderState.Current.Server.PendingLoads = value;
    }

    private static int generation
    {
        get => RenderState.Current.Server.Generation;
        set => RenderState.Current.Server.Generation = value;
    }

    /// <summary>Called when <see cref="PendingLoads"/> drops to zero during a server render.</summary>
    internal static Action? Idle
    {
        get => RenderState.Current.Server.Idle;
        set => RenderState.Current.Server.Idle = value;
    }
#else
    /// <summary>True while a server render runs.</summary>
    internal static bool Active { get; set; }

    /// <summary>Resource loads of the current render that have started and not finished.</summary>
    internal static int PendingLoads { get; private set; }

    // Numbers the renders, so a load that outlives its render (after a timeout) does not count down the next. Tokens
    // are generation + 1, never 0; no initializer, so the class has no static constructor.
    private static int generation;

    /// <summary>Called when <see cref="PendingLoads"/> drops to zero during a server render.</summary>
    internal static Action? Idle { get; set; }
#endif

    /// <summary>Counts a load that started; returns the token to pass to <see cref="LoadFinished"/> (0 outside a render).</summary>
    internal static int LoadStarted()
    {
        if (!Active)
        {
            return 0;
        }

        PendingLoads++;
        return generation + 1;
    }

    internal static void LoadFinished(int render)
    {
        if (render != 0 && render == generation + 1 && Active && PendingLoads > 0 && --PendingLoads == 0)
        {
            Idle?.Invoke();
        }
    }

    internal static void Reset()
    {
        Active = false;
        PendingLoads = 0;
        Idle = null;
        if (++generation == -1)
        {
            generation = 0;
        }
    }
}
