using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace Fetch;

public static partial class Program
{
    /// <summary>The page passes its origin so the API paths resolve.</summary>
    [JSExport("start")]
    public static void Start(string origin)
    {
        var builder = NetWasmApp.CreateBuilder();
        // The browser's fetch (NetWasm.Browser): HttpClient works too, but adds about 200 KB to the download.
        builder.Services.Add(new Api(NetWasm.Browser.Fetch.Default, origin + "/"));

        var app = builder.Build();
        app.Mount<UsersPage>("#app");
    }
}
