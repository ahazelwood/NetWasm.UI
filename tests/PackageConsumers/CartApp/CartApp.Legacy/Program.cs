using System.Runtime.InteropServices.JavaScript;
using CartApp.Shared;
using CartApp.Shared.Pages;
using NetWasm.UI;
using NetWasm.UI.Browser;
using static NetWasm.UI.Html;

namespace CartApp.Legacy;

public static partial class Program
{
    /// <summary>Startup from before the builder: BrowserApp.Start installs routing, App.Mount adds a root.</summary>
    [JSExport("start")]
    public static void Start()
    {
        var services = new Services().AddLazy<CartStore>();
        BrowserApp.Start(new LegacyRoot(), services);
        App.Mount(new CartBadge(), "#mini-cart", services);
    }

    private sealed class LegacyRoot : Component
    {
        protected override Node Build() =>
            Div(
                new CartBadge().Render(),
                Routes(
                    () => P("Not found"),
                    Route("/", () => new CartPage().Render())));
    }
}
