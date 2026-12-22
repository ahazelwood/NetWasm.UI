using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Routing;

namespace Routing;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        // Focus and announcements after a navigation. The selector matches only the pages that mark their own target;
        // the others get the default: main, else the first heading.
        BrowserApp.Start(new AppRoot(), new RouterOptions { Focus = true, Announce = true, FocusTarget = "[data-focus-target]" }, "#app");
    }
}
