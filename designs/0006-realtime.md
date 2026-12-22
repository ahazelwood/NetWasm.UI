# 0006: Realtime events

**Status: Implemented** (layer 7 of the Server Functions stack) | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191) | Guide: [Realtime events](../docs/realtime.md)

## Push an event to the components that care

Components react to local events through `EventChannel<T>` ([Events](../docs/reactivity.md#events)).
Apps also need events from the server: an order changed, a chat message arrived, data a query
shows is stale. Add an optional `NwUi.Realtime` package that delivers server events into the same
`EventChannel<T>`, so a component can't tell a local event from a server event:

```csharp
// Shared
public sealed record OrderUpdated(int OrderId) : IRealtimeEvent;

// Browser
builder.Services.AddRealtime(o => o.UseMessagePack());

// Component
Inject<EventChannel<OrderUpdated>>().Subscribe(e => orders.Refetch());

// Server (NwUi.Realtime.AspNetCore)
builder.Services.AddRealtime(o => o.RequireAuthorization().PartitionBy(ctx => ctx.User.FindFirst("tenant")?.Value));
app.MapRealtime();
await publisher.PublishAsync(new OrderUpdated(42), Audience.User(customerId));
```

## Decisions

- **No new client bus.** In-app pub/sub stays `EventChannel<T>` with scope-bound subscriptions.
- **The set of event types is static.** The generator finds every type marked `IRealtimeEvent` that
  the client compilation sees, emits its codecs (the Server Functions codec generator) and
  registers its channel. `Receive<T>()` limits the set. The set is not inferred from `Subscribe`
  call sites: a subscription in a library or behind an interface would be missed silently.
- **Wire envelope independent of the transport:** event type ID, signature hash, payload. A client
  built from older code ignores an unknown ID or a signature mismatch instead of misreading it.
- **The server owns membership.** Groups are joined server-side (`IRealtimeGroups`), never on client
  request. Subscribing needs an authorization policy or an explicit `AllowAnonymous()`.
- **Partitions for multi-tenant apps.** `PartitionBy` runs at subscribe time; null rejects the
  connection. Every audience is resolved inside the sender's partition; crossing needs
  `Audience.Partition(id)` or `IRealtimePublisher.InPartition`, server API only. The backplane
  message carries the partition. A changed user or tenant means a new connection.
- **Client publish is opt-in per type** (`AllowClientPublish<T>(audiences, policy)`), with the
  command CSRF rule, a body limit and a rate-limit hook. The default way for a client to reach other
  clients is a Server Function that publishes.
- **At most once.** Missed events surface as `RealtimeReconnected`; the app refetches.
- **Pluggable transport.** Client `IRealtimeTransport`, server `IRealtimeServerTransport` and
  `IRealtimeBus`. SSE + POST is the default (`UseSse()`), so a SignalR transport needs no API change.

## Out of scope

Replay buffers, server hosts other than ASP.NET Core, a SignalR transport (planned as a separate
package), distributed groups, and push invalidation of queries (layer 8,
`NwUi.ServerFunctions.Realtime`, which builds on this).

## Alternatives

- **SignalR only.** A large client and a hub protocol; it doesn't run on the NetWasm wasi host.
  Kept as a later transport.
- **WebSockets.** Bidirectional, but proxies and HTTP/2 handle SSE better, and the client needs
  to send rarely.
- **Client-chosen topics.** Easy to leak across tenants; the server-owned groups and partitions
  replace it.

## Cost

Apps that don't reference the package get no realtime code. One event type with a subscriber:
+14,096 / +3,178 Brotli of `.wasm` and 825 bytes of JavaScript. Each further subscribed type
costs +2,793 raw, and a registered type without a subscriber about 1.4 KB (the type included).

NetWasm compiles generic code once per type argument, also for reference types, so the per-type
code is kept to thin typed facades:

- `EventChannel<T>` over a non-generic `EventChannel`;
- non-generic event codecs (`JsonEventCodec`/`MessagePackEventCodec`), so a type adds its
  reader, and its writer only if the app publishes;
- one `RealtimeEventType` instance per type, with non-generic dispatch;
- `Services` keyed by `Type` with object entries.

The first version cost 14,404 per subscribed type. See
[Benchmarks](../docs/benchmarks.md#realtime-events).

## Acceptance tests

Two browser contexts receive a published event (E2E); scope-bound unsubscription; reconnect event;
audiences and groups; no cross-partition delivery; client publish with and without a policy;
CSRF; authorization on subscribe; generator diagnostics NWUI207 and NWUI213–216.