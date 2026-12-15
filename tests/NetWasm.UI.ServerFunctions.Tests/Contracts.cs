using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NetWasm.UI.ServerFunctions.Tests;

internal sealed record WeatherForecast(DateOnly Date, int TemperatureC, string Summary);

internal sealed record Order(int Id, string Customer, long Total, bool? Paid, string? Note);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
[JsonSerializable(typeof(Order))]
[JsonSerializable(typeof(Order[]))]
[JsonSerializable(typeof(string))]
internal sealed partial class ApiJson : JsonSerializerContext;

[ServerContract(typeof(ApiJson))]
internal interface IWeatherApi
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken cancellationToken);
}

[ServerContract(typeof(ApiJson))]
internal interface IOrdersApi
{
    [Query("orders.get.v1", Path = "/api/orders/{id}")]
    Task<Order?> GetAsync(int id, CancellationToken cancellationToken);

    [Query("orders.search.v1")]
    Task<Order[]> SearchAsync(
        [Required, StringLength(40, MinimumLength = 2)] string customer,
        [Range(1, 50)] int take,
        long? minTotal,
        bool? paid,
        string? note,
        CancellationToken cancellationToken);

    [Query("orders.fail.v1")]
    Task<Order[]> FailAsync(string mode, CancellationToken cancellationToken);
}

[ServerContract(typeof(ApiJson))]
internal interface IProfileApi
{
    [Query("profile.name.v1")]
    Task<string> GetNameAsync(CancellationToken cancellationToken);
}

/// <summary>What the implementations saw: invocation counts and cancellation.</summary>
internal sealed class Calls
{
    private readonly Dictionary<string, int> counts = new();

    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int this[string method]
    {
        get
        {
            lock (counts)
            {
                return counts.GetValueOrDefault(method);
            }
        }
    }

    public void Add(string method)
    {
        lock (counts)
        {
            counts[method] = counts.GetValueOrDefault(method) + 1;
        }
    }
}

internal sealed class WeatherApi(Calls calls) : IWeatherApi
{
    public static readonly WeatherForecast[] Forecast =
    [
        new(new DateOnly(2026, 1, 1), 21, "Mild"),
        new(new DateOnly(2026, 1, 2), -3, "Freezing"),
    ];

    public Task<WeatherForecast[]> GetForecastAsync(CancellationToken cancellationToken)
    {
        calls.Add(nameof(GetForecastAsync));
        return Task.FromResult(Forecast);
    }
}

internal sealed class OrdersApi(Calls calls) : IOrdersApi
{
    public Task<Order?> GetAsync(int id, CancellationToken cancellationToken)
    {
        calls.Add(nameof(GetAsync));
        return Task.FromResult(id == 0 ? null : new Order(id, "Ada", id * 100L, true, null));
    }

    public Task<Order[]> SearchAsync(string customer, int take, long? minTotal, bool? paid, string? note, CancellationToken cancellationToken)
    {
        calls.Add(nameof(SearchAsync));
        return Task.FromResult(Enumerable.Range(1, take).Select(i => new Order(i, customer, minTotal ?? -1, paid, note)).ToArray());
    }

    public async Task<Order[]> FailAsync(string mode, CancellationToken cancellationToken)
    {
        calls.Add(nameof(FailAsync));
        switch (mode)
        {
            case "secret":
                throw new InvalidOperationException("Server=db;Password=hunter2");
            case "notfound":
                throw new ServerFunctionException(ServerFunctionError.NotFound, "No such order.");
            case "slow":
                calls.Started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    calls.Cancelled.TrySetResult();
                    throw;
                }

                return [];
            default:
                return [];
        }
    }
}

internal sealed class ProfileApi(Calls calls, IHttpContextAccessor accessor) : IProfileApi
{
    public Task<string> GetNameAsync(CancellationToken cancellationToken)
    {
        calls.Add(nameof(GetNameAsync));
        return Task.FromResult(accessor.HttpContext!.User.Identity!.Name!);
    }
}
