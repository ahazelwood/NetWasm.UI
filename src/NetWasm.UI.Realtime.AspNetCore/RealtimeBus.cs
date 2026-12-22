using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// The backplane: every published event goes through it to every server node, and each node delivers it to its own
/// connections. In memory (one node) by default; implement it over Redis, a message broker or a database to run more
/// nodes (<c>UseBus</c>). A bus must carry all of <see cref="RealtimeMessage"/>'s properties, the partition included.
/// </summary>
public interface IRealtimeBus
{
    /// <summary>Sends <paramref name="message"/> to every node, this one included.</summary>
    /// <param name="message">The event.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken);

    /// <summary>Calls <paramref name="handler"/> with every message any node publishes, until the result is disposed.</summary>
    /// <param name="handler">Delivers a message to this node's connections.</param>
    IDisposable Subscribe(Action<RealtimeMessage> handler);
}

/// <summary>The default <see cref="IRealtimeBus"/>: one server node, no serialization.</summary>
public sealed class InMemoryRealtimeBus : IRealtimeBus
{
    private Action<RealtimeMessage>[] handlers = Array.Empty<Action<RealtimeMessage>>();

    /// <inheritdoc/>
    public ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken)
    {
        if (message is null)
        {
            throw new ArgumentNullException(nameof(message));
        }

        foreach (var handler in Volatile.Read(ref handlers))
        {
            handler(message);
        }

        return default;
    }

    /// <inheritdoc/>
    public IDisposable Subscribe(Action<RealtimeMessage> handler)
    {
        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        Update(list => [.. list, handler]);
        return new Subscription(this, handler);
    }

    private void Update(Func<Action<RealtimeMessage>[], Action<RealtimeMessage>[]> change)
    {
        while (true)
        {
            var current = Volatile.Read(ref handlers);
            if (Interlocked.CompareExchange(ref handlers, change(current), current) == current)
            {
                return;
            }
        }
    }

    private sealed class Subscription(InMemoryRealtimeBus bus, Action<RealtimeMessage> handler) : IDisposable
    {
        public void Dispose() => bus.Update(list => Array.FindAll(list, h => h != handler));
    }
}

/// <summary>
/// A published event on its way to the connections, as an <see cref="IRealtimeBus"/> carries it: the event ID and
/// signature, the partition and audience, the connection to skip, and the event encoded in MessagePack.
/// </summary>
public sealed class RealtimeMessage
{
    private readonly RealtimeEventType? type;
    private object? value;
    private byte[]? payload;
    private string? json;
    private string? messagePack;

    /// <summary>A message a bus received from another node.</summary>
    /// <param name="eventId">The event ID.</param>
    /// <param name="signature">The event signature.</param>
    /// <param name="partition">The partition; <c>null</c> without partitions.</param>
    /// <param name="audience">The audience in the partition (never <see cref="AudienceKinds.Partition"/>).</param>
    /// <param name="excludeConnection">The connection to skip, or <c>null</c>.</param>
    /// <param name="payload">The event in MessagePack.</param>
    public RealtimeMessage(string eventId, string signature, string? partition, Audience audience, string? excludeConnection, byte[] payload)
    {
        EventId = eventId ?? throw new ArgumentNullException(nameof(eventId));
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
        Partition = partition;
        Audience = audience;
        ExcludeConnection = excludeConnection;
        this.payload = payload ?? throw new ArgumentNullException(nameof(payload));
    }

    internal RealtimeMessage(RealtimeEventType type, object value, string? partition, Audience audience, string? excludeConnection)
    {
        this.type = type;
        this.value = value;
        EventId = type.Id;
        Signature = type.Signature;
        Partition = partition;
        Audience = audience;
        ExcludeConnection = excludeConnection;
    }

    /// <summary>The event ID.</summary>
    public string EventId { get; }

    /// <summary>The event signature.</summary>
    public string Signature { get; }

    /// <summary>The partition the event stays in; <c>null</c> without partitions.</summary>
    public string? Partition { get; }

    /// <summary>Who receives it in the partition: all, a user or a group.</summary>
    public Audience Audience { get; }

    /// <summary>The connection to skip (the sender's), or <c>null</c>.</summary>
    public string? ExcludeConnection { get; }

    /// <summary>The event in MessagePack, encoded on first use.</summary>
    public byte[] Payload => payload ??= type!.Encode(value!, ServerFormat.MessagePack)!;

    // The envelope for connections in the format, built once per node and format. Null for an event this node does not know.
    internal string? Envelope(RealtimeEventType? known, ServerFormat format)
    {
        var t = type ?? known;
        if (t is null)
        {
            return null;
        }

        if (format == ServerFormat.MessagePack)
        {
            return messagePack ??= RealtimeEventType.Envelope(EventId, Signature, Convert.ToBase64String(Payload));
        }

        if (json is null)
        {
            value ??= t.Decode(payload, ServerFormat.MessagePack);
            json = RealtimeEventType.Envelope(EventId, Signature, t.ToTransfer(value, ServerFormat.Json));
        }

        return json;
    }
}

/// <summary>
/// One open realtime connection (one browser app), as a transport creates it. <see cref="RealtimeHub.AttachAsync"/> makes it
/// receive events.
/// </summary>
public abstract class RealtimeConnection
{
    private readonly object gate = new();
    private HashSet<string>? groups;

    /// <summary>Creates the connection.</summary>
    /// <param name="id">A unique, unguessable ID (<see cref="RealtimeHub.NewConnectionId"/>).</param>
    /// <param name="user">The signed-in user.</param>
    /// <param name="userId">The user ID that <c>Audience.User</c> matches, or <c>null</c>.</param>
    /// <param name="partition">The partition, or <c>null</c> without partitions.</param>
    /// <param name="format">The format the app asked for.</param>
    protected RealtimeConnection(string id, ClaimsPrincipal user, string? userId, string? partition, ServerFormat format)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        User = user ?? throw new ArgumentNullException(nameof(user));
        UserId = userId;
        Partition = partition;
        Format = format;
    }

    /// <summary>The connection ID; the app sends it with publishes as <c>NwUi-Realtime-Connection</c>.</summary>
    public string Id { get; }

    /// <summary>The user who connected.</summary>
    public ClaimsPrincipal User { get; }

    /// <summary>The user ID, or <c>null</c> for an anonymous connection.</summary>
    public string? UserId { get; }

    /// <summary>The partition, or <c>null</c> without partitions.</summary>
    public string? Partition { get; }

    /// <summary>The payload format of <see cref="TrySend"/>'s envelopes.</summary>
    public ServerFormat Format { get; }

    /// <summary>
    /// Queues an envelope (<c>id|signature|payload</c>) for the app, without waiting. Returns <c>false</c> when the
    /// connection is closed or its buffer is full, in which case the transport should close it so the app reconnects.
    /// </summary>
    /// <param name="envelope">The envelope.</param>
    public abstract bool TrySend(string envelope);

    internal bool InGroup(string group)
    {
        lock (gate)
        {
            return groups is not null && groups.Contains(group);
        }
    }

    internal bool Join(string group)
    {
        lock (gate)
        {
            return (groups ??= new(StringComparer.Ordinal)).Add(group);
        }
    }

    internal bool Leave(string group)
    {
        lock (gate)
        {
            return groups is not null && groups.Remove(group);
        }
    }
}
