using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace Counter;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }
}
