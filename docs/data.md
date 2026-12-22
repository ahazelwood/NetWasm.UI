# Shared queries (preview)

`NwUi.Data` lets several components read the same data with one load. A server render
hands the result to the browser, so hydration does not fetch it again. It is optional: an
app that does not reference it pays nothing, and `Resource<T>` keeps working as before for
local work. The design is in [designs/0005](../designs/0005-queries-and-hydration.md).

It is a preview. It covers shared reads, [commands](#commands) (writes as component state) and
[invalidation](#invalidation) (load active reads again after a write). There is no cache of
inactive results yet, no background revalidation and no prefetch.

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
  and the entry is dropped. A later reader loads again.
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

It covers every source: readers with different `Source`s are all invalidated. A key nobody
reads is ignored; there is no cache of inactive results, so the next reader loads anyway.

With Server Functions you rarely call it yourself: a command's `[Invalidates]` list does it
when the command succeeds, before the call returns, whether the command runs through a
`…Command()` helper or a direct interface call. See
[Server Functions: Invalidation](server-functions.md#invalidation).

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
than the same page with a keyed `Resource`: 1,618,432 / 381,520 bytes (raw / Brotli 11) against
1,956,873 / 450,512. The query reads the result with the operation's generated codec, so the
template's System.Text.Json context, which the resource used, is trimmed away. Apps that don't reference
`NwUi.Data` are unchanged. `dotnet new netwasm-ui-hosted --fullstack --ssr` creates that app; see
[Fullstack template](benchmarks.md#fullstack-template) for its size, requests and throughput.
