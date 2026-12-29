using System;
using System.Runtime.InteropServices.JavaScript;

namespace Metro;

internal static class PageJs
{
    private const string Module = "metro.page";

    [JSImport("onFrame", Module)]
    public static extern JSSubscription OnFrame(Action<double> tick);

    [JSImport("prefersReducedMotion", Module)]
    public static extern bool PrefersReducedMotion();
}
