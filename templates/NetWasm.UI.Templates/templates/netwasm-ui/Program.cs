using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace NwUiApp;

public static partial class Program
{
    /// <summary>Called from wwwroot/app.mjs once the module is loaded.</summary>
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();

        // App-wide services go here, one instance shared by every page:
        // builder.Services.AddSingleton<CartStore>();
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<App>("#app");
    }
}
