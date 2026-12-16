using CartApp.Server;
using CartApp.Shared;

var builder = WebApplication.CreateBuilder(args);

// One cart per request: a server render never shares one between users.
builder.Services.AddScoped<CartStore>();
builder.Services.AddServerService<IProductService, ProductCatalog>(options => options.AllowAnonymous());
builder.Services.AddNetWasmUI();

var app = builder.Build();

app.MapServerFunctions();
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapNetWasmUI<AppRoot>();

app.Run();
