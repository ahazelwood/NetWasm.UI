using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>
/// Adds connections and users to groups, for <c>Audience.Group(name)</c>. Only server code joins groups, never a
/// client's request: add a connection when it opens (<c>OnConnected</c>) or from a server function, after checking the
/// user may be there. Groups live in their partition: the same name in two tenants is two groups.
/// </summary>
/// <remarks>Membership is kept on the node that holds the connection; with a backplane, add connections on the node they are connected to (<c>OnConnected</c> does).</remarks>
public interface IRealtimeGroups
{
    /// <summary>Adds the connection <paramref name="connectionId"/> to <paramref name="group"/>; <c>false</c> if it is not connected to this node or already there.</summary>
    /// <param name="connectionId">The connection ID.</param>
    /// <param name="group">The group name.</param>
    bool Add(string connectionId, string group);

    /// <summary>Removes the connection <paramref name="connectionId"/> from <paramref name="group"/>.</summary>
    /// <param name="connectionId">The connection ID.</param>
    /// <param name="group">The group name.</param>
    bool Remove(string connectionId, string group);

    /// <summary>
    /// Adds every connection of the user <paramref name="userId"/> in <paramref name="partition"/> to <paramref name="group"/>,
    /// the ones open now and the ones that open later on this node.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="group">The group name.</param>
    /// <param name="partition">The partition; <c>null</c> for the current request's (or none, without partitions).</param>
    void AddUser(string userId, string group, string? partition = null);

    /// <summary>Removes the user <paramref name="userId"/>'s connections from <paramref name="group"/>, now and later.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="group">The group name.</param>
    /// <param name="partition">The partition; <c>null</c> for the current request's (or none, without partitions).</param>
    void RemoveUser(string userId, string group, string? partition = null);

    /// <summary>Whether the connection <paramref name="connectionId"/> is in <paramref name="group"/>.</summary>
    /// <param name="connectionId">The connection ID.</param>
    /// <param name="group">The group name.</param>
    bool Contains(string connectionId, string group);
}

/// <summary>
/// The realtime state of the current request: its partition and the app connection that made it. Server functions use
/// it to publish to their own tenant and to skip their caller.
/// </summary>
public interface IRealtimeContext
{
    /// <summary>The request's partition (<c>PartitionBy</c>); <c>null</c> without partitions or outside a request.</summary>
    string? Partition { get; }

    /// <summary>The ID of the caller's realtime connection (<c>NwUi-Realtime-Connection</c> header), or <c>null</c>.</summary>
    string? ConnectionId { get; }
}

/// <summary>
/// The node's realtime state: the event types, the open connections, groups and partitions. Transports attach their
/// connections to it and hand it client publishes; apps use <see cref="IRealtimePublisher"/> and <see cref="IRealtimeGroups"/> instead.
/// </summary>
[Experimental("NWUIEXP001")]
public sealed class RealtimeHub : IRealtimeGroups, IRealtimeContext
{
    /// <summary>The request header with the app's connection ID.</summary>
    public const string ConnectionHeader = "NwUi-Realtime-Connection";

    internal const string EventHeader = "NwUi-Realtime";
    internal const string AudienceHeader = "NwUi-Realtime-To";

    private readonly RealtimeEventType[] types;
    private readonly IHttpContextAccessor? accessor;
    private readonly ConcurrentDictionary<string, RealtimeConnection> connections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PartitionState> partitions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim subscribing = new(1, 1);
    private IAsyncDisposable? subscription;
    private bool stopped;

    internal RealtimeHub(RealtimeServerOptions options, RealtimeEventType[] types, IRealtimeBus bus, IHttpContextAccessor? accessor)
    {
        Options = options;
        this.types = types;
        this.accessor = accessor;
        Bus = bus;
    }

    /// <summary>The options.</summary>
    public RealtimeServerOptions Options { get; }

    /// <summary>The backplane.</summary>
    public IRealtimeBus Bus { get; }

    /// <summary>Whether connections are partitioned (<c>PartitionBy</c>).</summary>
    public bool IsPartitioned => Options.Partition is not null;

    /// <summary>The number of connections open on this node.</summary>
    public int ConnectionCount => connections.Count;

    string? IRealtimeContext.Partition => accessor?.HttpContext is { } c ? PartitionOf(c) : null;

    string? IRealtimeContext.ConnectionId => accessor?.HttpContext is { } c ? ConnectionIdOf(c) : null;

