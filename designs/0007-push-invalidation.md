# 0007: Push invalidation

**Status: Implemented** (layer 8 of the Server Functions stack) | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191) | Guide: [Push invalidation from the server](../docs/data.md#push-invalidation-from-the-server)

## Refresh other users' queries when a command changes data

`[Invalidates]` ([0004](0004-server-functions.md)) refreshes the app that ran the command. Another
user looking at the same order list keeps seeing the old rows until they reload. Realtime events
([0006](0006-realtime.md)) can tell them, but every app would write the same event, subscription and
refetch by hand. Add an optional `NwUi.ServerFunctions.Realtime` package that pushes a command's
`[Invalidates]` to the other apps over the realtime connection:

```csharp
// Shared: unchanged
[Invalidates(nameof(ListAsync), nameof(GetAsync))]
Task<Order> SaveAsync(int id, string status, int version, CancellationToken ct);

// Browser
builder.Services.AddRealtime();
builder.AddServerInvalidation();

// Server (NwUi.ServerFunctions.Realtime.AspNetCore)
builder.Services.AddRealtime(o => o.RequireAuthorization().PartitionBy(http => http.User.FindFirst("tenant")?.Value));
builder.Services.AddServerInvalidation();

// An edit form keeps its value and flags the change instead
var order = api.GetQuery(id).HoldRemoteChanges();
```

## Decisions

- **IDs, not data.** The push is a built-in realtime event, `nwui.invalidate`, carrying an operation
  ID and an optional query key. Each app refetches with an ordinary call and its own authorization,
  so a push can't leak data a user may not read, and the event never changes shape with the data.
- **One connection.** The event rides on the app's realtime connection: the same authorization,
  partitions (tenants), backplane and reconnect. Partitioning is inherited, not repeated: a tenant's
  command reaches only that tenant's apps.
- **Commands push by default.** A successful command with `[Invalidates]` pushes to its partition
  (`InvalidationAudience.All`). `[BroadcastInvalidations(User|None)]` narrows it per command. A
  separate attribute was chosen over a property on `[Command]`: `NwUi.ServerFunctions` stays unaware
  of realtime, and the attribute (and its diagnostic, `NWUI217`) only exists in apps that reference
  the package.
- **The caller is skipped.** The calling app invalidates its own queries at once (as without push)
  and sends its connection ID in `NwUi-Realtime-Connection`, so the broadcast skips it.
- **Apply by default, Hold per reader.** A pushed invalidation refetches active queries; readers keep
  the old value until the new one arrives, so a list updates in place. An edit form must not change
  under the user: `HoldRemoteChanges()` wraps one reader, keeps the value it loaded and exposes
  `Changed` / `ChangedValue` / `Accept()`. The query stays shared, so the list still updates. The
  app's own commands are applied to held readers too (counted per operation). Custom reactions are
  plain reactivity on `Changed`.
- **Coalesce.** Pushes arriving within 100 ms (plus 0–50 ms jitter against thundering herds) are
  applied in one `Invalidate` pass; a query loads once however often it was named.
- **Missed pushes.** Delivery is at most once. After `RealtimeReconnected` every query is invalidated.
  The version check (`ServerConflictException`) stays the guarantee; Hold is an early warning.

## Cost

Size is the first constraint. Apps that don't reference the package are byte-identical: the
generator emits the push filter, the broadcast registrations and the event registration only when it
sees the package's types, and no shared type (`QueryClient`, `Query<T>`, `ServerOperation`,
`EventChannel`) gains a field. Hold state lives in `HeldQuery<T>`, so readers that don't hold pay
nothing. Measured in the SsrBench Weather client: push adds 12,407 bytes raw / 2,905 Brotli over a
hand-written event that refetches, 29,844 / 6,654 over the app without realtime; one held reader adds
1,954 / 609 ([benchmarks](../docs/benchmarks.md#push-invalidation)).

## Out of scope

- Pushing data (patching a cached value from the event): it would need per-type codecs in the event
  and authorization per receiver.
- A NetWasm wasi:http server side: realtime itself is ASP.NET Core only.
- Replay of missed pushes: reconnect invalidates everything instead.

## Acceptance tests

- `tests/NetWasm.UI.ServerFunctions.Realtime.Tests`: audiences, partitions (two tenants, no
  cross-tenant push), echo suppression, coalescing, reconnect, Hold and `Accept()`, own commands,
  `NWUI217`.
- `tests/NetWasm.UI.E2E/LiveOrdersTests.cs`: two browser contexts on `samples/LiveOrders`; one user's
  save refreshes the other's list and flags the other's held form, the stale save gets a conflict.
