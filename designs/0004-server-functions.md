# 0004: Source-generated Server Functions

**Status: Implemented in #197** | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191)

> Since then, contracts inherit `IServerContract` instead of naming a JSON context, and results are
> plain types written by generated JSON or MessagePack codecs. The sample below is updated; see
> [Server Functions](../docs/server-functions.md#json-or-messagepack).

## One read contract, two ways to call it

In the [hosted SSR template](../docs/ssr.md#start-from-the-template), the application author
keeps a service interface, HTTP client, endpoint and JSON conversions in sync. Generate the
plumbing for explicitly exposed reads. Do not discover arbitrary services, turn every method
into an endpoint or make the server send HTTP requests to itself.

In `Weather.Shared`, declare the contract in ordinary C# source:

```csharp
public interface IWeatherApi : IServerContract
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);
}
```

In `Weather.Server`, keep `WeatherStore` and the access decision out of the client:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddServerService<IWeatherApi, WeatherStore>(
    options => options.AllowAnonymous());
builder.Services.AddNetWasmUI();

var app = builder.Build();
app.MapServerFunctions();
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapNetWasmUI<AppRoot>();
app.Run();
```

In `Weather.Client`, register the proxy with the [app builder](0003-application-builder.md):

```csharp
builder.Services.AddServerClient<IWeatherApi>();
```

On either side `await api.GetForecastAsync(ct)` is an ordinary call. It is **not** cached
or transferred implicitly. The [query helper](0005-queries-and-hydration.md) is opt-in.
`Transfer = true` permits transferring successful query data; it does not grant access.

## Generate only what the project uses

Use an incremental generator in `NwUi.ServerFunctions`, following the
[worker generator](../src/NetWasm.UI.Workers.Generator/WorkerGenerator.cs) pattern. The
server side that does not depend on a host (guards, server filters, format negotiation and a
pipeline from a request to a response) lives in `NwUi.ServerFunctions.Server` (`net10.0` and
`net10.0-netwasm`). `NwUi.ServerFunctions.AspNetCore` adapts it to ASP.NET Core (DI, endpoint
routing, authorization policies, logging); the core's `ServerFunctionHost` serves NetWasm wasi:http
components, where the app passes in the caller and authorizes with a callback.

| Input | Generated output |
|---|---|
| Shared contract declarations | Operation identity, argument and result metadata, typed helpers when using Queries; no browser transport or ASP.NET Core code |
| Client `AddServerClient<T>()` | Typed HTTP proxy and client registration for the named contract |
| Server `AddServerService<T, TImpl>(...)` | Scoped implementation, guarded dispatcher and Minimal API mapping for that contract |
| Server `ServerFunctionHost.Add<T, TImpl>(...)` | The same guard and dispatcher, registered with a host that answers `HttpRequestMessage`s |

Filters (`IServerFunctionFilter`, per contract or global) run inside the guard after
authorization and argument validation, on HTTP and in-process calls alike, in the spirit of
MagicOnion's filters: logging, metrics and exception mapping without touching implementations.

Read referenced contracts as symbols in the host projects. Neither a `net10.0` target nor
the presence of an interface in a referenced assembly implies that a project should expose
an endpoint. `MapServerFunctions()` maps only explicit registrations. Test analyzer delivery
in the actual consuming projects, not just by referencing a generator project in tests.

Start with `Task<T>`, a final `CancellationToken` and a small, documented set of scalar
arguments. Cover no arguments, an integer ID and a string. Require unique versioned operation
IDs and unambiguous GET routes. Diagnose collisions across registered contracts, unsupported
signatures and missing JSON declarations at build time. The contract names its
`JsonSerializerContext`, which must declare every result and complex argument type. Use
that metadata for HTTP and transfer state. A generator cannot assume the JSON generator sees
attributes emitted by another generator in the same compilation. Do not fall back to
reflection.

## Dispatch and failures

Both paths must validate inputs and check the same access policy **before** invoking the
scoped implementation. Inject the guarded service, not `WeatherStore`, into SSR components.
Endpoint-only authorization would leave direct calls unprotected. Require an explicit
anonymous registration or named policy. Use the current request's identity and cancellation
token. Never use the presence of a query key as evidence of authorization.

The proxy sends with the browser's `fetch` (NetWasm.Browser's `IFetchClient`; `HttpClient` on .NET,
see [Transport](#transport)) and source-generated codecs, with the base address the [app builder](0003-application-builder.md#startup-and-shutdown) resolves. Resolve
paths under the app's base path, encode arguments unambiguously and propagate cancellation. Preserve the distinction
between invalid input, unauthenticated or forbidden access, missing results, cancellation,
invalid responses and server failures. Do not include internal exceptions in HTML or state.
An unknown API path must return an API error, never the UI shell. A client/server contract
mismatch must fail explicitly rather than interpret unrelated data as a valid result.

HTTP/JSON keeps the current public Weather endpoint usable and gives us a reference for
size and latency. Compare any future `fetch` bridge or binary format with equivalent
payloads, cancellation and error handling before switching. Automatic service discovery is
outside this preview; writes and retries are described below.

## Writes, complex arguments and invalidation

Reads alone push every change through a hand-written endpoint, and pages that showed the old data
must be told to reload it. The second preview adds writes to the same contract:

- **The attribute is optional.** A method without one is a command, `POST`, with safe defaults: no
  retries, no caching, no transfer, the CSRF checks. `[Query]` opts into a side-effect-free `GET`
  that can be shared, transferred, retried and later cached; `[Command]` only sets options
  (`Method`, `Path`, `Idempotent`, `Retries`, `Invalidates`). The kind is never inferred from a method name,
  and IDs default to `{contract}.{method}` in kebab-case, so like MagicOnion a plain interface works.
  The operation's signature hash includes its method and argument shape, so versioned IDs are no
  longer needed to detect a client and server that disagree.
- **Bodies hold the arguments, not a wrapper.** A command's non-path arguments are its body: an
  object keyed by parameter name in JSON, a positional array in MessagePack, written by generated
  code. A query flattens one level of an object argument into the query string. `PUT` and `DELETE`
  are idempotent by default; `DELETE` has no body.
- **CSRF is the transport's job.** Commands require the `NwUi-Contract` header and a JSON or
  MessagePack content type, which a cross-site form can't send without a CORS preflight, and the body
  size is limited. Both hosts share the same `ServerEndpoint` code, so the rules can't drift apart.
- **Invalidation is resolved at build time.** `[Invalidates]` names queries of the same or another
  contract (or every query of a contract); the generator checks them and emits operation ID strings.
  The client therefore needs no reference to another contract's code, and invalidating a contract it
  never registered does nothing. With `NwUi.Data`, a successful command refetches the active shared
  queries with those IDs before its caller continues. `QueryKey` keeps its operation separately for
  this.
- **Conflicts are an error kind.** `ServerConflictException` maps to 409 `Conflict` on both paths and
  is never retried, so an edit form can show "changed by someone else" with or without push.

Rejected: a wrapper DTO per command (more types, no benefit over generated writers), inferring
queries from `Get…` names (a rename would change the HTTP method), and runtime invalidation by type
(it would pull other contracts' code into the client).

## Retries, idempotency and client filters

A dropped connection or a restarting server should not surface as an error when sending the call
again is safe. The third preview retries those calls:

- **Client filters at the operation level.** `IServerClientFilter.SendAsync(ServerRequestContext,
  next)`, like MagicOnion's `IClientFilter`, sees the operation (ID, kind, idempotency, retries), the
  idempotency key, headers and the result or exception, which an HTTP `DelegatingHandler` can't. Retries
  are one filter (`ServerRetryFilter`, on by default), so apps can replace it and add auth headers,
  logging or mocks next to it. Filters are per contract registration
  (`AddServerClient<T>(o => o.AddFilter(…))`): the generator still reads the format from the lambda at
  build time, and the filters run when the app starts. A contract without filters sends directly. Each
  call allocates one non-generic context holding the result as `object`, so the send path is in the
  Wasm once rather than once per result type; filters return `Task`, since `ValueTask`'s async builder
  isn't otherwise linked. The generator references the retry filter only when a contract has something
  to retry, and creates the idempotency key in the proxy of an idempotent command, so neither is in a
  Wasm that doesn't use it. `NwUi.Data`'s invalidation is a generated filter outside them, replacing
  the earlier `OnCommandSucceeded` hook.
- **What is retried.** Queries and idempotent commands (`PUT`, `DELETE`, `Idempotent = true`), on
  `Unavailable` (network error, timeout, 502–504, 5xx without the contract header) and `InProgress`,
  twice by default with exponential backoff and jitter (100–200 ms, then 200–400 ms). `Retry-After` in
  seconds replaces the backoff; one above 10 s ends the retries. Never on 4xx, `Conflict`,
  `ContractMismatch`, `Failed` or cancellation; never for other commands, which the build enforces
  (`NWUI210`).
- **Idempotency keys make a retried command run once.** The client sends a random
  `NwUi-Idempotency-Key` per call and reuses it across retries. After authorization the server claims
  the key, scoped by user and operation, in an `IServerIdempotencyStore`, runs the command, stores the
  response (status below 500) and only then sends it. A repeat gets the stored response
  (`NwUi-Idempotent-Replay: true`); a repeat while the first still runs gets 409 `InProgress` with
  `Retry-After: 1`, told apart from `Conflict` by its error body; a repeat with other arguments (a
  hash of route values, query and body) is 400. A 5xx or an exception releases the key. Without the
  replay, a `PUT` whose response was lost would see its own write as a conflict.
- **The default store is in memory**, per process on ASP.NET Core and per instance under
  `wasmtime serve`, with a 10-minute lifetime and 10,000 keys. Multi-instance deployments plug in a
  shared store through DI or `ServerFunctionHost.IdempotencyStore`.

Rejected: retrying every command (a `POST` that reached the server would run twice), an
`HttpClient` handler for retries (it can't tell a query from a command or see the key's lifetime),
and app-wide filters (they would make each registration's behavior depend on unrelated code).

## Streaming queries

A long list or a slow producer (search results, a log, an AI answer) should show its first items
before the last one exists. The fourth preview lets a `[Query]` return `IAsyncEnumerable<T>`:

- **Framed items, not a JSON array.** JSON streams as NDJSON (`application/x-ndjson`), one
  `{"item":…}` per line; MessagePack as a sequence of arrays (`[0,item]`). Both end with an explicit
  end frame (`{"end":true}`, `[2]`), and a failure after the first item is an error frame
  (`{"error":"Code","message":"…"}`, `[1,code,message]`): once the status line is sent, the status
  can't change, and without the end frame a cut connection looks like a short, successful list. The
  client turns a missing end frame into `InvalidResponse`, and an error frame into the same
  `ServerFunctionException` a normal call throws.
- **Headers wait for the first item.** The server starts the iterator and moves to the first item
  before it answers, so validation, authorization and errors thrown before the first item still get
  a normal status and error body, and the client's error mapping is unchanged.
- **Flush per item, batch when items are ready.** The writer flushes when the next item isn't
  synchronously available or 16 KB are pending, so a slow producer streams item by item and a fast one
  doesn't send a packet per item. Responses carry `Cache-Control: no-store` and
  `X-Accel-Buffering: no` for proxies.
- **Retries only before the first item.** A stream has its own terminal, which returns through the
  client filters as soon as the first item has arrived (`HasResult` is set; filters tell a stream by
  `Operation.IsStream`); the caller then reads the rest outside the filters. The chain is built per
  stream call around a closure over that call's reader, so `ServerClient` and `ServerRequestContext`
  carry no stream state. So `ServerRetryFilter` needs no stream code,
  and nothing can replay items the caller has already seen. A mid-stream network error is
  `Unavailable` to the caller. Streams are queries, so they carry no idempotency key.
- **Cancellation ends the request.** Breaking out of `await foreach`, or cancelling its token,
  disposes the response, which ends the fetch. The server's iterator gets `RequestAborted`.
- **What a stream can't do.** A command can't stream, a stream can't be transferred with the page
  (`Transfer`), and `[Invalidates]` can't name one (`NWUI211`, `NWUI209`): a `PUT` that streams can't
  be retried, a transferred stream would have to be buffered in the page, and there is no cached
  result to invalidate.
- **Hosts.** ASP.NET Core writes through `HttpResponse.Body` with response buffering off. wasi:http
  can't use the buffering `HostExchange`, so a streaming operation writes through an exchange that
  hands the body to `wasmtime serve` as it grows (at most 64 KB in memory) and keeps running after
  `Handle` returns. SSR calls the implementation directly and enumerates it through the same guard.
- **Browser.** The client reads `fetch`'s `ReadableStream` as it arrives (checked in Chromium, Firefox
  and WebKit: items written every 700 ms arrived every ~700 ms), so no JavaScript reader is needed.
- **Size.** An app without a streaming query doesn't grow at all: its `.wasm` is byte-identical to
  one built before streaming. Everything stream-specific (the send method, the frame readers, the
  proxy) is referenced only from generated stream code, and no shared type gained a field: a stream
  operation is marked by a sentinel `Invalidates` array rather than a flag, since a new field or
  constructor argument on a shared type changes every app's code. The codec creates the frame reader
  of its format, so a JSON app doesn't link MessagePack frame parsing. One streaming query adds about
  68 KB raw / 13.4 KB Brotli (SsrBench `--variant functions-stream`), mostly the async iterator
  machinery and the header-first send path.

Rejected: a JSON array streamed with `DeserializeAsyncEnumerable` (no way to tell an error or a cut
from the end), Server-Sent Events (text only, and its reconnect would replay items), resuming a
stream after a dropped connection (needs a cursor the app would have to define), and a `NwUi.Data` stream
helper (later).

### Caching

The fifth preview adds two opt-in caches on `[Query]`: a client cache in `NwUi.Data` (`StaleTime`,
`CacheTime`) and HTTP caching (`HttpCache`, `MaxAge`). Both are off by default.

- **Client cache: keep entries after the last reader.** Without a cache an entry is dropped when its
  last reader leaves. With `CacheTime` it is *parked*: kept with its value, and one timer is
  scheduled. A reader that joins before it fires takes the entry back; the timer then sees a reader
  (or a later expiry, after the reader left again) and reschedules for the rest. An entry with no value
  (first load cancelled or failed) is not parked, and a load running when the last reader leaves is
  cancelled, its entry kept with the previous value, marked stale.
- **StaleTime decides a rejoin.** A reader that joins a parked entry within `StaleTime` of its last
  successful load gets the value with no request; later, it gets the value at once and one shared load
  starts (stale-while-revalidate, the existing `Refreshing` state). Joining an *active* entry never
  loads, whatever its age: background refetch while a value is read is out of scope (no polling,
  no window-focus refetch).
- **Shared policy.** Readers of a key share an entry, so its policy accumulates over the entry's life:
  the shortest `StaleTime` and the longest `CacheTime` of every reader that joined. Readers without a
  cache count as 0/0. Recomputing it on leave would need a list of policies per entry; the
  accumulated value is cheap and errs on the side of fresher data kept longer. It resets with the entry.
- **Invalidation.** Active entries load again, as before. A parked entry is only marked stale, so the
  next reader shows the kept value while it reloads; nothing loads for a page the user never returns
  to. Layer-8 push invalidation calls the same `QueryClient.Invalidate`. `QueryClient.Clear()` drops
  parked entries with the rest.
- **Server renders** never park: a render's `QueryClient` lives for one request.
- **Zero cost when unused.** The policy is a `QueryCache` object on `QueryRequest.Cache`, created once
  per operation as a static field by the generator only when the operation sets a time. The shared
  entry knows the cache only through an abstract `QueryEntryCache` (null checks and a few virtual
  calls); the implementation, `QueryCacheState` with its clock, timers and parking, is created through
  a factory that `QueryCache`'s constructor sets, so an app that never creates a `QueryCache` doesn't
  link it. `QueryRequest<T>` stays four fields wide: `Source` and `Cache` share one slot, which holds
  a small box only when `Cache` is set. Entries without a cache allocate nothing more and schedule no
  timers. Time comes from an internal clock seam (`Stopwatch` and `Task.Delay`) that tests replace with
  a fake clock. The per-read override is `request with { Cache = … }`, not a parameter on every
  generated helper.
- **HTTP: ETag over the encoded body.** A query with `HttpCache` sends
  `Cache-Control: private|public, max-age=N` and a strong ETag, a 128-bit non-cryptographic hash of
  the encoded body (so JSON and MessagePack differ). `If-None-Match` (`*`, `W/`, lists) gets `304` with
  no body on both hosts. The query still runs: a version the implementation supplies (a row version)
  could skip it, but needs an API on the implementation and is left for later. Errors, commands and
  streams always send `no-store`; a stream's result is a live, read-once enumerable, so client filters
  that cache results must skip `Operation.IsStream`.
- **`no-store` by default, `Vary: Accept` always.** Every query without `HttpCache` now sends
  `no-store`; before, anonymous queries sent nothing and browsers could cache them heuristically. The
  format follows `Accept`, so every response varies on it.
- **Public needs an anonymous contract.** A shared cache may give a `Public` response to anyone, so it
  is a build error (`NWUI212`) when the contract's options lambda does not call `AllowAnonymous()` or
  calls `RequireAuthorization`/`Authorize`, and registration throws when the options are opaque to the
  generator (a method group or a helper).
- **No HTTP cache in Wasm.** The client calls `fetch` with the default cache mode (`FetchCache.Default`),
  so the browser's HTTP cache
  serves fresh responses and revalidates stale ones itself, turning a `304` into a `200` with the kept
  body. A second cache in the Wasm would duplicate it and cost size.

Rejected: a size-bounded (LRU) client cache (needs a list per client; later if apps need it),
`Last-Modified` (no reliable time for an arbitrary result), weak ETags (the body is hashed, so the tag
is exact), and `s-maxage`/`stale-while-revalidate` directives (later, with CDN guidance).

## Transport

The browser client calls `fetch` through NetWasm.Browser's `IFetchClient` (`Fetch.Default`), not
`HttpClient`. Both end in the same `fetch` call, but `HttpClient` brings its handler pipeline, header
parsing and content types into the Wasm: in SsrBench Weather `functions` that was about 890 KB raw
and 194 KB Brotli, 40% of the download. Nothing else in NetWasm.UI, NwUi.Data or the template roots
`HttpClient`, so an app that doesn't use it itself loses all of it.

- **One seam.** `ServerClient` holds an `IFetchClient` and builds a `FetchRequest` (method, URL,
  headers, byte body, token). On .NET, where there is no `fetch`, an internal adapter sends the same
  request with an `HttpClient` (`ResponseHeadersRead`, so streams stay incremental). The adapter is
  non-generic, so NetWasm AOT compiles one copy whatever the contracts.
- **Choosing.** Per app, on first use: `UseServerHttpClient(http)`, then a registered `IFetchClient`,
  then `Fetch.Default` in the browser (`#if NETWASM`) or, on .NET, a registered or owned `HttpClient`.
  `UseServerHttpClient` registers a small internal transport object that only it creates, so an app that
  never calls it trims `HttpClient` and the adapter away.
- **Defaults kept.** `credentials: same-origin` (cookies and the realtime connection id reach the
  app's own origin), the default cache mode (the browser still revalidates `[Query(HttpCache = …)]`
  results with `If-None-Match`), and cancellation aborts the request. Response headers (`ETag`,
  `Retry-After`, `NwUi-Contract`, `NwUi-Idempotent-Replay`) are read from `FetchHeaders`.
- **Given up.** `HttpClient.Timeout` (100 s) and message handlers in the browser. Client filters
  replace handlers for headers, logging and retries; a deadline is a token with `CancelAfter`.

Rejected: keeping `HttpClient` as the default with fetch opt-in (every app would pay unless it knew to
opt out), and a JavaScript transport of our own (NetWasm.Browser already wraps `fetch`, streams
included).

## Migration and acceptance

Move one implementation to Server, declare its contract and JSON context, register both
ends and remove the corresponding hand-written endpoint and proxy. Keep the URL and
response shape for already loaded clients. Other manual endpoints can remain alongside the
generated ones; never register two owners of the same route.

Publish all three projects from local packages. Run the same calls directly and over HTTP
for anonymous, unauthorized and authorized users. Check validation, encoded arguments,
path base, cancellation, malformed payloads and version skew. Count actual invocations:
one allowed SSR read means one local call and no loopback HTTP. Verify the browser output
has no server implementation or ASP.NET Core dependency. Report the generated client's
cost against [manual Weather](0001-fullstack-architecture.md#what-to-measure-before-changing-the-runtime).
