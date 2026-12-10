using System.Net.Http;
using System.Text.Json;
#if (!ssr)
using System.Text.Json.Serialization;
#endif
using System.Threading;
using System.Threading.Tasks;
using NetWasmApp.Shared;

namespace NetWasmApp.Client;

#if (ssr)
/// <summary>The weather page's data in the browser: the server's API. Only used after the first page, which comes with its data.</summary>
public sealed class HttpWeatherApi(HttpClient http) : IWeatherApi
{
    public async Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync("api/weatherforecast", ct);
        response.EnsureSuccessStatusCode();
        return ApiJson.Deserialize(await response.Content.ReadAsStringAsync(ct));
    }
}
#else
/// <summary>System.Text.Json source generation: NetWasm has no reflection-based serializer.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
public sealed partial class ApiJson : JsonSerializerContext
{
}

public sealed class WeatherApi(HttpClient http)
{
    public async Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync("api/weatherforecast", ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize(json, ApiJson.Default.WeatherForecastArray) ?? [];
    }
}
#endif