using System.Text.Json;
#if (!ssr)
using System.Text.Json.Serialization;
#endif
using System.Threading;
using System.Threading.Tasks;
using NetWasm.Browser;
using NwUiApp.Shared;

namespace NwUiApp.Client;

#if (ssr)
/// <summary>The weather page's data in the browser: the server's API. Only used after the first page, which comes with its data.</summary>
public sealed class HttpWeatherApi(IFetchClient fetch, string baseUri) : IWeatherApi
{
    public async Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        using var response = await fetch.SendAsync(FetchRequest.Get(baseUri + "api/weatherforecast"), ct);
        response.EnsureSuccessStatusCode();
        return ApiJson.Deserialize(await response.ReadAsStringAsync(ct));
    }
}
#else
/// <summary>System.Text.Json source generation: NetWasm has no reflection-based serializer.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
public sealed partial class ApiJson : JsonSerializerContext
{
}

/// <summary>The server's API, called with the browser's fetch.</summary>
public sealed class WeatherApi(IFetchClient fetch, string baseUri)
{
    public async Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        using var response = await fetch.SendAsync(FetchRequest.Get(baseUri + "api/weatherforecast"), ct);
        response.EnsureSuccessStatusCode();
        var json = await response.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize(json, ApiJson.Default.WeatherForecastArray) ?? [];
    }
}
#endif