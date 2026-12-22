using NetWasm.UI;
using NetWasm.UI.ServerFunctions;
using Ssr.App;

var builder = WebApplication.CreateBuilder(args);

// IQuoteApi on the server is QuoteStore, behind the guard Server Functions puts in front of every call: from a page's
// server render and from the browser's GET /api/quotes. Anyone may read the quotes.
builder.Services.AddServerService<IQuoteApi, QuoteStore>(options => options.AllowAnonymous());

var app = builder.Build();

// IQuoteApi's endpoints, generated from the contract: GET /api/quotes and GET /api/quotes/search?term=….
app.MapServerFunctions();
app.MapFallback("/api/{**path}", () => Results.NotFound());

// Every page path renders AppRoot on the server into #app of the client's index.html, with the quotes the page loaded
// as transfer state. Components get the request's guarded IQuoteApi. The browser app hydrates it.
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (context, options) => options.Services = new Services()
        .Add(context.RequestServices.GetRequiredService<IQuoteApi>()));

app.Run();