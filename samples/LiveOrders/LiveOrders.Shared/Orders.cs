using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace LiveOrders.Shared;

/// <summary>An order. <see cref="Version"/> grows with every save, so a save from a stale form is refused.</summary>
public sealed record Order(int Id, string Customer, string Status, int Version);

/// <summary>
/// The orders: two queries and a command. With NwUi.ServerFunctions.Realtime on both sides, a successful
/// <see cref="SaveAsync"/> also refreshes <see cref="ListAsync"/> and <see cref="GetAsync"/> in every other browser.
/// </summary>
public interface IOrdersApi : IServerContract
{
    [Query]
    Task<Order[]> ListAsync(CancellationToken ct);

    [Query]
    Task<Order?> GetAsync(int id, CancellationToken ct);

    /// <summary>
    /// Sets the status of order <paramref name="id"/> if it is still at <paramref name="version"/>; otherwise someone
    /// else saved it first and the call fails with 409 (<see cref="ServerConflictException"/>).
    /// </summary>
    [Invalidates(nameof(ListAsync), nameof(GetAsync))]
    Task<Order> SaveAsync(int id, string status, int version, CancellationToken ct);
}

/// <summary>The orders, in memory on the server.</summary>
public sealed class OrderStore : IOrdersApi
{
    private static readonly Dictionary<int, Order> Orders = new()
    {
        [1] = new(1, "Ada", "new", 1),
        [2] = new(2, "Grace", "new", 1),
        [3] = new(3, "Linus", "new", 1),
    };

    public Task<Order[]> ListAsync(CancellationToken ct)
    {
        lock (Orders)
        {
            var list = new Order[Orders.Count];
            Orders.Values.CopyTo(list, 0);
            return Task.FromResult(list);
        }
    }

    public Task<Order?> GetAsync(int id, CancellationToken ct)
    {
        lock (Orders)
        {
            return Task.FromResult(Orders.TryGetValue(id, out var order) ? order : null);
        }
    }

    public Task<Order> SaveAsync(int id, string status, int version, CancellationToken ct)
    {
        lock (Orders)
        {
            if (!Orders.TryGetValue(id, out var order))
            {
                throw new ServerFunctionException(ServerFunctionError.NotFound, "No order " + id + ".");
            }

            // The form sends the version it shows: if someone saved in between, refuse instead of overwriting.
            if (order.Version != version)
            {
                throw new ServerConflictException("Order " + id + " was changed by someone else (now version " + order.Version + ").");
            }

            order = order with { Status = status, Version = version + 1 };
            Orders[id] = order;
            return Task.FromResult(order);
        }
    }
}
