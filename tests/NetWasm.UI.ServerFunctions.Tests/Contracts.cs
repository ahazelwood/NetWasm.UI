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

internal interface IWeatherApi : IServerContract
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken cancellationToken);
}

internal interface IOrdersApi : IServerContract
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

internal interface IProfileApi : IServerContract
{
    [Query("profile.name.v1")]
    Task<string> GetNameAsync(CancellationToken cancellationToken);
}

internal enum NoteKind
{
    Plain,
    Todo,
}

internal sealed record Note(int Id, string Text, NoteKind Kind, int Version);

/// <summary>A query filter: flattened into the query string (<c>?text=a&amp;take=10&amp;kind=1</c>).</summary>
internal sealed class NoteFilter
{
    public string? Text { get; set; }

    public int Take { get; set; } = 10;

    public NoteKind? Kind { get; set; }

    public DateTime? Since { get; set; }
}

internal sealed record EditNote([Required, StringLength(20, MinimumLength = 1)] string Text, NoteKind Kind, int Version, NoteTag[]? Tags = null);

internal sealed record NoteTag([StringLength(5)] string Name);

/// <summary>Writes: commands with bodies, every method, invalidation and conflicts. Default IDs (<c>notes-api.*</c>).</summary>
internal interface INotesApi : IServerContract
{
    [Query]
    Task<Note[]> ListAsync(NoteFilter filter, CancellationToken cancellationToken);

    [Query(Path = "/api/notes/{id}")]
    ValueTask<Note?> GetAsync(int id, CancellationToken cancellationToken);

    [Invalidates(nameof(ListAsync))]
    Task<Note> CreateAsync(EditNote note, CancellationToken cancellationToken);

    [Command(Method = ServerMethod.Put, Path = "/api/notes/{id}", Invalidates = [nameof(ListAsync), nameof(GetAsync)])]
    Task<Note> UpdateAsync(int id, EditNote note, CancellationToken cancellationToken);

    [Command(Method = ServerMethod.Patch)]
    Task<string> RenameAsync(int id, string text, Guid tag, CancellationToken cancellationToken);

    [Command(Method = ServerMethod.Delete, Path = "/api/notes/{id}")]
    [Invalidates(nameof(ListAsync), nameof(GetAsync))]
    [Invalidates(typeof(IWeatherApi))]
    ValueTask DeleteAsync(int id, CancellationToken cancellationToken);

    Task ClearAsync(CancellationToken cancellationToken);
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

/// <summary>Notes in memory, with a version per note for optimistic concurrency.</summary>
internal sealed class NotesApi(Calls calls) : INotesApi
{
    private readonly Dictionary<int, Note> notes = new() { [1] = new Note(1, "Milk", NoteKind.Todo, 1) };

    public Task<Note[]> ListAsync(NoteFilter filter, CancellationToken cancellationToken)
    {
        calls.Add(nameof(ListAsync));
        lock (notes)
        {
            return Task.FromResult(notes.Values
                .Where(n => (filter.Text is null || n.Text.Contains(filter.Text, StringComparison.Ordinal)) && (filter.Kind is null || n.Kind == filter.Kind))
                .OrderBy(static n => n.Id)
                .Take(filter.Take)
                .ToArray());
        }
    }

    public ValueTask<Note?> GetAsync(int id, CancellationToken cancellationToken)
    {
        calls.Add(nameof(GetAsync));
        lock (notes)
        {
            return new(notes.GetValueOrDefault(id));
        }
    }

    public Task<Note> CreateAsync(EditNote note, CancellationToken cancellationToken)
    {
        calls.Add(nameof(CreateAsync));
        lock (notes)
        {
            var created = new Note(notes.Count == 0 ? 1 : notes.Keys.Max() + 1, note.Text, note.Kind, 1);
            notes[created.Id] = created;
            return Task.FromResult(created);
        }
    }

    public Task<Note> UpdateAsync(int id, EditNote note, CancellationToken cancellationToken)
    {
        calls.Add(nameof(UpdateAsync));
        lock (notes)
        {
            if (!notes.TryGetValue(id, out var current))
            {
                throw new ServerFunctionException(ServerFunctionError.NotFound, "No such note.");
            }

            if (current.Version != note.Version)
            {
                throw new ServerConflictException("Someone else changed this note. Reload it to see their changes.");
            }

            var updated = current with { Text = note.Text, Kind = note.Kind, Version = current.Version + 1 };
            notes[id] = updated;
            return Task.FromResult(updated);
        }
    }

    public Task<string> RenameAsync(int id, string text, Guid tag, CancellationToken cancellationToken)
    {
        calls.Add(nameof(RenameAsync));
        return Task.FromResult(id + ":" + text + ":" + tag.ToString("N"));
    }

    public ValueTask DeleteAsync(int id, CancellationToken cancellationToken)
    {
        calls.Add(nameof(DeleteAsync));
        lock (notes)
        {
            notes.Remove(id);
        }

        return default;
    }

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        calls.Add(nameof(ClearAsync));
        lock (notes)
        {
            notes.Clear();
        }

        return Task.CompletedTask;
    }
}