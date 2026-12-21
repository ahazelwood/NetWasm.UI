using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Data;
using NetWasm.UI.ServerFunctions;
using Ssr.App;

namespace Ssr.Client;

public static partial class Program
{
    /// <summary>
    /// Mounts the same root the server rendered. The page's #app has data-nwui-hydrate, so the app adopts the server's
    /// DOM, and the quotes queries start with the results the server sent in the page's nwui-state script.
    /// </summary>
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        // The generated IQuoteApi client: GET /api/quotes and /api/quotes/search on the page's origin, in JSON.
        builder.Services.AddServerClient<IQuoteApi>();
        // One query cache for the app: readers of a query share one load, and the first mount takes the server's results.
        builder.AddQueries();
        builder.AddRouting();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }
}