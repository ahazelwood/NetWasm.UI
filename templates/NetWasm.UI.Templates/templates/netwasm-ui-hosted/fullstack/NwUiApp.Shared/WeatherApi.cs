using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace NwUiApp.Shared;

/// <summary>
/// Where the weather page gets its data: a Server Functions contract. The server implements it (WeatherStore in
/// NwUiApp.Server) and maps it to <c>GET /api/weatherforecast</c>; the browser gets a generated client for that
/// endpoint, and the page a generated query (<c>Api.GetForecastQuery()</c>). A server render reads the store directly
/// and sends the result with the page (<c>Transfer</c>), so hydrating calls nothing. The JSON is written by generated
/// code, from the plain WeatherForecast class: no JSON context, no reflection.
/// </summary>
public interface IWeatherApi : IServerContract
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);
}
