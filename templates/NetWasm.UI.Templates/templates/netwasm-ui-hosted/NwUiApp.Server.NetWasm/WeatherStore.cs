using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NwUiApp.Shared;

namespace NwUiApp.Server;

/// <summary>
/// The weather page's data, on the server: weather.json, embedded in the component (a wasi:http component has no files
/// next to it), read once and kept in memory. ServiceExports.cs registers it as the server's IWeatherApi: the browser's
/// <c>GET /api/weatherforecast</c> calls it, and so does a server render (--ssr).
/// </summary>
public sealed class WeatherStore : IWeatherApi
{
    private static WeatherForecast[]? cached;

    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        var forecast = cached ??= Read();

        // Copies, so callers never see or change the cached objects. The file holds the next days in order; the dates
        // start tomorrow.
        var day = DateTime.UtcNow.Date;
        var forecasts = new WeatherForecast[forecast.Length];
        for (var i = 0; i < forecast.Length; i++)
        {
            forecasts[i] = new WeatherForecast
            {
                Date = day = day.AddDays(1),
                TemperatureC = forecast[i].TemperatureC,
                Summary = forecast[i].Summary,
            };
        }

        return Task.FromResult(forecasts);
    }

    private static WeatherForecast[] Read()
    {
        using var stream = typeof(WeatherStore).Assembly.GetManifestResourceStream("weather.json")!;
        return JsonSerializer.Deserialize(stream, StoreJson.Default.WeatherForecastArray) ?? [];
    }
}

/// <summary>Reads weather.json without reflection: NetWasm has no reflection-based serializer.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
internal sealed partial class StoreJson : JsonSerializerContext
{
}
