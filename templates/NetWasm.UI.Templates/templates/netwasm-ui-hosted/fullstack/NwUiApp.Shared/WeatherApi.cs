using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace NwUiApp.Shared;

/// <summary>
/// Where the weather page gets its data: a Server Functions contract. The server implements it (WeatherStore in
/// NwUiApp.Server) and maps it to <c>GET /api/weatherforecast</c>; the browser gets a generated client for that
/// endpoint, and the page a generated query (<c>Api.GetForecastQuery()</c>). A server render reads the store directly
/// and sends the result with the page (<c>Transfer</c>), so hydrating calls nothing.
/// </summary>
[ServerContract(typeof(ApiJson))]
public interface IWeatherApi
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);
}

/// <summary>
/// The JSON of <c>/api/weatherforecast</c> and of the page's transfer state. System.Text.Json source generation:
/// NetWasm has no reflection-based serializer.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
public sealed partial class ApiJson : JsonSerializerContext
{
}
