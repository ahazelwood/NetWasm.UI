# Shared queries (preview)

`NwUi.Data` lets several components read the same data with one load. A server render
hands the result to the browser, so hydration does not fetch it again. It is optional: an
app that does not reference it pays nothing, and `Resource<T>` keeps working as before for
local work. The design is in [designs/0005](../designs/0005-queries-and-hydration.md).

It is a preview. It covers shared reads, [commands](#commands) (writes as component state),
[invalidation](#invalidation) (load reads again after a write) and an opt-in
[cache](#caching) that keeps results after the page that read them is gone. There is no
prefetch and no background refetch on a timer or on window focus.

## Register the client

In the browser, add one `QueryClient` per app:

```csharp
using NetWasm.UI.Data;

var builder = NetWasmApp.CreateBuilder();
builder.Services.AddServerClient<IWeatherApi>();
builder.AddQueries();          // any order with the other registrations

var app = builder.Build();
app.Mount<AppRoot>("#app");
```

The client is created on first use and disposed by `app.Stop()`. Every root and page of the
app shares it. Without `AddQueries()` (and without a `QueryClient` in the services), creating
a query throws and the message tells you how to register one.

A server render needs no registration. Each `ServerRenderer` render, and so each ASP.NET
Core request or NetWasm wasi:http request, gets its own client automatically, so nothing is
shared between users. If you pass a client in a render's services, create it for that
render. Never register it as a singleton: using one client in a second server render throws
instead of showing one user's results to another.

## Read a query

With [Server Functions](server-functions.md), reference `NwUi.Data` in the project that
declares the contract. The generator then adds a `…Queries` class with two helpers per
operation. The `Async` suffix is dropped from their names:

```razor
@using NetWasm.UI.Data
@inject IWeatherApi Api
@code {
    private Query<WeatherForecast[]> forecasts = null!;

    partial void OnInit() => forecasts = Api.GetForecastQuery();
}
```

- `Api.GetForecastQuery(args)` reads the operation as a shared query. Call it while building
  a component, like `Inject<T>()`. The reader is disposed with the component.
- `Api.GetForecastRequest(args)` returns the `QueryRequest<T>` to compose with
  `Query.Create`. For example, read it again whenever a signal changes:
  `Query.Create(() => Api.SearchRequest(term.Value))`.

The key is the operation's ID plus its arguments (a DTO argument adds one value per property,
in declaration order). The result is transferred only if the operation allows it
(`[Query(Transfer = true)]`), and is versioned by the operation's signature and the server's
format (JSON or MessagePack), so a client built from other code or using another format loads
again instead of reading a mismatched value.

Only `[Query]` operations get these helpers. Commands get a `…Command()` helper instead; see
[Commands](#commands).

A `Query<T>` reads like a `Resource<T>`: `Value`, `Latest`, `State`, `Loading`, `Error`,
`Peek()` and `Refetch()`. Loads count toward the nearest `Suspense` and toward what a server
render waits for, and a failed load reaches the nearest `ErrorBoundary` through `Value`.

### Without Server Functions

Build the request yourself. Keep the operation's key in a static field and add the
arguments per read. Each `With` allocates one string:

```csharp
private static readonly QueryKey SearchKey = QueryKey.Create("quotes.search");
private static readonly QueryTransfer<string[]> Lines = new("lines1", Serialize, Deserialize);

public static QueryRequest<string[]> Search(IQuoteSource source, string term) =>
    new(SearchKey.With(term), ct => source.SearchAsync(term, ct)) { Source = source, Transfer = Lines };

// in a component
var matches = Query.Create(Search(Inject<IQuoteSource>(), term));
```

A request is the key and the fetch; `Source` and `Transfer` are optional `init` properties. To
change one for a single reader, copy the request: `Search(source, term) with { Transfer = null }`.

- **Key:** `QueryKey.Create(operation)` takes a stable ID (`key.Operation` returns it).
  `With` adds typed arguments in order: `string?`, `int?`, `long?`, `bool?`, `Guid?`,
  `decimal?`, `DateTime?` and `TimeSpan?` (both as ticks); pass an enum as `(long)value`.
  The encoding is length-prefixed and culture-independent: null, `""`, delimiters, argument
  types and argument order all give different keys. Keys are written into the page, so never
  put a credential or a private identifier in one.
- **Source:** readers share an entry only when both the key and `Source` match (by
  reference). Pass the service that loads the data, such as a per-user proxy, so different
  users or tenants never share entries.
- **Transfer:** `QueryTransfer<T>(version, serialize, deserialize)` lets a server render write
  the result into the page. Change the version whenever the format changes. Without a
  transfer, readers still share the load, but the browser loads the query itself.

`samples/Ssr` has a `/shared` page with two components that read one query (through the
generated `SearchQuery`).

## What is shared

- **Entry:** the first reader of a key creates the entry and starts its load. Later readers
  join it. A refetch is shared too, and the last value stays visible while it runs. An answer
  that a newer load or `Clear()` has superseded is ignored.
- **Lifetime:** each reader leaves the entry when its component is removed. Removing a
  reader does not cancel the others' work. When the last reader leaves, its load is cancelled
  and the entry is dropped. A later reader loads again. With a [cache](#caching), a loaded entry
  is kept for its CacheTime instead.
- **Reactive arguments:** with `Query.Create(() => request)`, the reader switches entries
  only when the key or source changes. Returning `default` reads nothing.
- **Identity changes:** call `QueryClient.Clear()` after sign-in, sign-out or a tenant
  switch. Running loads are cancelled and active readers load again.

## Commands

A command is a write as state a component can bind to: `Pending`, `Error` and `Result` are
tracked reads, so a button disables itself and a form shows the failure next to it. With
Server Functions, the generator adds a `…Command()` helper for every command operation. This
is `samples/Ssr`'s Quotes page, trimmed:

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

After a write, the reads it changed must load again. `QueryClient.Invalidate` loads the
active entries it matches again:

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

With Server Functions you rarely call it yourself: a command's `[Invalidates]` list does it
when the command succeeds, before the call returns, whether the command runs through a
`…Command()` helper or a direct interface call. See
[Server Functions: Invalidation](server-functions.md#invalidation).

## Caching

By default an entry lives only while a component reads it. Navigate from a list to a detail
page and back, and the list loads again, showing its loading state first. A cache keeps the
result for a while after the last reader leaves, so coming back shows it at once.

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

`QueryClient.Clear()` drops every entry, kept ones included. Call it after sign-in, sign-out
or a tenant switch, so a kept result of the previous user is never shown.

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

During a server render, the first reader of a transferable key loads it. The render waits
for it within the resource deadline (`ServerRenderOptions.Timeout`), like a keyed
`Resource`. Each successful result is recorded once in the page's `nwui-state` payload,
under a `$:` prefix that cannot collide with your `Resource.Create(key, ...)` keys. Errors
and non-transferable results are never written. A partial render transfers only what has
finished.

When the browser mounts the first root (initial hydration), the first reader takes the
value and seeds the entry synchronously, so the adopted markup matches and no request is
made. Other readers of the key join that entry. When that mount ends, values nobody took
are dropped, so a later navigation never shows an old server result. A missing value starts
one shared load. A corrupt value, or one with another version, also reports a diagnostic
that names only the operation (never the arguments or the value). By default it goes to
the console's error output; set `QueryClient.OnDiagnostic` to route it elsewhere.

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

The hosted `--ssr` Weather template with `GetForecastQuery()` publishes a smaller `.wasm`
than the same page with a keyed `Resource`: 1,605,759 / 377,744 bytes (raw / Brotli 11) against
1,949,564 / 448,408. The query reads the result with the operation's generated codec, so the
template's System.Text.Json context, which the resource used, is trimmed away. Apps that don't reference
`NwUi.Data` are unchanged. `dotnet new netwasm-ui-hosted --fullstack --ssr` creates that app; see
[Fullstack template](benchmarks.md#fullstack-template) for its size, requests and throughput.
