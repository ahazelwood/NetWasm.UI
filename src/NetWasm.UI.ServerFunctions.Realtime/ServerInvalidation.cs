using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using NetWasm.UI.Data;
using NetWasm.UI.Reactive;
using NetWasm.UI.Realtime;

namespace NetWasm.UI.ServerFunctions.Realtime;

/// <summary>
/// The browser side of server-pushed invalidation, registered by
/// <see cref="ServerInvalidationAppBuilderExtensions.AddServerInvalidation(NetWasmAppBuilder)"/>. It receives the
/// <see cref="ServerInvalidated"/> events the server publishes when another app's command (or a background job) changed
/// data, and invalidates the matching queries in the app's <see cref="QueryClient"/>: active readers load again and keep
/// showing the current value meanwhile, kept entries are marked stale. Invalidations that arrive close together are
/// applied once: the first waits 100 ms for the others (plus a random 0 to 50 ms, so all apps don't refetch at the same
/// instant). When the connection comes back after a drop, every query is invalidated, since invalidations sent
/// meanwhile were missed.
/// </summary>
/// <remarks>
/// Only operation IDs and query keys arrive, never data: each refetch is an ordinary server function call with the
/// user's own authorization. Unknown operations (queries this app doesn't read) are ignored.
/// </remarks>
public sealed class ServerInvalidation
{
    private readonly QueryClient queries;
    // Lists rather than a dictionary of sets: the core already has List<string>, and a few entries are searched linearly.
    private List<string>? pendingOps;
    private List<string?>? pendingKeys;
    private Dictionary<string, int>? local;
    private bool started;

    internal ServerInvalidation(QueryClient queries)
    {
        this.queries = queries;
    }

    /// <summary>The request header that names the calling app's realtime connection, so the server's broadcast skips it.</summary>
    public const string ConnectionHeader = "NwUi-Realtime-Connection";

    // Test seam: the wait in milliseconds (Task.Delay when null).
    internal Func<int, Task>? Wait { get; set; }

    /// <summary>
    /// Creates the client filter of generated server clients that invalidate queries: after a command succeeds it
    /// invalidates its <c>[Invalidates]</c> queries here, at once, and the request names this app's realtime connection
    /// (<c>NwUi-Realtime-Connection</c>) so the server's broadcast skips it. Called by generated code.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IServerClientFilter? CreateClientFilter()
    {
        if (Html.TryInject<ServerInvalidation>(out var invalidation) && invalidation is not null)
        {
            Html.TryInject<RealtimeClient>(out var realtime);
            return new Filter(invalidation, realtime);
        }

        return Html.TryInject<QueryClient>(out var queries) && queries is not null ? new Filter(new ServerInvalidation(queries), null) : null;
    }

    internal void Start()
    {
        if (started)
        {
            return;
        }

        started = true;
        if (!Html.TryInject<EventChannel<ServerInvalidated>>(out var channel) || channel is null
            || !Html.TryInject<EventChannel<RealtimeReconnected>>(out var reconnected) || reconnected is null)
        {
            throw new InvalidOperationException(
                "AddServerInvalidation() needs the app's realtime connection: call builder.Services.AddRealtime() too. " +
                "If AddRealtime lists its events with Receive<T>(), ServerInvalidated is added automatically.");
        }

        channel.Subscribe(Receive);
        reconnected.Subscribe(_ => queries.Invalidate(static _ => true));
    }

    // How many local commands have invalidated `operation`: a holding reader takes the change as its own when it moved.
    internal int LocalVersion(string operation) => local is not null && local.TryGetValue(operation, out var v) ? v : 0;

    internal void Receive(ServerInvalidated message)
    {
        if (string.IsNullOrEmpty(message.Op))
        {
            return;
        }

        var first = pendingOps is null;
        var ops = pendingOps ??= new List<string>();
        var keys = pendingKeys ??= new List<string?>();
        for (var i = 0; i < ops.Count; i++)
        {
            if (ops[i] == message.Op && (keys[i] is null || keys[i] == message.Key))
            {
                return;
            }
        }

        ops.Add(message.Op);
        keys.Add(message.Key);
        if (first)
        {
            _ = FlushLater();
        }
    }

    internal void Flush()
    {
        var ops = pendingOps;
        var keys = pendingKeys;
        pendingOps = null;
        pendingKeys = null;
        if (ops is null || keys is null)
        {
            return;
        }

        // One pass, so a query named both whole and by key loads once.
        queries.Invalidate(query =>
        {
            string? text = null;
            for (var i = 0; i < ops.Count; i++)
            {
                if (ops[i] == query.Operation && (keys[i] is null || keys[i] == (text ??= query.ToString())))
                {
                    return true;
                }
            }

            return false;
        });
    }

    private async Task FlushLater()
    {
        var ms = 100 + (int)((uint)Environment.TickCount % 50);
        // Back on the app's context: the query client is single-threaded.
        await (Wait?.Invoke(ms) ?? Task.Delay(ms)).ConfigureAwait(true);
        try
        {
            Flush();
        }
        catch (ObjectDisposedException)
        {
            // The app stopped meanwhile.
        }
    }

    private void InvalidateLocal(IReadOnlyList<string> operations)
    {
        var map = local ??= new Dictionary<string, int>();
        Scheduler.Batch(() =>
        {
            foreach (var id in operations)
            {
                map[id] = LocalVersion(id) + 1;
                queries.Invalidate(id);
            }
        });
    }

    private sealed class Filter(ServerInvalidation invalidation, RealtimeClient? realtime) : IServerClientFilter
    {
        public async Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
        {
            var invalidates = context.Operation.Invalidates;
            if (invalidates.Count == 0)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            if (realtime?.ConnectionId is { } id)
            {
                context.SetHeader(ConnectionHeader, id);
            }

            await next(context).ConfigureAwait(true);
            invalidation.InvalidateLocal(invalidates);
        }
    }
}
