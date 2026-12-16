using System.Runtime.InteropServices.JavaScript;
using CartApp.Shared;
using NetWasm.UI.Browser;
using NetWasm.UI.Data;
using NetWasm.UI.ServerFunctions;

namespace CartApp.Client;

public static partial class Program
{
    /// <summary>designs/0003-application-builder.md's startup, plus a second root that shares the cart.</summary>
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();

        builder.Services.AddSingleton<CartStore>();
        builder.Services.AddServerClient<IProductService>();

        builder.AddRouting();
        builder.AddQueries();

        var app = builder.Build();

        app.Mount<AppRoot>("#app");
        app.Mount<CartBadge>("#mini-cart");
    }
}
