using Microsoft.AspNetCore.Http;
using NetWasm.UI.ServerFunctions.Realtime;

namespace NetWasm.UI.ServerFunctions.Realtime.Tests;

internal sealed record Order(int Id, string Status, int Version);

/// <summary>Orders per tenant: queries, and commands that invalidate them with each broadcast audience.</summary>
internal interface IOrdersApi : IServerContract
{
    [Query]
    Task<Order[]> ListAsync(CancellationToken cancellationToken);

    [Query]
    Task<Order?> GetAsync(int id, CancellationToken cancellationToken);

    [Invalidates(nameof(ListAsync), nameof(GetAsync))]
    Task<Order> SaveAsync(int id, string status, CancellationToken cancellationToken);

    [Invalidates(nameof(ListAsync))]
    [BroadcastInvalidations(InvalidationAudience.User)]
    Task StarAsync(int id, CancellationToken cancellationToken);

    [Invalidates(nameof(ListAsync))]
    [BroadcastInvalidations(InvalidationAudience.None)]
    Task TouchAsync(CancellationToken cancellationToken);
}

/// <summary>The orders of every tenant, and how often each operation ran.</summary>
internal sealed class OrderStore
{
    private readonly Dictionary<string, Dictionary<int, Order>> tenants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> calls = new(StringComparer.Ordinal);

    public int Calls(string operation)
    {
        lock (calls)
        {
            return calls.GetValueOrDefault(operation);
        }
    }

    public void Count(string operation)
    {
        lock (calls)
        {
            calls[operation] = calls.GetValueOrDefault(operation) + 1;
        }
    }

    public Dictionary<int, Order> Of(string tenant)
    {
        lock (tenants)
        {
            if (!tenants.TryGetValue(tenant, out var orders))
            {
                orders = new Dictionary<int, Order> { [1] = new(1, "new", 1), [2] = new(2, "new", 1) };
                tenants[tenant] = orders;
            }

            return orders;
        }
    }

    public Order Save(string tenant, int id, string status)
    {
        var orders = Of(tenant);
        lock (orders)
        {
            var order = orders.TryGetValue(id, out var old) ? old with { Status = status, Version = old.Version + 1 } : new Order(id, status, 1);
            orders[id] = order;
            return order;
        }
    }
}

internal sealed class OrdersApi(OrderStore store, IHttpContextAccessor http) : IOrdersApi
{
    private string Tenant => http.HttpContext?.User.FindFirst("tenant")?.Value ?? "";

    public Task<Order[]> ListAsync(CancellationToken cancellationToken)
    {
        store.Count(nameof(ListAsync));
        var orders = store.Of(Tenant);
        lock (orders)
        {
            return Task.FromResult(orders.Values.OrderBy(static o => o.Id).ToArray());
        }
    }

    public Task<Order?> GetAsync(int id, CancellationToken cancellationToken)
    {
        store.Count(nameof(GetAsync));
        var orders = store.Of(Tenant);
        lock (orders)
        {
            return Task.FromResult(orders.GetValueOrDefault(id));
        }
    }

    public Task<Order> SaveAsync(int id, string status, CancellationToken cancellationToken) =>
        status.Length == 0 ? throw new ServerConflictException("A status is required.") : Task.FromResult(store.Save(Tenant, id, status));

    public Task StarAsync(int id, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task TouchAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
