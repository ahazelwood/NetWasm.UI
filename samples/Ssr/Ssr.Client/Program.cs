using System;
using System.Net.Http;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Browser;
using NetWasm.UI.Data;
using Ssr.App;

namespace Ssr.Client;

public static partial class Program
{
    /// <summary>
    /// Mounts the same root the server rendered. The page's #app has data-nwui-hydrate, so the app adopts the server's
    /// DOM, and keyed resources start with the data in the page's nwui-state script.
    /// </summary>
    [JSExport("start")]
    public static void Start(string origin)
    {
        // One QueryClient for the app: readers of a query share one load, and the first mount takes the server's results.
        var services = new Services()
            .Add<IQuoteSource>(new HttpQuoteSource(new HttpClient { BaseAddress = new Uri(origin + "/") }))
            .Add(new QueryClient());
        BrowserApp.Start(new AppRoot(), services, "#app");
    }

    /// <summary>Quotes from the server's /api/quotes, for client-side navigation to /quotes.</summary>
    private sealed class HttpQuoteSource(HttpClient http) : IQuoteSource
    {
        public async Task<string[]> GetQuotesAsync(CancellationToken ct)
        {
            using var response = await http.GetAsync("api/quotes", ct);
            response.EnsureSuccessStatusCode();
            return QuoteStore.Deserialize(await response.Content.ReadAsStringAsync(ct));
        }

        public async Task<string[]> SearchAsync(string term, CancellationToken ct)
        {
            using var response = await http.GetAsync("api/quotes/search?term=" + Uri.EscapeDataString(term), ct);
            response.EnsureSuccessStatusCode();
            return QuoteStore.Deserialize(await response.Content.ReadAsStringAsync(ct));
        }
    }
}
