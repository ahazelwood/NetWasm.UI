using System;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Data;
using NetWasm.UI.Realtime;

namespace NetWasm.UI.ServerFunctions.Realtime;

/// <summary>
/// Pushes query invalidations to browser apps from server code that is not a command: a background job, a webhook, a
/// command whose audience depends on the data. Apps that read the queries load them again
/// (<see cref="ServerInvalidated"/>). Registered by <c>services.AddServerInvalidation()</c>.
/// <code>
/// await invalidator.InvalidateAsync(OrdersApiOperations.GetOrders.Id);
/// await invalidator.InPartition(tenantId).InvalidateAsync(OrdersApiQueries.GetOrderKey(42));
/// </code>
/// </summary>
/// <remarks>
/// Like every realtime publish, invalidations stay in the partition of the request being handled (<c>PartitionBy</c>);
/// without a request (a background job) use <see cref="InPartition"/> or <c>Audience.Partition(id)</c>. Inside a
/// server function call the calling app is skipped: it invalidates its own <c>[Invalidates]</c> queries itself.
/// </remarks>
public interface IServerInvalidator
{
    /// <summary>Makes the apps in <paramref name="to"/> load every key of the query <paramref name="operation"/> again.</summary>
    /// <param name="operation">The query's operation ID (<c>OrdersApiOperations.GetOrders.Id</c>).</param>
    /// <param name="to">The audience; <see cref="Audience.All"/> (in the partition) by default.</param>
    /// <param name="cancellationToken">Cancels a backplane send.</param>
    ValueTask InvalidateAsync(string operation, Audience to = default, CancellationToken cancellationToken = default);

    /// <summary>Makes the apps in <paramref name="to"/> load one key of a query again: <c>OrdersApiQueries.GetOrderKey(42)</c>.</summary>
    /// <param name="key">The query key, from the generated <c>…Key</c> helpers.</param>
    /// <param name="to">The audience; <see cref="Audience.All"/> (in the partition) by default.</param>
    /// <param name="cancellationToken">Cancels a backplane send.</param>
    ValueTask InvalidateAsync(QueryKey key, Audience to = default, CancellationToken cancellationToken = default);

    /// <summary>An invalidator whose invalidations go to <paramref name="partition"/> instead of the current request's.</summary>
    /// <param name="partition">The partition, for example a tenant ID.</param>
    IServerInvalidator InPartition(string partition);
}

internal sealed class ServerInvalidator(IRealtimePublisher publisher) : IServerInvalidator
{
    public ValueTask InvalidateAsync(string operation, Audience to = default, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(operation))
        {
            throw new ArgumentException("The operation ID must not be empty.", nameof(operation));
        }

        return publisher.PublishAsync(new ServerInvalidated(operation, null), to, cancellationToken);
    }

    public ValueTask InvalidateAsync(QueryKey key, Audience to = default, CancellationToken cancellationToken = default)
    {
        if (!key.IsValid)
        {
            throw new ArgumentException("The query key is empty (default).", nameof(key));
        }

        return publisher.PublishAsync(new ServerInvalidated(key.Operation, key.ToString()), to, cancellationToken);
    }

    public IServerInvalidator InPartition(string partition) => new ServerInvalidator(publisher.InPartition(partition));
}
