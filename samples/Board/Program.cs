using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using Site;
using Site.Client;

namespace Board;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        // The site's code viewer, linked in for the source panel, fetches and copies through this host.
        SiteHost.Current = new SiteJs();
        BrowserApp.Start(new AppRoot(), "#app");
    }
}
