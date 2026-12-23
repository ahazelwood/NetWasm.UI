using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI;
using NetWasm.UI.Browser;
using NetWasm.UI.Routing;

namespace Routing;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        // Focus and announcements after a navigation. The selector matches only the pages that mark their own target;
        // the others get the default: main, else the first heading. The service is there so the browser tests see that
        // an app can pass both services and router options to Start.
        var services = new Services().Add(new SiteName("Routing sample"));
        BrowserApp.Start(new AppRoot(), services, new RouterOptions { Focus = true, Announce = true, FocusTarget = "[data-focus-target]" }, "#app");
    }
}