    /// <summary>A new connection ID: 128 random bits, URL-safe.</summary>
    public static string NewConnectionId()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes);
    }

    /// <summary>
    /// The partition of <paramref name="context"/>'s user, when a connection or publish may go ahead: <c>false</c> when
    /// partitions are on and <c>PartitionBy</c> returned <c>null</c> (refuse with 403).
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="partition">The partition; <c>null</c> without partitions.</param>
    public bool TryGetPartition(HttpContext context, out string? partition)
    {
        partition = PartitionOf(context);
        return partition is not null || !IsPartitioned;
    }

    /// <summary>The user ID of <paramref name="context"/>'s user, or <c>null</c>.</summary>
    /// <param name="context">The request.</param>
    public string? UserIdOf(HttpContext context) => Options.UserId(context.User);

    /// <summary>
    /// Makes <paramref name="connection"/> receive the events of its partition (and joins the groups its user was added
    /// to); dispose the result when it closes. Then runs <c>OnConnected</c>.
    /// </summary>
    /// <param name="context">The connect request.</param>
    /// <param name="connection">The connection.</param>
    public async Task<IDisposable> AttachAsync(HttpContext context, RealtimeConnection connection)
    {
        if (connection is null)
        {
            throw new ArgumentNullException(nameof(connection));
        }

        await EnsureSubscribedAsync(context.RequestAborted).ConfigureAwait(false);
        if (!connections.TryAdd(connection.Id, connection))
        {
            throw new InvalidOperationException("A connection with this ID is attached already.");
        }

        var state = partitions.GetOrAdd(connection.Partition ?? string.Empty, static _ => new PartitionState());
        lock (state)
        {
            state.All.Add(connection);
            if (connection.UserId is { } user)
            {
                Add(state.ByUser, user, connection);
                if (state.UserGroups.TryGetValue(user, out var groups))
                {
                    foreach (var group in groups)
                    {
                        connection.Join(group);
                        Add(state.ByGroup, group, connection);
                    }
                }
            }
        }

        var detach = new Detach(this, connection, state);
        if (Options.Connected is { } connected)
        {
            try
            {
                await connected(context, connection).ConfigureAwait(false);
            }
            catch
            {
                detach.Dispose();
                throw;
            }
        }

        return detach;
    }

    /// <summary>
    /// Handles a publish from a browser app and returns the HTTP status: 204 when published, 400, 403, 404, 409, 413,
    /// 415 or 429 when refused. Checks, in order: the CSRF header, the content type, the size, the partition, the rate
    /// limit, the event type and signature, the <c>AllowClientPublish</c> rule and audience, and its policy.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="body">Reads the body, at most <paramref name="limit"/> bytes; <c>null</c> when it is larger.</param>
    /// <param name="limit">The size limit (<see cref="RealtimeServerOptions.MaxPublishBodySize"/>).</param>
    public async Task<int> PublishFromClientAsync(HttpContext context, Func<int, Task<byte[]?>> body, int limit)
    {
        // A custom header makes a cross-site request preflighted, as server function commands do.
        var header = context.Request.Headers[EventHeader].ToString();
        if (header.Length == 0)
        {
            return StatusCodes.Status400BadRequest;
        }

        var contentType = context.Request.ContentType;
        ServerFormat format;
        if (MediaIs(contentType, "application/json"))
        {
            format = ServerFormat.Json;
        }
        else if (MediaIs(contentType, "application/vnd.msgpack"))
        {
            format = ServerFormat.MessagePack;
        }
        else
        {
            return StatusCodes.Status415UnsupportedMediaType;
        }

        if (context.Request.ContentLength > limit)
        {
            return StatusCodes.Status413PayloadTooLarge;
        }

        if (!TryGetPartition(context, out var partition))
        {
            return StatusCodes.Status403Forbidden;
        }

        if (Options.Limiter is { } limiter && !limiter(context))
        {
            return StatusCodes.Status429TooManyRequests;
        }

        var at = header.IndexOf('@');
        var id = at < 0 ? header : header.Substring(0, at);
        var type = Find(id);
        if (type is null)
        {
            return StatusCodes.Status404NotFound;
        }

        if (at < 0 || !string.Equals(header.Substring(at + 1), type.Signature, StringComparison.Ordinal))
        {
            return StatusCodes.Status409Conflict;
        }

        if (!Options.Rules.TryGetValue(type.Type, out var rule))
        {
            return StatusCodes.Status403Forbidden;
        }

        if (!Audience.TryParse(context.Request.Headers[AudienceHeader].ToString(), out var audience))
        {
            return StatusCodes.Status400BadRequest;
        }

        if (audience.Kind == AudienceKinds.Partition || (rule.Audiences & audience.Kind) == 0)
        {
            return StatusCodes.Status403Forbidden;
        }

        var data = await body(limit).ConfigureAwait(false);
        if (data is null)
        {
            return StatusCodes.Status413PayloadTooLarge;
        }

        object value;
        try
        {
            value = type.Decode(data, format);
        }
        catch (FormatException)
        {
            return StatusCodes.Status400BadRequest;
        }

        // Only a connection of this sender counts as its own: a foreign ID neither passes group checks nor is skipped.
        var sender = ConnectionIdOf(context) is { } cid && connections.TryGetValue(cid, out var c)
            && c.Partition == partition && c.UserId == UserIdOf(context) ? cid : null;
        if (!rule.Policy(new RealtimePublishContext(this, context, audience, partition, sender), value))
        {
            return StatusCodes.Status403Forbidden;
        }

        await Bus.PublishAsync(new RealtimeMessage(type, value, partition, audience, Options.IncludeSelf ? null : sender), context.RequestAborted).ConfigureAwait(false);
        return StatusCodes.Status204NoContent;
    }

    /// <inheritdoc/>
    public bool Add(string connectionId, string group)
    {
        Check(group);
        if (!connections.TryGetValue(connectionId, out var connection))
        {
            return false;
        }

        var state = partitions.GetOrAdd(connection.Partition ?? string.Empty, static _ => new PartitionState());
        lock (state)
        {
            // One that closed meanwhile has left its groups: it must not get into another one.
            if (!connections.TryGetValue(connectionId, out var open) || open != connection || !connection.Join(group))
            {
                return false;
            }

            Add(state.ByGroup, group, connection);
        }

        return true;
    }

    /// <inheritdoc/>
    public bool Remove(string connectionId, string group)
    {
        Check(group);
        if (!connections.TryGetValue(connectionId, out var connection)
            || !partitions.TryGetValue(connection.Partition ?? string.Empty, out var state))
        {
            return false;
        }

        lock (state)
        {
            if (!connection.Leave(group))
            {
                return false;
            }

            Remove(state.ByGroup, group, connection);
        }

        return true;
    }

    /// <inheritdoc/>
    public void AddUser(string userId, string group, string? partition = null)
    {
        Check(group);
        var state = partitions.GetOrAdd(UserPartition(userId, partition), static _ => new PartitionState());
        lock (state)
        {
            if (!state.UserGroups.TryGetValue(userId, out var groups))
            {
                state.UserGroups[userId] = groups = new(StringComparer.Ordinal);
            }

            groups.Add(group);
            if (state.ByUser.TryGetValue(userId, out var own))
            {
                foreach (var connection in own)
                {
                    if (connection.Join(group))
                    {
                        Add(state.ByGroup, group, connection);
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    public void RemoveUser(string userId, string group, string? partition = null)
    {
        Check(group);
        if (!partitions.TryGetValue(UserPartition(userId, partition), out var state))
        {
            return;
        }

        lock (state)
        {
            if (state.UserGroups.TryGetValue(userId, out var groups))
            {
                groups.Remove(group);
                if (groups.Count == 0)
                {
                    state.UserGroups.Remove(userId);
                }
            }

            if (state.ByUser.TryGetValue(userId, out var own))
            {
                foreach (var connection in own)
                {
                    if (connection.Leave(group))
                    {
                        Remove(state.ByGroup, group, connection);
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    public bool Contains(string connectionId, string group) =>
        connections.TryGetValue(connectionId, out var connection) && connection.InGroup(group);

    // Set by MapRealtime: only a node with connections listens to the bus.
    internal bool Mapped { get; set; }

    internal RealtimeEventType? Find(Type type)
    {
        foreach (var t in types)
        {
            if (t.Type == type)
            {
                return t;
            }
        }

        return null;
    }

    internal RealtimeEventType? Find(string id)
    {
        foreach (var t in types)
        {
            if (string.Equals(t.Id, id, StringComparison.Ordinal))
            {
                return t;
            }
        }

        return null;
    }

    internal RealtimeEventType[] Types => types;

    internal string? PartitionOf(HttpContext context) => Options.Partition?.Invoke(context);

    internal static string? ConnectionIdOf(HttpContext context) =>
        context.Request.Headers[ConnectionHeader].ToString() is { Length: > 0 } id ? id : null;

    internal async ValueTask EnsureSubscribedAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref subscription) is not null)
        {
            return;
        }

        await subscribing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (subscription is null && !stopped)
            {
                Volatile.Write(ref subscription, await Bus.SubscribeAsync(Deliver, CloseConnections, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            subscribing.Release();
        }
    }

    internal async Task UnsubscribeAsync(CancellationToken cancellationToken)
    {
        await subscribing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            stopped = true;
            if (Interlocked.Exchange(ref subscription, null) is { } current)
            {
                await current.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            subscribing.Release();
        }
    }

    // The bus may have lost messages: the apps reconnect and refetch.
    internal void CloseConnections()
    {
        foreach (var connection in connections.Values)
        {
            connection.Close();
        }
    }

    // Delivers a message from the bus to this node's connections in its partition and audience.
    internal void Deliver(RealtimeMessage message)
    {
        if (!partitions.TryGetValue(message.Partition ?? string.Empty, out var state))
        {
            return;
        }

        RealtimeConnection[] targets;
        lock (state)
        {
            var audience = message.Audience;
            IEnumerable<RealtimeConnection>? set = audience.Kind switch
            {
                AudienceKinds.All => state.All,
                AudienceKinds.User => state.ByUser.TryGetValue(audience.Value!, out var u) ? u : null,
                AudienceKinds.Group => state.ByGroup.TryGetValue(audience.Value!, out var g) ? g : null,
                _ => null,
            };
            if (set is null)
            {
                return;
            }

            targets = [.. set];
        }

        var known = Find(message.EventId);
        if (known is not null && !string.Equals(known.Signature, message.Signature, StringComparison.Ordinal))
        {
            known = null;
        }

        string? json = null, messagePack = null;
        foreach (var connection in targets)
        {
            if (message.ExcludeConnection is { } skip && string.Equals(connection.Id, skip, StringComparison.Ordinal))
            {
                continue;
            }

            string? envelope;
            try
            {
                envelope = connection.Format == ServerFormat.MessagePack
                    ? messagePack ??= message.Envelope(known, ServerFormat.MessagePack)
                    : json ??= message.Envelope(known, ServerFormat.Json);
            }
            catch (FormatException)
            {
                // A damaged payload from another node must not end the bus's subscription.
                return;
            }

            if (envelope is null)
            {
                return;
            }

            connection.TrySend(envelope);
        }
    }

    private string UserPartition(string userId, string? partition)
    {
        if (string.IsNullOrEmpty(userId))
        {
            throw new ArgumentException("The user ID must not be empty.", nameof(userId));
        }

        if (!IsPartitioned)
        {
            return string.Empty;
        }

        return partition ?? (accessor?.HttpContext is { } c ? PartitionOf(c) : null)
            ?? throw new InvalidOperationException("Connections are partitioned (PartitionBy): pass the user's partition, or call this while handling one of the user's requests.");
    }

    private static bool MediaIs(string? contentType, string media) =>
        contentType is not null && contentType.StartsWith(media, StringComparison.OrdinalIgnoreCase)
        && (contentType.Length == media.Length || contentType[media.Length] == ';' || contentType[media.Length] == ' ');

    private static void Check(string group)
    {
        if (string.IsNullOrEmpty(group))
        {
            throw new ArgumentException("The group name must not be empty.", nameof(group));
        }
    }

    private static void Add(Dictionary<string, HashSet<RealtimeConnection>> index, string key, RealtimeConnection connection)
    {
        if (!index.TryGetValue(key, out var set))
        {
            index[key] = set = new();
        }

        set.Add(connection);
    }

    private static void Remove(Dictionary<string, HashSet<RealtimeConnection>> index, string key, RealtimeConnection connection)
    {
        if (index.TryGetValue(key, out var set) && set.Remove(connection) && set.Count == 0)
        {
            index.Remove(key);
        }
    }

    private sealed class PartitionState
    {
        public HashSet<RealtimeConnection> All { get; } = new();

        public Dictionary<string, HashSet<RealtimeConnection>> ByUser { get; } = new(StringComparer.Ordinal);

        // Has a connection in a group when the connection's own groups have it: both change under this state's lock.
        public Dictionary<string, HashSet<RealtimeConnection>> ByGroup { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, HashSet<string>> UserGroups { get; } = new(StringComparer.Ordinal);
    }

    private sealed class Detach(RealtimeHub hub, RealtimeConnection connection, PartitionState state) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            lock (state)
            {
                // Under the lock too, so that attaching the same connection again waits until this is done.
                hub.connections.TryRemove(connection.Id, out _);
                state.All.Remove(connection);
                if (connection.UserId is { } user)
                {
                    Remove(state.ByUser, user, connection);
                }

                // Only its own groups: a node can have as many groups as connections, and they can all close at once.
                if (connection.LeaveAll() is { } groups)
                {
                    foreach (var group in groups)
                    {
                        Remove(state.ByGroup, group, connection);
                    }
                }
            }
        }
    }
}
