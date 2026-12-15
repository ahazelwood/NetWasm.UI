# 0005: Reactive queries and hydration

**Status: Implemented in #198** | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191)

## Share a read, not a history of pages

Today a [keyed resource](../docs/ssr.md#data-keyed-resources) consumes a transferred value
once. Two independent resources with the same key do not share their loading or result
state. The second can fetch again. Giving the first component's resource to the second
instead would also give the first component control of its lifetime.

Keep `Resource<T>` for local work. Offer an optional `NwUi.Data` package for reads shared
by active consumers. In the exported browser start method:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.Services.AddServerClient<IWeatherApi>();
builder.AddRouting();
builder.AddQueries();

var app = builder.Build();
app.Mount<AppRoot>("#app");
```

In the shared Weather page, replace the hand-written key and serialization pair with a
typed helper generated from the [contract](0004-server-functions.md):

```razor
@inject IWeatherApi Api
@code {
    private Query<WeatherForecast[]> forecasts = null!;

    partial void OnInit() => forecasts = Api.GetForecastQuery();
}
```

Keep `Latest`, `Loading`, `Error` and `Refetch()` usable by the existing markup. Generate
the operation ID, argument encoding, codec and typed call from the contract, not from
expression trees, reflection or a delegate's identity.

## Who owns the read?

`AddQueries()` provides one `QueryClient` per [browser app](0003-application-builder.md),
shared across roots. On the server there is one per [render](0002-concurrent-ssr.md), not
one per contract or process. In ASP.NET Core register `builder.Services.AddScoped<QueryClient>()`.
The request services bridge resolves it, and each request is one render. For direct
`ServerRenderer.RenderAsync` calls, add it to the per-render `ServerRenderOptions.Services`.
Bind it to the first render that uses it, like a signal. A client registered as a singleton
must fail rather than share one user's results with another. Client registration order must
not matter. A direct proxy works without `AddQueries()`. Using a query helper without the
required service should report how to register it on that side. Keep the data layer usable
without Server Functions.

As implemented, the server needs no registration: when no client is injected during a server
render, the helper creates one for that render (per-render state, like the render's signals). An
explicit registration still wins, and a registered client reused by a second render throws. A
result that cannot be written into the page, or a transferred one with another version or that
cannot be read, is reported through `QueryClient.OnDiagnostic` and loaded again; by default one
line with the operation ID goes to `Console.Error`.

Call the helper while building, like `Html.Inject<T>()`: it resolves the client and attaches
the subscription to the calling component's scope. During SSR, an entry's load counts as a
pending load of the current render. The render waits for it within the resource deadline,
like a keyed `Resource`.

- **Identity:** combine a versioned operation ID with unambiguous typed arguments. Use
  length prefixes or equivalent framing. Distinguish null, empty, delimiters and argument
  order. Use culture-independent representations, not `GetHashCode()` or case folding.
  Partition live data by provider and clear it on identity or tenant changes. Never put a
  credential or a private identifier in a transferred key.
- **Entry:** the first reader creates the entry and starts a load if there is no transferred
  result. Other readers join. The entry owns the work, cancellation, generation and latest
  result. Share an in-flight refresh and keep the last success visible while refreshing.
  Ignore superseded answers, even if cancellation was ignored.
- **Subscription:** each reader owns its own cleanup and connection to the nearest
  `Suspense` and `ErrorBoundary`. Changing a reactive argument switches subscriptions.
  Removing a reader does not cancel another's work. Removing the last reader cancels
  outstanding work and removes the entry. Stopping the app releases all entries.

Reuse [Resource](../src/NetWasm.UI/Reactive/Resource.cs) and scope cleanup where possible,
but do not attach shared work to the first reader's scope. Do not add a history cache,
background revalidation, prefetch or a general invalidation system in this proposal.

## Transfer and DOM adoption

1. During SSR, record a successful, explicitly transferable result once per key in the
   existing `nwui-state` payload. Keep query entries distinguishable from arbitrary manual
   resource keys. Preserve HTML and JSON escaping. Never serialize an entire service, an
   exception or confidential data. Prevent shared caching of personalized responses.
2. At initial mount the first reader consumes the value and seeds the shared entry
   synchronously. Other readers use that entry. If transfer is disabled, show a consistent
   loading state on both sides until client takeover. A partial render transfers only the
   successful eligible results.
3. Keep the existing [DOM adoption](../docs/ssr.md#hydration) and mismatch fallback. At the
   end of initial hydration discard unclaimed **query** data, not manual `Resource` values.
   A later navigation must never resurrect unused SSR results.
   [TransferState](../src/NetWasm.UI/TransferState.cs) and pending-load tracking are
   internal today. Add one narrow public API to core so a package can take or record a value
   and register a load for the current render. Do not use `InternalsVisibleTo`: an app can
   restore `NwUi` and `NwUi.Data` at different versions. Core must not depend on `NwUi.Data`.
4. A missing value starts one shared client read. For corrupt or incompatible transfer data,
   also report a diagnostic without the payload. Do not loop or silently replay a failed
   request. An ordinary service failure is not a reason to re-run SSR.

## Acceptance for Weather

| Scenario | Expected work |
|---|---|
| Direct `/weather` visit with two readers | One direct service call, one transferred value, forecast visible without JS |
| Successful hydration | Same root, table rows and Refresh button; zero API calls |
| Refresh | One new GET shared by both readers; both update |
| Last reader leaves, then client navigates back | One new GET; no document request |
| Resource deadline | Only missing results load, once per active key |
| Queue rejection | No server reads or transfer data; ordinary client mount and one GET |

Use identical key vectors on .NET and Wasm. Test two users with the same key, readers with
different lifetimes and boundaries, rapid parameter changes, errors followed by explicit
retry, and late completions. In a published browser app delay Wasm startup, save actual DOM
references and check identity and working events after startup. Also verify focus, selection
and edits made before hydration in the [SSR sample](../samples/Ssr/). A missing warning alone
does not prove adoption.

Compare HTML, state bytes, client size and first interaction with a manual resource.
Migrate one read at a time. Existing manual resources must keep their one-shot behavior
and standalone apps must pay no lookup or serialization cost for unused queries.
