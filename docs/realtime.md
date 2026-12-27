# Realtime events (preview)

`NwUi.Realtime` sends events from the server to browser apps while they are open. An order
changes status, a chat message arrives, a colleague edits the document you are looking at: the
server publishes a plain C# object, and every component that subscribed to that type gets it,
the same way it gets a [local event](reactivity.md#events).

```csharp
// The server, anywhere: a server function, a controller, a background service.
await realtime.PublishAsync(new OrderUpdated(order.Id, "shipped"), to: Audience.User(order.CustomerId));

// A component in the browser: the subscription ends with the component.
Inject<EventChannel<OrderUpdated>>().Subscribe(e => status.Value = e.Status);
```

- One shared connection per browser app (Server-Sent Events), opened when the app first needs it.
- Event types are plain DTOs. Their JSON or MessagePack codecs are generated at build time, the
  same as [Server Functions](server-functions.md) results; there is no reflection.
- The server decides who receives what: everyone, one user, a group, and, in multi-tenant apps,
  only inside the sender's tenant.
- The server is ASP.NET Core (`NwUi.Realtime.AspNetCore`). Apps that don't reference the
  packages don't change size.

## When to use it

Use realtime events when something changes **on the server or in another browser** and the
open page should react without the user reloading:

- notifications ("your export is ready"),
- live status (an order, a build, a job),
- chat and comments,
- "someone else changed this": tell the page to reload its data. For server function queries,
  `NwUi.ServerFunctions.Realtime` does this for you: see
  [Push invalidation from the server](data.md#push-invalidation-from-the-server).

Don't use them for:

- **State.** An event says that something happened. Keep what the page shows in signals or
  [queries](data.md), and use an event to update or reload them.
- **Guaranteed delivery.** Delivery is at most once. An app that was offline when an event was
  published does not get it later. See [Delivery](#delivery-at-most-once).
- **Events inside one app.** For a component telling another component in the same browser app
  that something happened, use a local `EventChannel<T>` ([Events](reactivity.md#events)). It
  needs no server and no package.

## Local events and server events

Both use `EventChannel<T>` from the core package, so components subscribe the same way:

| | Local event | Server event |
|---|---|---|
| Who publishes | Code in the same browser app: `channel.Publish(value)` | The server (`IRealtimePublisher`), or another browser app through the server |
| The type | Any type | A plain DTO that implements `IRealtimeEvent` |
| Registration | `services.Add(new EventChannel<T>())` | `builder.Services.AddRealtime()` registers a channel for every event type |
| Who receives | Every subscriber in this app | Subscribers in every app the server sends to |
| Package | `NwUi` | `NwUi.Realtime` (browser) and `NwUi.Realtime.AspNetCore` (server) |

A component can't tell where an event came from, so it can't tell them apart. The app can also
publish a server event type on its own channel, and the local subscribers get it as usual. Only
the server's audience rules decide which *other* apps see it.

## Getting started

The [realtime sample](../samples/Realtime) is a complete chat app built from the code below.

### 1. Event types, in a shared project

Event types go in a project that both the browser app and the server reference, so both sides
agree on their shape:

```xml
<!-- Shop.Shared.csproj (net10.0) -->
<PackageReference Include="NwUi.Realtime" Version="..." />
```

```csharp
using NetWasm.UI.Realtime;

namespace Shop.Shared;

public sealed record OrderUpdated(int OrderId, string Status) : IRealtimeEvent;

[RealtimeEvent("chat.message")]
public sealed record ChatMessage(string Name, string Text) : IRealtimeEvent;
```

- `IRealtimeEvent` is an empty marker. It is how the build finds the types.
- The types follow the same rules as [server function DTOs](server-functions.md): records,
  classes or structs with public properties of supported types. A type the codecs can't handle
  (a `Stream`, a delegate) is a build error, `NWUI207`.
- An event type must be concrete and not generic (`NWUI216`).
- Its wire ID is its full type name (`Shop.Shared.OrderUpdated`). `[RealtimeEvent("chat.message")]`
  sets a shorter, stable one: renaming or moving the type then keeps the ID. IDs are 1 to 128
  ASCII letters, digits, `.`, `_` and `-`, and must be unique (`NWUI215`).

### 2. The browser app

```xml
<!-- Shop.Client.csproj -->
<PackageReference Include="NwUi.Realtime" Version="..." />
```

```csharp
using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Realtime;

namespace Shop.Client;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        // An EventChannel<T> for every IRealtimeEvent the app sees (OrderUpdated, ChatMessage),
        // and one for RealtimeReconnected. Nothing connects yet.
        builder.Services.AddRealtime();

        var app = builder.Build();
        app.Mount<AppRoot>("#app");
    }
}
```

The package adds its small JavaScript module (`nwui.realtime`, one `EventSource`) to the app.

Options, all optional:

```csharp
builder.Services.AddRealtime(o => o
    .UseMessagePack()            // smaller events; the default is JSON
    .Receive<OrderUpdated>()     // only these types; the default is every type the app sees
    .Receive<ChatMessage>());
```

- `UseJson()` (the default) or `UseMessagePack()` sets the wire format of this app's
  connection. The server answers each app in the format it asks for, so apps with different
  formats can share a server.
- `Receive<T>()` limits the app to the listed types. Only their codecs are built into the app,
  which saves a little size when a shared project has many event types the app never uses. An
  event of any other type is ignored.
- `Path` is the endpoint, relative to the app's base URI (`_nwui/live` by default, as the server
  maps it).

The build reads these calls, so they must be made directly on the lambda's parameter, every time
(error `NWUI213` otherwise). `o => o.UseMessagePack()` works. `o => { if (x) o.UseMessagePack(); }`
and `o => Configure(o)` don't. A type listed twice in `Receive<T>()` is error `NWUI214`.

### 3. Components

Subscribe while building, exactly as for a local event:

```csharp
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Realtime;
using Shop.Shared;
using static NetWasm.UI.Html;

public sealed class OrderStatus(int orderId) : Component
{
    private readonly Signal<string> status = new("…");

    protected override Node Build()
    {
        Inject<EventChannel<OrderUpdated>>().Subscribe(e =>
        {
            if (e.OrderId == orderId)
            {
                status.Value = e.Status;
            }
        });

        return P("Order ", orderId.ToString(), ": ", Text(() => status.Value));
    }
}
```

In a `.nwui` template:

```razor
@inject EventChannel<OrderUpdated> OrderEvents

<p>Order @OrderId: @status.Value</p>

@code {
    [Parameter] public int OrderId { get; set; }
    private readonly Signal<string> status = new("…");

    partial void OnInit() =>
        OrderEvents.Subscribe(e => { if (e.OrderId == OrderId) status.Value = e.Status; });
}
```

- The subscription ends with the component, the `When` branch or the `Each` row, like every
  `EventChannel` subscription ([Events](reactivity.md#events)). Nothing to dispose.
- A class that isn't a component (a store, a service) subscribes the same way and disposes the
  `IDisposable` that `Subscribe` returns when it is done.
- In a server render, the same component gets a channel that never publishes, so shared pages
  render on the server without changes. With the ASP.NET Core server's services (the
  `--fullstack` template), `AddRealtime` on the server registers it. With your own `Services` in
  `MapNetWasmUI(configure: ...)`, add `.Add(new EventChannel<OrderUpdated>())`.

### 4. The server

```xml
<!-- Shop.Server.csproj -->
<PackageReference Include="NwUi.Realtime.AspNetCore" Version="..." />
```

```csharp
using NetWasm.UI.Realtime;
using Shop.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAuthentication(/* ... */);
builder.Services.AddAuthorization();

// Every IRealtimeEvent the server project sees. Only signed-in users may connect.
builder.Services.AddRealtime(o => o.RequireAuthorization());

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// GET /_nwui/live: the event stream. POST /_nwui/live/publish: client publishes (off unless allowed).
app.MapRealtime();

// Publish from anywhere on the server: inject IRealtimePublisher.
app.MapPost("/api/orders/{id:int}/ship", async (int id, OrderStore orders, IRealtimePublisher realtime) =>
{
    var order = await orders.ShipAsync(id);
    await realtime.PublishAsync(new OrderUpdated(id, "shipped"), to: Audience.User(order.CustomerId));
    return Results.NoContent();
});

app.MapNetWasmUI();
app.Run();
```

`AddRealtime` must say who may connect. `MapRealtime()` throws at startup if it doesn't:

- `o.RequireAuthorization()` needs a signed-in user. `o.RequireAuthorization("Staff")` needs the
  named policies.
- `o.AllowAnonymous()` lets anyone connect. Use it only for public events, such as a status page.

From a [server function](server-functions.md), inject `IRealtimePublisher` into the
implementation like any other service:

```csharp
public sealed class OrderService(OrderStore orders, IRealtimePublisher realtime) : IOrderApi
{
    public async Task ShipAsync(int id, CancellationToken ct)
    {
        var order = await orders.ShipAsync(id, ct);
        await realtime.PublishAsync(new OrderUpdated(id, "shipped"), Audience.User(order.CustomerId), ct);
    }
}
```

## Audiences

`PublishAsync(evt, to: ...)` sends to:

| Audience | Who gets it |
|---|---|
| `Audience.All` (the default) | Every connection (in the sender's partition) |
| `Audience.User(id)` | Every connection of one user: all their tabs and devices |
| `Audience.Group(name)` | Every connection in a group |
| `Audience.Partition(id)` | Every connection in another partition. Server code only; see [Multi-tenant apps](#multi-tenant-apps-partitions) |

The user ID is the signed-in user's `NameIdentifier` claim, or their identity name. Change it with
`o.UserIdFrom(user => user.FindFirst("sub")?.Value)`. Anonymous connections have no user ID, so
`Audience.User` never reaches them.

### Groups

A group is a named set of connections: a chat room, the people viewing one document, a team.
**Only server code adds connections to groups**. A browser can't join a group by asking, so you
check that the user may be there first.

Add each connection when it opens:

```csharp
builder.Services.AddRealtime(o => o
    .RequireAuthorization()
    .OnConnected(async (http, connection) =>
    {
        var teams = http.RequestServices.GetRequiredService<TeamStore>();
        foreach (var team in await teams.TeamsOfAsync(connection.UserId!))
        {
            http.RequestServices.GetRequiredService<IRealtimeGroups>().Add(connection.Id, "team:" + team);
        }
    }));
```

Or later, from a server function, with `IRealtimeGroups`:

- `Add(connectionId, group)` and `Remove(connectionId, group)`: one connection. The app's
  connection ID is `RealtimeClient.ConnectionId`. A server function can read the caller's from
  `IRealtimeContext.ConnectionId` if the app sends it (see [Skipping the sender](#skipping-the-sender)).
- `AddUser(userId, group)` and `RemoveUser(userId, group)`: all of a user's connections, the open
  ones and the ones that open later.
- `Contains(connectionId, group)`.

Groups belong to their partition: `"team:1"` in tenant A and `"team:1"` in tenant B are
different groups.

## Behavior, step by step

### Connecting

1. `AddRealtime()` registers the channels. Nothing connects at startup.
2. The first time a handler subscribes to an event channel (`EventChannel<OrderUpdated>`,
   `EventChannel<RealtimeReconnected>`), or anything injects the `RealtimeClient`, the app opens
   **one** connection: `GET /_nwui/live` with `EventSource`. Injecting a channel alone doesn't
   connect, and pages without realtime subscriptions don't connect.
3. The server checks authorization and the partition, then answers with a hello that carries the
   connection's ID (`RealtimeClient.ConnectionId`).
4. Every channel and every mounted root of the app shares this connection. The app closes it when
   it stops.

### Receiving

1. The server writes each event as one Server-Sent Events message: the event ID, a signature of
   its shape and the payload (`id|signature|payload`).
2. The app finds the type by ID, checks the signature, decodes the payload with the generated
   codec and calls `Publish` on the type's `EventChannel<T>`. Handlers run in one batch, as for a
   local publish.
3. An event the app doesn't know is ignored: a type it didn't list in `Receive<T>()`, or one the
   server added in a newer version. An event whose shape changed (the server was deployed with a
   different `OrderUpdated`) is ignored too, because the signatures differ.
4. While idle, the server sends a heartbeat comment every 15 seconds
   (`o.HeartbeatInterval`), so proxies keep the connection open.

### Reconnecting

1. When the connection drops (network, server restart, deployment), the browser reconnects by
   itself after 2 seconds, and keeps trying.
2. When it is back, the app gets a new connection ID and publishes a `RealtimeReconnected` on
   `EventChannel<RealtimeReconnected>`. The first connection doesn't publish one.
3. A slow app that falls more than 256 events behind (`o.ConnectionBufferSize`) is disconnected
   by the server. It reconnects and gets `RealtimeReconnected` like after a drop.

### Delivery: at most once

Each event reaches each open connection at most once. There is **no replay**: events published
while an app was disconnected are lost. So when `RealtimeReconnected` arrives, reload whatever
those events would have changed:

```csharp
var orders = Api.ListOrdersQuery();   // or a Resource
Inject<EventChannel<OrderUpdated>>().Subscribe(_ => orders.Refetch());
Inject<EventChannel<RealtimeReconnected>>().Subscribe(_ => orders.Refetch());
```

A replay buffer, which resends what a connection missed during a short drop, may come later.

## Security

### Who may connect

Connecting runs the authorization of `AddRealtime`: `RequireAuthorization(...)` (signed in, or
the policies) or an explicit `AllowAnonymous()`. There is no default. The server reads the user
**when the connection opens**. Events go to the connection by the user and partition it had then.

After a sign-in, a sign-out or a tenant switch, reconnect so the server sees the new user:

```csharp
Inject<RealtimeClient>().Reconnect();
```

### Multi-tenant apps: partitions

In a multi-tenant app, events of one tenant must never reach another. Partition the connections:

```csharp
builder.Services.AddRealtime(o => o
    .RequireAuthorization()
    .PartitionBy(http => http.User.FindFirst("tenant")?.Value));
```

- The server computes the partition from the request, when the connection opens. The browser
  never says which tenant it is in.
- A `null` partition refuses the connection (403). A user without a tenant gets no events.
- **Every audience stays in the sender's partition.** When a server function handling a request
  from tenant A publishes to `Audience.All`, only tenant A's connections get it. The same holds
  for `Audience.User` and `Audience.Group`. Group names are per partition.
- To publish to another partition, server code must say so: `Audience.Partition("tenant-b")`
  (everyone there), or `realtime.InPartition("tenant-b").PublishAsync(evt, Audience.Group("ops"))`.
  Browsers can never choose a partition.
- Code that runs outside a request (a background service, a message handler) has no partition.
  It must use `InPartition(id)` or `Audience.Partition(id)`; `PublishAsync` throws otherwise.
- The backplane carries the partition with each event, so it holds across server nodes.
- After a tenant switch, call `RealtimeClient.Reconnect()`. With `NwUi.Data`, also call
  `QueryClient.Clear()` so no result of the previous tenant stays in the cache.

```csharp
// A background job that finished an import for one tenant:
await realtime.InPartition(job.TenantId).PublishAsync(new ImportFinished(job.Id), Audience.User(job.UserId));
```

### Publishing from the browser

By default, browser apps only receive. To let one app's user send something to others (a chat
message), **use a server function** that saves the message, then publishes it. It validates,
stores and authorizes in one place:

```csharp
public async Task SendAsync(string room, string text, CancellationToken ct)
{
    var message = await messages.AddAsync(room, user.Name, text, ct);
    await realtime.PublishAsync(new ChatMessage(message.Name, message.Text), Audience.Group("room:" + room), ct);
}
```

When the event needs no server logic (typing indicators, cursors), an app can publish directly.
Each type must be allowed on the server, with the audiences a client may use and a policy that
checks each event:

```csharp
builder.Services.AddRealtime(o => o
    .RequireAuthorization()
    .AllowClientPublish<Typing>(AudienceKinds.Group,
        (ctx, e) => ctx.IsInGroup(ctx.Audience.Value!) && e.Name == ctx.User.Identity!.Name)
    .LimitPublish(http => limiter.TryTake(http.User)));
```

```csharp
var realtime = Inject<RealtimeClient>();
await realtime.PublishAsync(new Typing(myName), to: Audience.Group("room:42"));
```

- A type without `AllowClientPublish<T>` gets **403**, and so does an audience kind the rule
  doesn't list. Clients can never publish to `Audience.Partition`.
- The policy sees the sender (`ctx.User`), its connection (`ctx.ConnectionId`,
  `ctx.IsInGroup(name)`), its partition and the audience, and returns whether to publish. A group
  check uses the sender's own connection only, so an app can't borrow another app's groups.
- A client publish stays in the sender's partition.
- The publish is a `POST /_nwui/live/publish` that carries a custom header. As with server
  function commands, a browser preflights a cross-site request with a custom header, so another
  site can't make a user's browser publish (CSRF). A request without it gets 400. Don't enable
  CORS for other origins on the realtime path.
- Bodies over 16 KB (`o.MaxPublishBodySize`) get 413. `o.LimitPublish(http => ...)` is your rate
  limit: return `false` for 429. `MapRealtime()` returns the route group, so ASP.NET Core rate
  limiting (`.RequireRateLimiting("chat")`) works too.
- The sender's own connection doesn't get its event (it already knows). Set
  `o.IncludeSelf = true` to send it there too.
- A refused publish throws `RealtimePublishException` in the app, with `StatusCode`.

### Skipping the sender

A server publish skips the connection that made the current request when the request carries the
app's connection ID in the `NwUi-Realtime-Connection` header. Client publishes send it. For
server function calls, add it with a [client filter](server-functions.md#client-filters):

```csharp
public sealed class RealtimeConnectionFilter(RealtimeClient realtime) : IServerClientFilter
{
    public Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
    {
        if (realtime.ConnectionId is { } id)
        {
            context.SetHeader("NwUi-Realtime-Connection", id);
        }

        return next(context);
    }
}
```

On the server, `IRealtimeContext.ConnectionId` is that ID, and `IRealtimeContext.Partition` the
request's partition. `o.IncludeSelf = true` turns the skipping off.

With `NwUi.ServerFunctions.Realtime` and `builder.AddServerInvalidation()`, commands with
`[Invalidates]` already send the header (their [pushed invalidations](data.md#push-invalidation-from-the-server)
skip the caller that way). Add the filter above only to skip the sender of your own events published
by other server function calls.

### Pushing query invalidations

`NwUi.ServerFunctions.Realtime` uses this connection to refresh other users' queries when a command
changes data: see [Push invalidation from the server](data.md#push-invalidation-from-the-server). Its
event (`nwui.invalidate`, carrying only an operation ID and an optional query key) shares the
connection, the partitions and the authorization described here. If `AddRealtime` lists events with
`Receive<T>()`, the invalidation event is added for you.

## Recipes

### Notifications

```csharp
// Server: a background job for one user.
await realtime.InPartition(tenant).PublishAsync(new Notification("Your export is ready", url), Audience.User(userId));
```

```csharp
// Browser: a toast host in the layout.
var toasts = new Signal<IReadOnlyList<Notification>>([]);
Inject<EventChannel<Notification>>().Subscribe(n => toasts.Value = [.. toasts.Value, n]);
```

### Chat

- Join rooms on the server: `IRealtimeGroups.AddUser(userId, "room:" + id)` when the user joins
  (checked against your data), or in `OnConnected`.
- Send through a server function that stores the message and publishes to
  `Audience.Group("room:" + id)`. The sender shows its own message right away and is skipped.
- On `RealtimeReconnected`, reload the room's latest messages.

The [realtime sample](../samples/Realtime) is a minimal chat with a direct client publish
instead.

### Presence, light

"Who else is looking at this?" without a presence server:

1. When a page opens, call a server function that adds the caller's connection to
   `"doc:" + id` and publishes `Viewing(id, name)` to the group.
2. Every viewer answers once with its own `Viewing` (through the same server function), so the
   newcomer learns who is there.
3. On leaving, publish `Left(id, name)`. On `RealtimeReconnected`, publish `Viewing` again.

This is best effort (a closed tab sends nothing). Expire entries that haven't been refreshed in
a minute, and refresh every 30 seconds.

### Multi-tenant

```csharp
builder.Services.AddRealtime(o => o
    .RequireAuthorization()
    .PartitionBy(http => http.User.FindFirst("tenant")?.Value)
    .OnConnected((http, connection) =>
    {
        if (http.User.IsInRole("Admin"))
        {
            http.RequestServices.GetRequiredService<IRealtimeGroups>().Add(connection.Id, "admins");
        }

        return Task.CompletedTask;
    }));

// In a server function for tenant A: reaches tenant A's admins only.
await realtime.PublishAsync(new InvoicePaid(id), Audience.Group("admins"));
```

## Several server nodes

Events published on one node must reach connections on the others. `IRealtimeBus` is the
backplane: every publish goes through it, and each node delivers it to its own connections. The
default, `InMemoryRealtimeBus`, serves one node. For more, use [Redis](#redis) or
[your own bus](#your-own-bus) over a message broker or your database.

Delivery is at most once: messages published while a node has lost its broker don't reach that
node's connections. When the broker is back, the node closes its connections. The apps reconnect and
get `RealtimeReconnected`, so what they [reload then](#reconnecting) is up to date again. During the
outage they show the data they have.

If the broker is down when a node starts, the app starts anyway and logs an error. It tries again for
each browser app that connects; those get a 500 until it works, and keep reconnecting. While the
broker is down, `PublishAsync` throws.

Group membership lives on the node that holds the connection, so add connections to groups in
`OnConnected` or from a request handled by that node (or use `AddUser`, which applies on every
node the user connects to later).

### Redis

Add `NwUi.Realtime.Redis` to the server, on every node:

```csharp
builder.Services.AddSingleton<IConnectionMultiplexer>(
    ConnectionMultiplexer.Connect("redis:6379,abortConnect=false"));
builder.Services.AddRealtime(o => o.RequireAuthorization().UseRedis());
```

| Call | Connection |
|---|---|
| `o.UseRedis()` | The `IConnectionMultiplexer` the app has registered. Use this when something else in the app uses Redis too, such as the [idempotency store](server-functions.md#redis): they share one connection |
| `o.UseRedis("redis:6379")` | Its own, from a StackExchange.Redis configuration string |

- **Give each app its own prefix when several share a Redis server:**
  `o.UseRedis(r => r.ChannelPrefix = "shop:")`. The default is `nwui:`, which makes the channel
  `nwui:realtime`. Apps with the same prefix receive each other's events. A separate database number
  doesn't help: Redis channels ignore it.
- Events use pub/sub only. Nothing is stored in Redis.
- **Keep the server private.** Whoever can publish to the channel can send events to your users, in
  any partition.
- `UseRedis()` needs StackExchange.Redis 2.13.26 or later; 3.x works too.
- With several multiplexers in the app, pick one:
  `o.UseBus(sp => new RedisRealtimeBus(sp.GetRequiredKeyedService<IConnectionMultiplexer>("events")))`.

### Your own bus

Implement `IRealtimeBus`:

```csharp
public interface IRealtimeBus
{
    // Sends the message to every node, this one included.
    ValueTask PublishAsync(RealtimeMessage message, CancellationToken cancellationToken);

    // Calls handler with every message any node publishes, until the result is disposed.
    // Calls missed when messages may have been lost and new ones arrive again.
    ValueTask<IAsyncDisposable> SubscribeAsync(Action<RealtimeMessage> handler, Action missed, CancellationToken cancellationToken);
}
```

A message travels between nodes as bytes. `message.ToBytes()` makes them, and
`RealtimeMessage.TryParse(bytes, out var message)` reads them. The bytes are versioned; don't read or
change them. `TryParse` returns `false` for bytes from an NwUi version this node can't read, as may
happen during a rolling deployment: skip the message.

```csharp
// Sending
await broker.SendAsync("nwui", message.ToBytes(), cancellationToken);

// Receiving
if (RealtimeMessage.TryParse(bytes, out var message))
{
    handler(message);
}
```

- Complete `SubscribeAsync` only when the subscription is in place, so no later message is missed.
- Call `handler` with one message at a time, in the order they were published, to keep events in
  order. It doesn't wait for the connections, and may be called from any thread.
- Reconnecting to the broker is the bus's job. Call `missed` **after** each interruption, once the
  subscription is back: it closes the node's connections, so the apps reload. Without it they keep
  showing old data, and nothing tells them. A bus on a broker that replays what a node missed never
  calls it.
- `Partition` and `Audience` are public, for a bus that wants a topic per tenant.

Register the bus with one of:

| Call | The bus is |
|---|---|
| `o.UseBus<MyBus>()` | A singleton the container creates, with its constructor's services, and disposes |
| `o.UseBus(sp => new MyBus(...))` | A singleton your delegate creates; the container disposes it |
| `o.UseBus(bus)` | Your instance; you dispose it |

Each node subscribes once, when the app starts, if the app calls `MapRealtime()`.

## Transports

The default transport is Server-Sent Events for events, and a `POST` for client publishes
(`o.UseSse()` on both sides, implied). It needs nothing beyond HTTP, passes through proxies and
reconnects in the browser.

The transport is pluggable: `IRealtimeTransport` in the browser (`o.UseTransport(...)`) and
`IRealtimeServerTransport` on the server. The wire envelope, the audiences, the partitions and the
channels don't depend on it. These two interfaces, and the types only a transport uses
(`RealtimeHub`, `IRealtimeReceiver`, `RealtimePublication`), are experimental until a second
transport has proven them: using them is build error `NWUIEXP001`, which you turn off with
`<NoWarn>$(NoWarn);NWUIEXP001</NoWarn>`, and they may change in any release. Everything else in this
guide works without them. A SignalR transport (`NwUi.Realtime.SignalR`) is planned. It will
plug in with the same `AddRealtime` options, without changes to event types or components.

## Diagnostics

Build errors from the NwUi source generator:

| Code | Cause | Fix |
|---|---|---|
| `NWUI207` | An event type has a member the codecs can't handle (a `Stream`, a delegate, an interface) | Use [server function DTO](server-functions.md) types |
| `NWUI213` | The `AddRealtime` options aren't calls made directly on the lambda's parameter, unconditionally: a method group, an `if`, a helper method, or both `UseJson()` and `UseMessagePack()` | Write `o => o.UseMessagePack().Receive<A>()` |
| `NWUI214` | A type is listed twice in `Receive<T>()` | List each type once |
| `NWUI215` | Two event types have the same ID (`[RealtimeEvent("...")]`, or the same full name) | Give each a unique ID |
| `NWUI216` | An event type is abstract or generic, or its `[RealtimeEvent]` ID has characters other than ASCII letters, digits, `.`, `_` and `-` | Use a concrete type and a valid ID |

At run time:

| Symptom | Cause |
|---|---|
| `InvalidOperationException` at startup from `MapRealtime()` | `AddRealtime` didn't call `RequireAuthorization` or `AllowAnonymous`, or wasn't called |
| `InvalidOperationException` from `AddRealtime` saying it wasn't rewritten | The source generator didn't run: the project doesn't reference the package (only a transitive project reference), or `InterceptorsNamespaces` was changed |
| `ArgumentException` from `PublishAsync` | The type isn't an event type of this app (or server): it doesn't implement `IRealtimeEvent`, the project doesn't see it, or `Receive<T>()` left it out |
| `InvalidOperationException` from `PublishAsync` on the server | Connections are partitioned, and the code runs outside a request: use `InPartition(id)` |
| `InvalidOperationException` at startup saying `AddServerInvalidation()` needs the realtime connection | The browser app calls `builder.AddServerInvalidation()` but not `builder.Services.AddRealtime()` |
| `InvalidOperationException` from the server's `AddServerInvalidation()` | `AddRealtime` wasn't called before it |
| The connection gets 401 or 403 | Not signed in, a policy failed, or `PartitionBy` returned `null` |
| `RealtimePublishException` 400 / 403 / 404 / 409 / 413 / 415 / 429 | A publish without the header, or with a bad audience / no `AllowClientPublish` rule, a refused audience or policy / an event the server doesn't know / an event with another shape on the server (redeploy both sides) / too large / bad content type / `LimitPublish` refused |
| Events arrive late in batches, or not at all | A proxy buffers the response. The server sends `X-Accel-Buffering: no`. Turn off buffering for the realtime path in other proxies |

To see the traffic, open the browser's network tab: the `_nwui/live` request is an
`EventStream`, and its messages are `id|signature|payload`.

## Limitations

- **ASP.NET Core only.** The server package needs ASP.NET Core. There is no NetWasm wasi:http
  server side yet.
- **No replay.** Delivery is at most once; refetch on `RealtimeReconnected`.
- **Browsers limit connections.** Over HTTP/1.1, a browser keeps at most 6 connections per
  server, and each tab of an app holds one. Serve over HTTP/2 (the default with HTTPS in Kestrel)
  to avoid this.
- **Groups are per node.** See [Several server nodes](#several-server-nodes).
- **One connection per app.** Two apps on one page (see [Embedding](embedding.md)) each open
  their own.

## Size

An app that doesn't reference `NwUi.Realtime` doesn't change. An app that does gets the client,
the transport and a small JavaScript module: about 14 KB raw and 3 KB Brotli of `.wasm` with one
event type, plus 825 bytes of JavaScript.

Each further event type costs about 2.8 KB raw when a component subscribes to it, and about
1.4 KB when the app only registers it. Most of an event type is shared code; per type, the app
gets:

- the type itself (a record is about 600 bytes);
- the reader of its format, and its writer only if the app publishes from the browser;
- a small sealed codec class, its `EventChannel<T>` and a registration;
- where a component subscribes: `Inject<EventChannel<T>>()` and your handler.

The generator can't tell which types a browser app subscribes to (components can live in other
assemblies), so it registers every marked type the client project sees. To drop the ones an app
never uses, list the ones it does with `Receive<T>()`. See
[Benchmarks](benchmarks.md#realtime-events) for the measurements.
