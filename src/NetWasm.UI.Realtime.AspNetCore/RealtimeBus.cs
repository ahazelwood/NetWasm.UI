using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// The backplane: every published event goes through it to every server node, and each node delivers it to its own
/// connections. In memory (one node) by default; implement it over Redis, a message broker or a database to run more
/// nodes (<c>UseBus</c>). Such a bus sends <see cref="RealtimeMessage.ToBytes"/> and hands the handler what
/// <see cref="RealtimeMessage.TryParse"/> makes of the bytes it receives.
/// </summary>
public interface IRealtimeBus
{
    /// <summary>Sends <paramref name="message"/> to every node, this one included.</summary>
    /// <param name="message">The event.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Calls <paramref name="handler"/> with every message any node publishes, until the result is disposed. Completes
    /// when the subscription is in place: a message published after that must reach the handler. Called once per node,
    /// when the app starts; if it fails, again when a browser app connects.
    /// </summary>
    /// <param name="handler">
    /// Delivers a message to this node's connections. It does not wait for them, and may be called from any thread; call
    /// it with one message at a time, in the order they were published, to keep events in order.
    /// </param>
    /// <param name="missed">
    /// Call it when messages may have been lost, such as after an outage of the broker, once the subscription works again.
    /// It closes this node's connections; their apps reconnect and refetch, as after any drop. Without it they would show
    /// old data until something else refetches it.
    /// </param>
    /// <param name="cancellationToken">Cancels the attempt to subscribe, not the subscription.</param>
    ValueTask<IAsyncDisposable> SubscribeAsync(Action<RealtimeMessage> handler, Action missed, CancellationToken cancellationToken);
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
    public ValueTask<IAsyncDisposable> SubscribeAsync(Action<RealtimeMessage> handler, Action missed, CancellationToken cancellationToken)
    {
        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        Update(list => [.. list, handler]);
        return new(new Subscription(this, handler));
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

    private sealed class Subscription(InMemoryRealtimeBus bus, Action<RealtimeMessage> handler) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            bus.Update(list => Array.FindAll(list, h => h != handler));
            return default;
        }
    }
}

/// <summary>
/// A published event on its way to the connections, as an <see cref="IRealtimeBus"/> carries it. Between nodes it
/// travels as bytes: <see cref="ToBytes"/> on the sending one, <see cref="TryParse"/> on the receiving one.
/// </summary>
public sealed class RealtimeMessage
{
    // Raised when nodes with the previous version cannot read the message. Elements added at the end don't raise it:
    // readers skip the ones they don't know.
    private const int Version = 1;

    private readonly RealtimeEventType? type;
    private object? value;
    private byte[]? payload;
    private string? json;
    private string? messagePack;

    private RealtimeMessage(string eventId, string signature, string? partition, Audience audience, string? excludeConnection, byte[] payload)
    {
        EventId = eventId;
        Signature = signature;
        Partition = partition;
        Audience = audience;
        ExcludeConnection = excludeConnection;
        this.payload = payload;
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

    internal string Signature { get; }

    /// <summary>The partition the event stays in; <c>null</c> without partitions.</summary>
    public string? Partition { get; }

    /// <summary>Who receives it in the partition: all, a user or a group.</summary>
    public Audience Audience { get; }

    // The connection to skip (the sender's), or null.
    internal string? ExcludeConnection { get; }

    // The event in MessagePack, encoded on first use.
    internal byte[] Payload => payload ??= type!.Encode(value!, ServerFormat.MessagePack)!;

    /// <summary>
    /// The whole message as bytes, for a bus to send to other nodes. The form is versioned and not meant to be read by
    /// anything but <see cref="TryParse"/>.
    /// </summary>
    public byte[] ToBytes()
    {
        var output = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(output);
        writer.WriteArrayHeader(7);
        writer.Write((long)Version);
        writer.Write(EventId);
        writer.Write(Signature);
        writer.Write(Partition);
        writer.Write(Audience.ToString());
        writer.Write(ExcludeConnection);
        writer.WriteBinary(Payload);
        return output.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Reads a message another node's <see cref="ToBytes"/> made. <c>false</c> when it is not one, or comes from an
    /// NwUi version this one cannot read: skip it.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <param name="message">The message.</param>
    public static bool TryParse(ReadOnlySpan<byte> data, [NotNullWhen(true)] out RealtimeMessage? message)
    {
        message = null;
        try
        {
            var reader = new MessagePackReader(data);
            var count = reader.ReadArrayHeader();
            if (count < 7 || reader.ReadInt64() != Version)
            {
                return false;
            }

            var eventId = reader.ReadString();
            var signature = reader.ReadString();
            var partition = reader.ReadString();
            var to = reader.ReadString();
            var exclude = reader.ReadString();
            var payload = reader.ReadBinary();
            for (var i = 7; i < count; i++)
            {
                reader.Skip();
            }

            reader.EnsureEnd();
            if (eventId is null || signature is null || payload is null
                || !Audience.TryParse(to, out var audience) || audience.Kind == AudienceKinds.Partition)
            {
                return false;
            }

            message = new RealtimeMessage(eventId, signature, partition, audience, exclude, payload);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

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
/// One open realtime connection (one browser app), as <c>OnConnected</c> gets it.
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
    [Experimental("NWUIEXP001")]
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
    [Experimental("NWUIEXP001")]
    public abstract bool TrySend(string envelope);

    /// <summary>
    /// Closes the connection, without waiting, because it may have missed events: the app reconnects and gets
    /// <c>RealtimeReconnected</c>. Called again or after it closed, it does nothing.
    /// </summary>
    [Experimental("NWUIEXP001")]
    public abstract void Close();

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

    // Leaves all its groups, and returns them.
    internal HashSet<string>? LeaveAll()
    {
        lock (gate)
        {
            var left = groups;
            groups = null;
            return left;
        }
    }
}
