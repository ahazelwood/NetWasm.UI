using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Hosted.Shared;
using NetWasm.Browser;

namespace Hosted.Client;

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