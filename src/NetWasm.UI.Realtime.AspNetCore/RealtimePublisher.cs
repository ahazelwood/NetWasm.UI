using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace NetWasm.UI.Realtime;

/// <summary>
/// Publishes realtime events to browser apps from server code: a server function, a controller, a background service.
/// Events stay in the partition of the request being handled (<c>PartitionBy</c>); use <see cref="InPartition"/> or
/// <c>Audience.Partition(id)</c> to publish elsewhere, for example from a background service.
/// </summary>
public interface IRealtimePublisher
{
    /// <summary>
    /// Publishes <paramref name="value"/> to <paramref name="to"/>. Delivery is at most once: connections that are not
    /// open now miss it, and see <c>RealtimeReconnected</c> when they come back.
    /// </summary>
    /// <typeparam name="T">The event type; it must implement <see cref="IRealtimeEvent"/> and be known to the server's <c>AddRealtime</c>.</typeparam>
    /// <param name="value">The event.</param>
    /// <param name="to">The audience; <see cref="Audience.All"/> by default.</param>
    /// <param name="cancellationToken">Cancels a backplane send.</param>
    ValueTask PublishAsync<T>(T value, Audience to = default, CancellationToken cancellationToken = default)
        where T : IRealtimeEvent;

    /// <summary>A publisher whose events go to <paramref name="partition"/> instead of the current request's.</summary>
    /// <param name="partition">The partition, for example a tenant ID.</param>
    IRealtimePublisher InPartition(string partition);
}

internal sealed class RealtimePublisher : IRealtimePublisher
{
    private readonly RealtimeHub hub;
    private readonly IHttpContextAccessor? accessor;
    private readonly string? partition;

    public RealtimePublisher(RealtimeHub hub, IHttpContextAccessor? accessor, string? partition = null)
    {
        this.hub = hub;
        this.accessor = accessor;
        this.partition = partition;
    }

    public ValueTask PublishAsync<T>(T value, Audience to = default, CancellationToken cancellationToken = default)
        where T : IRealtimeEvent
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var type = hub.Find(typeof(T))
            ?? throw new ArgumentException($"{typeof(T).FullName} is not a realtime event of this app: it must implement IRealtimeEvent and be visible to the project that calls AddRealtime.", nameof(value));
        var context = accessor?.HttpContext;
        string? target;
        if (to.Kind == AudienceKinds.Partition)
        {
            if (!hub.IsPartitioned)
            {
                throw new InvalidOperationException("Audience.Partition needs PartitionBy in the server's AddRealtime.");
            }

            target = to.Value;
            to = Audience.All;
        }
        else if (!hub.IsPartitioned)
        {
            target = null;
        }
        else
        {
            target = partition ?? (context is null ? null : hub.PartitionOf(context))
                ?? throw new InvalidOperationException("Connections are partitioned (PartitionBy) and this request has no partition: publish with InPartition(id) or Audience.Partition(id).");
        }

        // A server function that publishes on behalf of an app's call skips that app, which updated itself already.
        var exclude = hub.Options.IncludeSelf || context is null ? null : RealtimeHub.ConnectionIdOf(context);
        return hub.Bus.PublishAsync(new RealtimeMessage(type, value, target, to, exclude), cancellationToken);
    }

    public IRealtimePublisher InPartition(string partition)
    {
        if (string.IsNullOrEmpty(partition))
        {
            throw new ArgumentException("The partition must not be empty.", nameof(partition));
        }

        if (!hub.IsPartitioned)
        {
            throw new InvalidOperationException("InPartition needs PartitionBy in the server's AddRealtime.");
        }

        return new RealtimePublisher(hub, accessor, partition);
    }
}
