using System.Runtime.InteropServices.JavaScript;
using LiveOrders.Shared;
using NetWasm.UI.Browser;
using NetWasm.UI.Data;
using NetWasm.UI.Realtime;
using NetWasm.UI.ServerFunctions;
using NetWasm.UI.ServerFunctions.Realtime;

namespace LiveOrders.Client;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddServerClient<IOrdersApi>();
        builder.AddQueries();
        // The app's realtime connection (/_nwui/live), and on it the server's invalidations: when another browser
        // saves an order, the queries SaveAsync invalidates load again here.
        builder.Services.AddRealtime();
        builder.AddServerInvalidation();

        var app = builder.Build();
        app.Mount<OrdersRoot>("#app");
    }
}
