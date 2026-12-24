# Shared queries (preview)

`NwUi.Data` lets several components read the same data with one load. When a page is rendered on
the server, the result goes into the page, so the browser does not fetch it again when it
hydrates (takes over the server's markup).

Use it instead of [`Resource<T>`](async.md) when several components need the same data, or when a
server render should hand its data to the browser. `Resource<T>` keeps working as before for local
work. The package is optional: an app that does not reference it pays nothing.

It is a preview. It covers shared reads, [commands](#commands) (writes as component state),
[invalidation](#invalidation) (load reads again after a write) and an opt-in [cache](#caching) that
keeps results after the page that read them is gone. There is no prefetch and no background refetch
on a timer or on window focus. The design is in
[designs/0005](../designs/0005-queries-and-hydration.md).

## Register the client

In the browser app, add one `QueryClient` with `AddQueries()`:

```csharp
using NetWasm.UI.Data;

var builder = NetWasmApp.CreateBuilder();
builder.Services.AddServerClient<IWeatherApi>();
builder.AddQueries();          // any order with the other registrations

var app = builder.Build();
app.Mount<AppRoot>("#app");
```

- The client is created on first use and disposed by `app.Stop()`. Every root and page of the app
  shares it.
- Without `AddQueries()` (and without a `QueryClient` in the services), creating a query throws,
  and the message tells you how to register one.

A server render needs no registration. Each `ServerRenderer` render, and so each ASP.NET Core
request or NetWasm wasi:http request, gets its own client automatically, so nothing is shared
between users. If you pass a client in a render's services, create it for that render. Never
register it as a singleton: using one client in a second server render throws, instead of showing
one user's results to another.

## Read a query from a Server Function

With [Server Functions](server-functions.md), reference `NwUi.Data` in the project that declares
the contract. The generator then adds a `…Queries` class with two helpers per operation:

```razor
@using NetWasm.UI.Data
@inject IWeatherApi Api
@code {
    private Query<WeatherForecast[]> forecasts = null!;

    partial void OnInit() => forecasts = Api.GetForecastQuery();
}
```

The helpers drop the `Async` suffix from the operation's name:

- `Api.GetForecastQuery(args)` reads the operation as a shared query. Call it while building a
  component, like `Inject<T>()`. The reader is disposed with the component.
- `Api.GetForecastRequest(args)` returns the `QueryRequest<T>` to compose with `Query.Create`. For
  example, read it again whenever a signal changes:
  `Query.Create(() => Api.SearchRequest(term.Value))`.

A `Query<T>` reads like a `Resource<T>`: `Value`, `Latest`, `State`, `Loading`, `Error`, `Peek()`
and `Refetch()`. Its loads count toward the nearest `Suspense` and toward what a server render
waits for. A failed load reaches the nearest `ErrorBoundary` through `Value`.

The key is the operation's ID plus its arguments. A DTO argument adds one value per property, in
declaration order. The result is transferred to the browser only if the operation allows it
(`[Query(Transfer = true)]`). It is versioned by the operation's signature and the server's format
(JSON or MessagePack), so a client built from other code, or one that uses another format, loads
again instead of reading a mismatched value.

Only `[Query]` operations get these helpers. Commands get a `…Command()` helper instead; see
[Commands](#commands).

`samples/Ssr` has a `/shared` page where two components read one query through the generated
`SearchQuery`.

## Read a query without Server Functions

Build the request yourself. Keep the operation's key in a static field and add the arguments per
read:

```csharp
private static readonly QueryKey SearchKey = QueryKey.Create("quotes.search");
private static readonly QueryTransfer<string[]> Lines = new("lines1", Serialize, Deserialize);

public static QueryRequest<string[]> Search(IQuoteSource source, string term) =>
    new(SearchKey.With(term), ct => source.SearchAsync(term, ct)) { Source = source, Transfer = Lines };

// in a component, while building:
var matches = Query.Create(Search(Inject<IQuoteSource>(), term));
```

A request is the key and the load function. `Source`, `Transfer` and `Cache` (see
[Caching](#caching)) are optional `init` properties. To change one for a single reader, copy the
request: `Search(source, term) with { Transfer = null }`.

- **Key:** `QueryKey.Create(operation)` takes a stable ID; `key.Operation` returns it. `With` adds
  typed arguments in order: `string?`, `int?`, `long?`, `bool?`, `Guid?`, `decimal?`, `DateTime?`
  and `TimeSpan?` (both as ticks). Pass an enum as `(long)value`. Each `With` allocates one string.
  The encoding is length-prefixed and culture-independent: null, `""`, delimiters, argument types
  and argument order all give different keys. Keys are written into the page, so never put a
  credential or a private identifier in one.
- **Source:** readers share an entry only when both the key and `Source` match (by reference). Pass
  the service that loads the data, such as a per-user proxy, so different users or tenants never
  share entries.
- **Transfer:** `QueryTransfer<T>(version, serialize, deserialize)` lets a server render write the
  result into the page. Change the version whenever the format changes. Without a transfer, readers
  still share the load, but the browser loads the query itself.

## How readers share a load

- **Entry:** the first reader of a key creates the entry and starts its load. Later readers join
  it. A refetch is shared too, and the last value stays visible while it runs. An answer that a
  newer load has superseded is ignored.
- **Lifetime:** each reader leaves the entry when its component is removed. Removing a reader does
  not cancel the others' work. When the last reader leaves, its load is cancelled and the entry is
  dropped. A later reader loads again. With a [cache](#caching), a loaded entry is kept for its
  `CacheTime` instead.
- **Reactive arguments:** with `Query.Create(() => request)`, the reader switches entries only when
  the key or source changes. Returning `default` reads nothing.

## Clear queries when the user changes

Call `QueryClient.Clear()` after sign-in, sign-out or a tenant switch. Running loads are cancelled
and active readers load again. An answer that `Clear()` has superseded is ignored. Entries the
[cache](#caching) keeps are dropped too, so a kept result of the previous user is never shown.

## Commands

A command is a write as state a component can bind to. `Pending`, `Error` and `Result` are tracked
reads, so a button disables itself and a form shows the failure next to it. With Server Functions,
the generator adds a `…Command()` helper for every command operation. From `samples/Ssr`'s Quotes
page, trimmed:

```razor
<form id="add-quote" @onsubmit="() => _ = AddAsync()">
    <input id="quote-text" @bind="text" />
    <button disabled="@add.Pending">Add</button>
    @if (add.Error != null) {
        <p class="error">@add.Error!.Message</p>
    }
</form>

@using NetWasm.UI.Data
@using NetWasm.UI.ServerFunctions
@inject IQuoteApi Api

@code {
    private Command<NewQuote, ServerVoid> add = null!;
    private readonly Signal<string> text = new("");

    partial void OnInit() => add = Api.AddCommand();

    private async Task AddAsync()
    {
        if (await add.RunAsync(new NewQuote(text.Value)))
        {
            text.Value = "";
        }
    }
}
```

- `Command<TResult>` runs a command without arguments; `Command<TArgs, TResult>` takes one
  argument, or a tuple for several: a `Task<Note> UpdateAsync(int id, EditNote note, …)`
  operation gives `UpdateCommand()`, a `Command<(int id, EditNote note), Note>`. A command
  without a result has `ServerVoid` as `TResult`.
- `RunAsync` returns `true` when the command succeeded. It never throws: the failure (with
  Server Functions a `ServerFunctionException`, or a `ServerConflictException` for 409) is in
  `Error` until the next run or `Reset()`. `Result` keeps the last successful result.
- When a run starts while another is pending, the state follows the latest run.
- Without Server Functions, wrap any delegate:
  `new Command<string, Note>((name, ct) => api.RenameAsync(name, ct))`.

## Invalidation

After a write, the reads it changed must load again. `QueryClient.Invalidate` loads the active
entries it matches again:

- `Invalidate(QueryKey key)`: one key (one operation with one set of arguments).
- `Invalidate(string operation)`: every key of an operation, whatever its arguments. With
  Server Functions, pass the generated ID: `Invalidate(NotesApiOperations.ListAsync.Id)`.
- `Invalidate(Func<QueryKey, bool> match)`: every key the predicate selects, for example
  `key => key.Operation.StartsWith("notes-api.", StringComparison.Ordinal)`.

Get the client with `Inject<QueryClient>()`. For each matched entry:

1. A running load is cancelled and started again (it may have read the data before the write).
2. Readers keep showing their current value while it loads (`Latest`), so the page doesn't
   flash back to its loading state.
3. When the new value arrives, every component that reads it renders again.

It covers every source: readers with different `Source`s are all invalidated. An entry that
nobody reads but the [cache](#caching) keeps is marked stale instead: it loads again when a
reader comes back, and shows the kept value meanwhile. A key with no entry is ignored.

With Server Functions you rarely call it yourself. A command's `[Invalidates]` list does it when the
command succeeds, before the call returns, whether the command runs through a `…Command()` helper or
a direct interface call. See [Server Functions: Invalidation](server-functions.md#invalidation).

## Push invalidation from the server

Refresh other users' pages when a command changes data they show. A user updates an order, and
every open order list loads again.

`[Invalidates]` refreshes only the app that ran the command. Other users who look at the same data
still see the old value until they load it again. With `NwUi.ServerFunctions.Realtime` the server
tells them. When a command succeeds, it pushes the IDs of the queries the command invalidates to the
other browser apps, over the app's [realtime](realtime.md) connection. Those apps invalidate the
queries as if they had run the command themselves.

The push carries **only the query's operation ID** (and, for targeted pushes, a query key), never
the data. Each app loads the new data with its own server function call, with its own user's
authorization.

The [LiveOrders sample](../samples/LiveOrders) is the code on this page: an order list that
refreshes by itself and an edit form that holds its value.

### Set it up

| Project | Package |
|---|---|
| Shared | `NwUi.ServerFunctions.Realtime` (with `NwUi.ServerFunctions` and `NwUi.Data`) |
| Client | `NwUi.ServerFunctions.Realtime` and `NwUi.Realtime` |
| Server (ASP.NET Core) | `NwUi.ServerFunctions.Realtime.AspNetCore` (with `NwUi.ServerFunctions.AspNetCore` and `NwUi.Realtime.AspNetCore`) |

The contract doesn't change: the `[Invalidates]` lists you already have are what is pushed.

```csharp
public interface IOrdersApi : IServerContract
{
    [Query]
    Task<Order[]> ListAsync(CancellationToken ct);

    [Query]
    Task<Order?> GetAsync(int id, CancellationToken ct);

    [Invalidates(nameof(ListAsync), nameof(GetAsync))]
    Task<Order> SaveAsync(int id, string status, int version, CancellationToken ct);
}
```

In the browser app, add the realtime connection and invalidation after the queries:

```csharp
builder.Services.AddServerClient<IOrdersApi>();
builder.AddQueries();
builder.Services.AddRealtime();
builder.AddServerInvalidation();
```

On the server, add invalidation after realtime:

```csharp
builder.Services.AddServerService<IOrdersApi, OrderStore>(o => o.RequireAuthorization());
builder.Services.AddRealtime(o => o.RequireAuthorization());
builder.Services.AddServerInvalidation();

app.MapServerFunctions();
app.MapRealtime();
```

If `AddRealtime` lists its events with `Receive<T>()`, you don't have to list the invalidation
event: referencing the package adds it. The connection opens when the app starts.

### What happens when a command succeeds

Alice and Bob both have the order list open. Bob saves order 1:

1. Bob's `SaveAsync` call succeeds. Bob's own app invalidates `ListAsync` and `GetAsync` at once,
   before his `await` returns, as without push.
2. The server pushes `{ op: "orders-api.list" }` and `{ op: "orders-api.get" }` to every other
   connection in Bob's [partition](#who-gets-the-push). Bob's own connection is skipped: his call
   carries its connection ID in the `NwUi-Realtime-Connection` header, which the package adds.
3. Alice's app collects what arrives for about 100 ms (plus a random 0–50 ms, so a thousand
   browsers don't all reload at the same instant). Operations it doesn't read are ignored.
4. It invalidates the matching queries in one pass. Each query that a component on screen reads
   loads again, once, however many readers and invalidations it has. A query that nobody reads but
   the [cache](#caching) keeps is only marked stale: it loads when a reader comes back.
5. While it loads, Alice still sees the old list (`Latest`), not a loading state. When the new
   list arrives, her view renders again with Bob's change.

So **the list updates too**, not only its cache: every component that shows the query shows the new
value. If the push fails (the server can't publish), Bob's command still succeeds; the other apps
catch up on their next load.

### Choose Apply or Hold

Reloading is right for a list, but not for a form the user is editing: if Bob changes a booking
while Alice edits it, her fields must not change under her hands. A reader chooses:

- **Apply** (the default): the query shows the new value as soon as it has loaded. Lists, details,
  dashboards.
- **Hold**: `HoldRemoteChanges()` keeps showing the value the query had, and tells the reader that
  there is a newer one. Edit forms.

```csharp
// Apply: the list shows other users' changes.
orders = api.ListQuery();

// Hold: the form keeps the order it loaded.
order = api.GetQuery(1).HoldRemoteChanges();
```

`HoldRemoteChanges()` returns a `HeldQuery<T>`. Its members are tracked, like a query's:

| Member | |
|---|---|
| `Value` | The held value: the first value the query loaded, this app's own saves, or the value taken with `Accept()` |
| `Changed` | `true` when the data changed elsewhere and `ChangedValue` is newer than `Value` |
| `ChangedValue` | The newer value, while `Changed` |
| `Accept()` | Takes `ChangedValue` as `Value` and clears `Changed` |
| `Query` | The query itself: `Query.Value` is always the latest value |
| `Peek()` | `Value` without tracking |

What happens when Bob saves an order that Alice's form holds:

1. The push arrives, and the order's query loads again. **The query is shared**: Alice's order list
   (Apply) shows Bob's change.
2. Alice's form still shows `Value`, the order she started editing. `Changed` turns `true` and
   `ChangedValue` holds Bob's order.
3. Alice decides. `Accept()` takes Bob's order into the form; or she saves anyway, and the version
   check refuses it (see the recipe below).
4. If the query reloads and its value equals the held one again (records compare by value), `Changed`
   turns back to `false`.

Alice's **own** saves are always applied: her command marks the operations it invalidates as
changed locally, so her held form takes the saved order (and its new version) without a notice.
When the query's arguments change (the form opens another order), the hold starts over.

Holding costs one small object per holding reader. Readers that don't hold pay nothing.

### Recipe: an edit form that doesn't change under the user

The form holds the order, keeps a draft of the field, sends the version it shows, and shows a notice
when someone else changed the order. This is the sample's `OrdersRoot`, trimmed:

```csharp
private readonly Signal<string> status = new(string.Empty);
private readonly Signal<string> result = new(string.Empty);
private HeldQuery<Order?> order = null!;

protected override Node Build()
{
    api = Inject<IOrdersApi>();
    order = api.GetQuery(1).HoldRemoteChanges();

    // The draft follows the held order: when it first loads, after this app's own save, and after Accept().
    _ = new Effect(() => status.Value = order.Value?.Status ?? string.Empty);

    return Main(
        When(() => order.Changed, () => P(Class("notice"),
            Text(() => "Someone else changed this order to \"" + order.ChangedValue?.Status + "\". "),
            Button(OnClick(order.Accept), "Load their version"))),
        Label("Status ", Input(Spread(Bind(status)))),
        P("Version ", Text(() => order.Value?.Version.ToString() ?? "")),
        Button(OnClick(Save), "Save"),
        P(Text(() => result.Value)));
}

private async void Save()
{
    if (order.Peek() is not { } current)
    {
        return;
    }

    try
    {
        // The version the form shows: if someone saved after it was loaded, the server answers 409.
        var saved = await api.SaveAsync(current.Id, status.Peek(), current.Version, default);
        result.Value = "Saved version " + saved.Version + ".";
    }
    catch (ServerConflictException e)
    {
        result.Value = "Conflict: " + e.Message;
    }
}
```

On the server, `SaveAsync` refuses a stale version with `ServerConflictException` (see
[Optimistic concurrency](server-functions.md#optimistic-concurrency-409-conflict)):

```csharp
if (order.Version != version)
{
    throw new ServerConflictException("Order " + id + " was changed by someone else (now version " + order.Version + ").");
}
```

Hold and the version check do different jobs, and a form needs both. Hold tells the user early, while
they edit; the version check is what makes it safe, because a push can arrive late or not at all
(the connection was down).

### React to a change your own way

`Changed` is an ordinary tracked value, so any reaction is plain reactivity: show a toast, disable the
Save button, or accept automatically while the form has no edits.

```csharp
// Accept at once while the user hasn't typed anything.
_ = new Effect(() =>
{
    if (order.Changed && status.Value == order.Peek()?.Status)
    {
        order.Accept();
    }
});
```

To ignore other users' changes entirely for one reader, hold and never accept. To ignore them for a
whole query, don't invalidate it on the server (see [Who gets the push](#who-gets-the-push)).

### Who gets the push

- **Partitions.** Pushes go through the realtime connection, so they follow its
  [partitions](realtime.md#multi-tenant-apps-partitions). In a multi-tenant app, partition by tenant
  and a command of tenant A reaches only tenant A's apps. The browser never chooses a partition.

  ```csharp
  builder.Services.AddRealtime(o => o
      .RequireAuthorization()
      .PartitionBy(http => http.User.FindFirst("tenant")?.Value));
  builder.Services.AddServerInvalidation();
  ```

- **Audience per command.** By default every connection in the partition gets the push. For
  per-user data (a cart), push only to the user's other tabs and devices, or not at all:

  ```csharp
  [Invalidates(nameof(GetCartAsync))]
  [BroadcastInvalidations(InvalidationAudience.User)]   // or InvalidationAudience.None
  Task AddToCartAsync(int productId, CancellationToken ct);
  ```

- **Tenant switch and sign-out.** Call `QueryClient.Clear()` so that no kept result of the previous
  tenant is shown, and `RealtimeClient.Reconnect()` so the connection gets the new partition.
- **Other contracts.** `[Invalidates(typeof(IStockApi), nameof(IStockApi.LevelAsync))]` is pushed like
  the others; apps that read stock levels load them again.
- **From jobs and webhooks.** Inject `IServerInvalidator` (see
  [Server Functions: Push to other browsers](server-functions.md#push-to-other-browsers)).

### Reconnects and missed pushes

A push is delivered at most once: an app whose connection is down misses it. When the connection
comes back, the app invalidates **every** query, since it can't know what it missed: active queries
load again, kept ones are marked stale. Holding readers keep their value and get `Changed` if the
data changed meanwhile.

Pushes that arrive close together are applied once, after the short wait in step 3 above. A query
named by several pushes, or by both its operation and a key, loads once.

### Security

- Only operation IDs and query keys are sent. A query key contains the query's arguments (the order
  ID 42), so push a key only to users who may know it; the default command pushes send no key at all.
- Every refetch is an ordinary call: the server authorizes it as usual, so an app that isn't allowed
  to read the data gets nothing new.
- The partition comes from the server (`PartitionBy`), never from the browser.
- The `NwUi-Realtime-Connection` header only says which connection to skip. If the browser app calls
  the server on another origin, allow the header in the server's CORS policy.

### Size

Apps that don't reference `NwUi.ServerFunctions.Realtime` don't change. In the hosted Weather app
with one query (see [benchmarks](benchmarks.md#push-invalidation)), push invalidation adds
12,407 bytes raw / 2,905 Brotli to the same app that refetches the query by hand from its own
realtime event, and 29,844 / 6,654 to the app without realtime. Holding one reader adds
1,954 / 609 more. A pushed invalidation is one small event; the refetch is an ordinary query call.

## Caching

Keep a result for a while after the last reader leaves, so coming back to a page shows it at once.
By default an entry lives only while a component reads it: navigate from a list to a detail page
and back, and the list loads again, showing its loading state first.

Use it for data that many pages show and that changes rarely: a product catalog, the
signed-in user's profile, a list of countries. Leave it off for data that must always be
current, such as a stock count before checkout, or a value the user is editing elsewhere.
The default (no cache) is the cheapest: an app that never sets a cache pays nothing for it.

With Server Functions, set it on the operation:

```csharp
public interface ICatalogApi : IServerContract
{
    [Query(StaleTime = 30, CacheTime = 300)]   // seconds
    Task<Product[]> ListAsync(string category, CancellationToken cancellationToken);
}
```

Every `ListQuery(...)` and `ListRequest(...)` then carries a `QueryCache`. Without Server
Functions, set `Cache` on the request. Create the `QueryCache` once, in a static field:

```csharp
private static readonly QueryCache Catalog = new() { StaleTime = TimeSpan.FromSeconds(30), CacheTime = TimeSpan.FromMinutes(5) };

new QueryRequest<Product[]>(ListKey.With(category), ct => api.ListAsync(category, ct)) { Source = api, Cache = Catalog }
```

To change it for one read, copy the request: `Api.ListRequest("tea") with { Cache = null }`
reads without a cache, and `with { Cache = new() { CacheTime = TimeSpan.FromMinutes(1) } }`
uses other times. Pass the request to `Query.Create`.

### CacheTime: how long an unread result is kept

`CacheTime` starts when the last reader leaves. For `CacheTime = 300`:

1. The list page reads `ListQuery("tea")`. The entry loads.
2. The user opens a product. The list page is removed, so the entry has no reader. It is kept,
   and a timer of 300 seconds starts. A load still running is cancelled; an entry that has no
   value yet (its first load did not finish or failed) is dropped at once.
3. The user goes back after 20 seconds. The list page joins the kept entry, the timer is
   ignored, and the list shows at once.
4. The user leaves again: the 300 seconds start over.
5. Nobody comes back within 300 seconds: the entry and its value are dropped. The next reader
   loads again, as without a cache.

An entry has at most one timer. When it fires early (the entry was read again meanwhile), it
waits for the time that is left.

### StaleTime: when a kept result is loaded again

`StaleTime` says how long a result is fresh after its load finished. It decides what
happens when a reader comes back to a kept entry. For `StaleTime = 30`:

- **Fresh** (less than 30 seconds since the load): the reader gets the kept value and no
  request is made.
- **Stale** (30 seconds or more): the reader still gets the kept value at once, and one load
  starts in the background (*stale-while-revalidate*). `Latest` shows the kept value,
  `Loading` is `true`, and components render again when the new value arrives. Other readers
  that join meanwhile share that load.

With `StaleTime = 0` (the default) a kept value is always stale: coming back shows it and loads
again. That is a good start for most data: the page shows at once and is current a moment
later. Raise `StaleTime` to save the request when a slightly old value is fine.

A reader that joins an entry another component is reading never starts a load, fresh or not:
it is the same value that component shows. A cache does not refetch on a timer while the
data is read; call `Refetch()` or [invalidate](#invalidation) for that.

### Several readers with different times

Readers of one key share one entry, so they share its times. The entry uses the shortest
`StaleTime` and the longest `CacheTime` of the readers that joined it while it lives: one
reader that needs current data makes the entry stale sooner, and one that wants it kept keeps
it longer. A reader without a cache counts as `StaleTime = 0` and `CacheTime = 0`. The times
are reset when the entry is dropped.

### Invalidation and Clear

[Invalidation](#invalidation) works on kept entries too. An entry that has readers loads again
at once, as before. A kept entry that nobody reads is marked stale and does not load: the next
reader to come back sees the kept value while it loads, whatever its `StaleTime`. So after a
command that changes the catalog, every page that shows it is current when the user reaches it,
without loading pages the user never opens again.

`QueryClient.Clear()` drops every entry, kept ones included; see
[Clear queries when the user changes](#clear-queries-when-the-user-changes).

### Server renders and memory

A server render ignores the cache: each render has its own client, which is dropped with the
render, so there is nothing to keep. The browser's cache starts empty after hydration, with
the transferred values as its first entries.

There is no size limit: a kept entry holds its value until its `CacheTime` ends. Keep
`CacheTime` to minutes for keys with many argument values (a search term, a page number), or
leave the cache off for those reads. An entry with a cache allocates one small bookkeeping
object, and one timer while it is kept. Entries without a cache allocate nothing more.

For caching by the browser's HTTP cache and by proxies, which keeps the *response* rather than
the result, see [Server Functions: HTTP caching](server-functions.md#http-caching). The two
work together: when a client-cache entry loads again, a `304 Not Modified` saves sending the body.

## Server rendering and hydration

**On the server**, the first reader of a transferable key loads it. The render waits for it within
the resource deadline (`ServerRenderOptions.Timeout`), like a keyed `Resource`.

- Each successful result is recorded once in the page's `nwui-state` payload, under a `$:` prefix
  that cannot collide with your `Resource.Create(key, ...)` keys.
- Errors and non-transferable results are never written.
- A partial render transfers only what has finished.

**In the browser**, when the first root mounts (initial hydration), the first reader takes the
value and seeds the entry synchronously. The adopted markup matches and no request is made. Other
readers of the key join that entry.

- When that mount ends, values nobody took are dropped, so a later navigation never shows an old
  server result.
- A missing value starts one shared load.
- A corrupt value, or one with another version, also starts a load and reports a diagnostic that
  names only the operation (never the arguments or the value). By default it goes to the console's
  error output; set `QueryClient.OnDiagnostic` to route it elsewhere.

Pages that transfer per-user data must not be cached by shared caches. On ASP.NET Core,
`MapNetWasmUI` sends `Cache-Control: private, no-cache` with every page it writes.

To test hydration, render on the server and mount the result with
`TestRenderer.Hydrate(root, result.State, services)` (NwUi.Testing).

## Cost

Measured in Wasm (`wasmtime run WasmBench.wasm queries`; see
[benchmarks](benchmarks.md#shared-queries-variant)):

| Operation | Bytes allocated |
|---|---:|
| `key.With(term)` | 72 (the key string) |
| Reading `Value` of a loaded query | 0 |
| A reader joining and leaving an entry | 248 |
| A standalone `Resource.Create(fetch)`, for comparison | 480 |

The hosted `--ssr` Weather template with `GetForecastQuery()` publishes a smaller `.wasm` than the
same page with a keyed `Resource`: 1,605,759 / 377,744 bytes (raw / Brotli 11) against
1,949,564 / 448,408. The query reads the result with the operation's generated codec, so the
template's System.Text.Json context, which the resource used, is trimmed away. Apps that don't
reference `NwUi.Data` are unchanged. `dotnet new netwasm-ui-hosted --fullstack --ssr` creates that app; see
[Fullstack template](benchmarks.md#fullstack-template) for its size, requests and throughput.
