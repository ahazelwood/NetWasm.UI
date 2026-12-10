using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasmApp.Shared;

/// <summary>
/// Where the weather page gets its data. The server reads it directly (<see cref="WeatherStore"/>); the browser asks the
/// server's <c>/api/weatherforecast</c> — but only on client-side navigation: after a server render, the data comes
/// with the page.
/// </summary>
public interface IWeatherApi
{
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);
}

/// <summary>The data, in the server.</summary>
public sealed class WeatherStore : IWeatherApi
{
    private static readonly string[] Summaries =
        ["Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"];

    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct) => Task.FromResult(Forecast());

    public static WeatherForecast[] Forecast() =>
        Enumerable.Range(1, 5).Select(i => new WeatherForecast
        {
            Date = DateTime.UtcNow.Date.AddDays(i),
            TemperatureC = Random.Shared.Next(-20, 55),
            Summary = Summaries[Random.Shared.Next(Summaries.Length)],
        }).ToArray();
}

/// <summary>
/// The JSON of <c>/api/weatherforecast</c> and of the page's transfer state. System.Text.Json source generation:
/// NetWasm has no reflection-based serializer.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
public sealed partial class ApiJson : JsonSerializerContext
{
    public static string Serialize(WeatherForecast[] forecasts) =>
        JsonSerializer.Serialize(forecasts, Default.WeatherForecastArray);

    public static WeatherForecast[] Deserialize(string json) =>
        JsonSerializer.Deserialize(json, Default.WeatherForecastArray) ?? [];
}