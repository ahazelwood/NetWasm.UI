using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI;
using NetWasm.UI.Browser;
using NetWasm.UI.Routing;

namespace AppBuilder;

public static partial class Program
{
    private static NetWasmApplication? app;

    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddSingleton<CartStore>();
        // Focus and announcements after a navigation, with the default target: main, else the first heading.
        builder.AddRouting(new RouterOptions { Focus = true, Announce = true });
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
