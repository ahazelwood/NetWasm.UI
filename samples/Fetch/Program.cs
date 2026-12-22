using System.Runtime.InteropServices.JavaScript;
using NetWasm.Browser;
using NetWasm.UI;
using NetWasm.UI.Browser;

namespace Fetch;

public static partial class Program
{
    /// <summary>The page passes its origin so the API paths resolve.</summary>
    [JSExport("start")]
    public static void Start(string origin)
    {
        // The browser's fetch (NetWasm.Browser): HttpClient works too, but adds about 200 KB to the download.
        var services = new Services().Add(new Api(NetWasm.Browser.Fetch.Default, origin + "/"));
        BrowserApp.Start(new UsersPage(), services, "#app");
    }
}