using System.Text.Json;
using System.Text.Json.Serialization;
using NwUiApp.Shared;

namespace NwUiApp.Server;

/// <summary>
/// The weather page's data, on the server: weather.json, read once and kept in memory. Program.cs registers it as the
/// server's IWeatherApi: the browser's <c>GET /api/weatherforecast</c> calls it, and so does a server render (--ssr).
/// </summary>
public sealed partial class WeatherStore(ILogger<WeatherStore> logger) : IWeatherApi
{
    private static readonly string DataFile = Path.Combine(AppContext.BaseDirectory, "weather.json");

    // One read for the whole process, started by the first call. A failed read is replaced, so the next call retries.
    private static Lazy<Task<WeatherForecast[]>> file = new(ReadAsync);

    public async Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        Reading(logger);

        // A cancelled caller stops waiting; the shared read goes on for the others.
        var cached = await Load().WaitAsync(ct);

        // Copies, so callers never see or change the cached objects. The file holds the next days in order; the dates
        // start tomorrow.
        var day = DateTime.UtcNow.Date;
        var forecasts = new WeatherForecast[cached.Length];
        for (var i = 0; i < cached.Length; i++)
        {
            forecasts[i] = new WeatherForecast
            {
                Date = day = day.AddDays(1),
                TemperatureC = cached[i].TemperatureC,
                Summary = cached[i].Summary,
            };
        }

        return forecasts;
    }

    private static Task<WeatherForecast[]> Load()
    {
        var current = Volatile.Read(ref file);
        var read = current.Value;
        if (read.IsFaulted)
        {
            Interlocked.CompareExchange(ref file, new(ReadAsync), current);
        }

        return read;
    }

    private static async Task<WeatherForecast[]> ReadAsync()
    {
        await using var stream = new FileStream(DataFile, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        return await JsonSerializer.DeserializeAsync(stream, StoreJson.Default.WeatherForecastArray) ?? [];
    }

    [LoggerMessage(LogLevel.Debug, "Reading the forecast.")]
    private static partial void Reading(ILogger logger);
}

/// <summary>Reads weather.json without reflection, so the server can be trimmed or published with native AOT.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
internal sealed partial class StoreJson : JsonSerializerContext
{
}
