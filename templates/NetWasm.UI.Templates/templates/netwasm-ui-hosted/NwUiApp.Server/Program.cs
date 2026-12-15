#if (fullstack)
using NwUiApp.Server;
#elif (ssr)
using NetWasm.UI;
#endif
using NwUiApp.Shared;
using Microsoft.AspNetCore.ResponseCompression;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["text/javascript", "application/wasm"]);
});
#if (fullstack)

#if (ssr)
// IWeatherApi on the server is WeatherStore, behind the guard Server Functions puts in front of every call: from the
// page's server render and from the browser's GET /api/weatherforecast. Anyone may read the forecast.
#else
// IWeatherApi on the server is WeatherStore, behind the guard Server Functions puts in front of every call to the
// browser's GET /api/weatherforecast. Anyone may read the forecast.
#endif
builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());
#if (ssr)

// Server rendering, with a limit on concurrent renders and a queue (AddNetWasmUI(options => ...) sets them).
builder.Services.AddNetWasmUI();
#endif
#endif

var app = builder.Build();
#if (fullstack)

// Served under a path behind a proxy (https://example.com/weather-app/): run with --PathBase /weather-app.
if (app.Configuration["PathBase"] is { Length: > 0 } pathBase)
{
    app.UsePathBase(pathBase);
    app.UseRouting();
}
#endif

app.UseResponseCompression();

if (app.Environment.IsDevelopment())
{
    // Live reload: a change in the client rebuilds it and reloads the browser, keeping signal and form state.
    app.UseNetWasmUIDevServer();
}

#if (fullstack)
// IWeatherApi's endpoint, generated from the contract: GET /api/weatherforecast.
app.MapServerFunctions();

// Unknown API paths are 404s, not client routes.
app.MapFallback("/api/{**path}", () => Results.NotFound());

#if (ssr)
// The NetWasm.UI client (NetWasmUIClientProject in NwUiApp.Server.csproj): its files, and every other path rendered
// on the server — AppRoot from NwUiApp.Shared, into #app of the client's index.html, with the data the page loaded.
// Components resolve services from the request (@inject IWeatherApi gets WeatherStore). The browser app hydrates it.
app.MapNetWasmUI<AppRoot>();
#else
// The NetWasm.UI client (NetWasmUIClientProject in NwUiApp.Server.csproj): its files, and its index.html for every
// other path; the browser app renders the page and loads its data from the API.
app.MapNetWasmUI();
#endif
#elif (ssr)
app.MapGet("/api/weatherforecast", () => Results.Text(ApiJson.Serialize(WeatherStore.Forecast()), "application/json"));

// Unknown API paths are 404s, not client routes.
app.MapFallback("/api/{**path}", () => Results.NotFound());

// The NetWasm.UI client (NetWasmUIClientProject in NwUiApp.Server.csproj): its files, and every other path rendered
// on the server — AppRoot from NwUiApp.Shared, into #app of the client's index.html, with the data the page loaded.
// The browser app hydrates it.
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (_, options) => options.Services = new Services().Add<IWeatherApi>(new WeatherStore()));
#else
string[] summaries = ["Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"];

app.MapGet("/api/weatherforecast", () => Enumerable.Range(1, 5).Select(i => new WeatherForecast
{
    Date = DateTime.UtcNow.Date.AddDays(i),
    TemperatureC = Random.Shared.Next(-20, 55),
    Summary = summaries[Random.Shared.Next(summaries.Length)],
}).ToArray());

// Unknown API paths are 404s, not client routes.
app.MapFallback("/api/{**path}", () => Results.NotFound());

// The NetWasm.UI client (NetWasmUIClientProject in NwUiApp.Server.csproj): its files, and a page for every other path.
// The client prerenders its routes (see NwUiApp.Client.csproj), so /counter gets counter.html and shows content before
// the Wasm has loaded; other routes get the bare shell.html and render in the browser.
app.MapNetWasmUI();
#endif

app.Run();