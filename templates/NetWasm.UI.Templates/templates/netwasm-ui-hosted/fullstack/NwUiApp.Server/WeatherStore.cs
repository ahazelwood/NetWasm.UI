using System.Text.Json;
using NwUiApp.Shared;

namespace NwUiApp.Server;

/// <summary>
/// The weather page's data, on the server: a local read of weather.json. Program.cs registers it as the server's
/// IWeatherApi, so the page's server render and the browser's <c>GET /api/weatherforecast</c> both call it.
/// </summary>
public sealed partial class WeatherStore(ILogger<WeatherStore> logger) : IWeatherApi
{
    private static readonly string DataFile = Path.Combine(AppContext.BaseDirectory, "weather.json");

    public async Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        Reading(logger, DataFile);
        await using var stream = new FileStream(DataFile, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        var forecasts = await JsonSerializer.DeserializeAsync(stream, ApiJson.Default.WeatherForecastArray, ct) ?? [];

        // The file holds the next days in order; the dates start tomorrow.
        var day = DateTime.UtcNow.Date;
        foreach (var forecast in forecasts)
        {
            forecast.Date = day = day.AddDays(1);
        }

        return forecasts;
    }

    [LoggerMessage(LogLevel.Debug, "Reading the forecast from {File}.")]
    private static partial void Reading(ILogger logger, string file);
}
