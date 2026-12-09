using System;

namespace NetWasm.UI;

/// <summary>
/// State of a server render (NwUi.Server's <c>ServerRenderer</c>): <c>OnMount</c> callbacks are skipped (there is no
/// document; they run in the browser after hydration), and the renderer waits for the async loads counted here.
/// </summary>
internal static class ServerRendering
{
    /// <summary>True while a server render runs.</summary>
    internal static bool Active { get; set; }

    /// <summary>Resource loads that have started and not finished.</summary>
    internal static int PendingLoads { get; private set; }

    /// <summary>Called when <see cref="PendingLoads"/> drops to zero during a server render.</summary>
    internal static Action? Idle { get; set; }

    internal static void LoadStarted()
    {
        if (Active)
        {
            PendingLoads++;
        }
    }

    internal static void LoadFinished()
    {
        if (Active && PendingLoads > 0 && --PendingLoads == 0)
        {
            Idle?.Invoke();
        }
    }

    internal static void Reset()
    {
        Active = false;
        PendingLoads = 0;
        Idle = null;
    }
}
