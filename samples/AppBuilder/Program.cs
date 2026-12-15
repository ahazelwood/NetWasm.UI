using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI;
using NetWasm.UI.Browser;

namespace AppBuilder;

public static partial class Program
{
    private static NetWasmApplication? app;

    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddSingleton<CartStore>();
        builder.AddRouting();
        app = builder.Build();
        app.Mount<AppRoot>("#app");
        app.Mount<CartBadge>("#badge");
    }

    // Unmounts both roots, removes the router and disposes the CartStore; returns how many stores have been disposed.
    [JSExport("stop")]
    public static int Stop()
    {
        app?.Stop();
        return CartStore.Disposed;
    }
}
