using NetWasm.UI;
using Ssr.App;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/api/quotes", () => Results.Text(QuoteStore.Serialize(QuoteStore.All)));
app.MapGet("/api/quotes/search", (string term) => Results.Text(QuoteStore.Serialize(QuoteStore.Search(term))));
app.MapFallback("/api/{**path}", () => Results.NotFound());

// Every page path renders AppRoot on the server into #app of the client's index.html, with the quotes the page loaded
// as transfer state. The browser app hydrates it.
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (_, options) => options.Services = new Services().Add<IQuoteSource>(new QuoteStore()));

app.Run();
