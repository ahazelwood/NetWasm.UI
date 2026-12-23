# Server-side rendering and hydration (preview)

`NwUi.Server` renders your app to HTML on the server, for each request. The browser shows the page
right away, before the Wasm has loaded, and works without JavaScript for reading and links. When
the app starts, it *hydrates* the page: it adopts the server's DOM instead of building it again.
The data the server loaded travels with the page, so the client does not fetch it a second time.

The same package runs in two kinds of server:

- **ASP.NET Core** (`net10.0`): `MapNetWasmUI(root)` from `NwUi.AspNetCore`.
- **A NetWasm wasi:http component** (`net10.0-netwasm`): call `ServerRenderer` from your
  `ServiceExports.Handle` and run the component with `wasmtime serve`, Spin or wasmCloud.

[`samples/Ssr`](../samples/Ssr/) has one app with both servers.

> [Prerendering](deployment.md#prerendering) renders a fixed list of routes once, at publish time,
> without data. Server rendering runs per request (any route, current data). The client always
> hydrates server-rendered pages; it hydrates prerendered pages when the client project sets
> `<NetWasmUIHydrate>true</NetWasmUIHydrate>`, and otherwise replaces them.

## Start from the template

```shell
dotnet new netwasm-ui-hosted -o MyApp --fullstack --ssr        # ASP.NET Core, Server Functions and shared queries
dotnet new netwasm-ui-hosted -o MyApp --ssr                    # ASP.NET Core server (.NET 11)
dotnet new netwasm-ui-hosted -o MyApp --ssr --server netwasm   # NetWasm wasi:http server
dotnet new netwasm-ui-hosted -o MyApp --fullstack --ssr --server netwasm   # wasi:http, Server Functions and shared queries
```

`--fullstack --ssr` is the shortest way to a server-rendered data page: the weather page reads a
[Server Functions](server-functions.md) contract through a [shared query](data.md). The server
implements `IWeatherApi` with `WeatherStore`, which reads `weather.json` once, asynchronously, and
`MapServerFunctions()` maps it to `GET /api/weatherforecast`. The client registers the generated
client with `AddServerClient<IWeatherApi>()` and `AddQueries()`; there is no hand-written HTTP
code. A server render reads the store directly and sends the result with the page, so hydrating
makes no API request; Refresh and client-side visits call the endpoint. Run the server with
`--PathBase /weather-app` to serve it under a path. `--fullstack` without `--ssr` creates the same
contract, store and query in a client-rendered app: the pages stay in `MyApp.Client`, the server
serves `index.html` for every page (`MapNetWasmUI()`), and the browser loads the forecast from the
API. With `--server netwasm`, the wasi:http server registers `WeatherStore` in a `ServerFunctionHost`
(`NwUi.ServerFunctions.Server`), which answers `/api/weatherforecast` and gives the server render the
same guarded `IWeatherApi`; `WeatherStore` reads `weather.json` from an embedded resource. See
[Server Functions on NetWasm wasi:http](server-functions.md#netwasm-wasihttp).

`--ssr` moves the pages and `AppRoot` into `MyApp.Shared` (`net10.0`, with `NwUi`), which both the
server and the client reference. The weather page loads its data through `IWeatherApi`: the server
registers `WeatherStore`, which reads the data directly, and the client `HttpWeatherApi`, which
calls `/api/weatherforecast`. Its keyed resource sends the data with the page. Without `--ssr`, the
template prerenders at publish time instead. [Server Functions](server-functions.md) can generate
the client, the endpoint and an authorization guard from the interface instead.

With `--server netwasm`, run the server with:

```shell
dotnet publish MyApp.Server -c Release -o publish
wasmtime serve -Sp3 -Scli --addr 127.0.0.1:5180 publish/MyApp.Server.wasm
```

## Project layout

Put the app's components in a library that both the server and the client reference. Services
that differ between the two (an API client in the browser, direct data access on the server) go
behind an interface:

```
App/      netstandard2.1 (or net10.0-netwasm;net10.0): components, pages, IQuoteSource
Client/   net10.0-netwasm: App.Mount(...) with a fetch-based IQuoteSource
Server/   ASP.NET Core or a wasi:http component: renders App with a direct IQuoteSource
```

The client starts as usual. `App.Mount` hydrates when the mount element has `data-nwui-hydrate`,
which the server sets, and mounts normally otherwise. The client needs no changes.

## ASP.NET Core

```csharp
app.MapGet("/api/quotes", ...);   // map your API first
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (http, options) =>
        options.Services = new Services().Add<IQuoteSource>(new QuoteStore()));
```

Every extension-less path that no endpoint handles is rendered at its path and query, with
`PathBase` as the router's base path, into the client's `shell.html` (else `index.html`). The
rest works as in [ASP.NET Core with an API on the same origin](deployment.md#aspnet-core-with-an-api-on-the-same-origin):
client publishing, client files and `UseNetWasmUIDevServer`.

With the app's DI container, register the NetWasm.UI services and let the root component inject
from each request's scope:

```csharp
builder.Services.AddScoped<IQuoteSource, QuoteStore>();
builder.Services.AddNetWasmUI();          // the render limit, see below
var app = builder.Build();
app.MapNetWasmUI<AppRoot>();             // Inject<IQuoteSource>() resolves from the request's scope
```

## Concurrent renders

On ASP.NET Core, renders run at the same time, each with its own state (see
[State ownership](#state-ownership)): while one page awaits its data, others render. Each app has
one limit, shared by its render endpoints (API endpoints are not counted):

```csharp
builder.Services.AddNetWasmUI(o =>
{
    o.PermitLimit = 64;                          // renders at once, including those awaiting data
    o.QueueLimit = 256;                          // requests waiting for a permit, oldest first
    o.QueueTimeout = TimeSpan.FromSeconds(1);    // then the request gets the client shell
});
```

The values above are the defaults, which `MapNetWasmUI(root, ...)` also uses without
`AddNetWasmUI`. Invalid values throw when the app starts.

- A request that finds every permit taken waits in the queue. When the queue is full, or the
  request has waited `QueueTimeout` (`ServerRenderOptions.QueueTimeout` in `configure` overrides it
  per request; `TimeSpan.Zero` means "don't wait"), it gets the client shell unchanged and the
  browser renders the page. That is a 200, not an error.
- A render holds its permit, its request and the request's services until every load it started
  has finished. When `Timeout` passes first, the page is sent with the loading state and the
  loads are cancelled; a load that ignores its `CancellationToken` keeps the permit (and its
  scoped services, such as a `DbContext`) until it returns. Honor the token.
- Because loads hold permits, `PermitLimit` also caps the concurrent calls renders make to a
  database or an API. Set it at or below what that dependency allows, such as its connection pool
  size; requests above it then queue instead of timing out inside the pool.
- Each permit can reuse a cleared render state from a process-wide pool (up to 256), so a render
  doesn't allocate its runtime state. An idle server keeps as many as were in use at once, with the
  buffers their pages grew: a few MB after 64 concurrent 1000-row lists.
- When the client aborts a request, its queue slot or permit is given back.
- UI code must run on its render: a component that starts work with `Task.Run` (or anything that
  runs outside the render's context) and touches signals, effects or the router there gets an
  `InvalidOperationException` that says so. Load data with `Resource` and await it instead.

The meter `NetWasm.UI.AspNetCore` reports the limiter: `nwui.ssr.active` (renders holding a
permit), `nwui.ssr.queued` (requests waiting), `nwui.ssr.queue.duration` (seconds a request waited)
and `nwui.ssr.renders`, counted by `outcome`: `full`, `partial` (sent at `Timeout`), `rejected`
(client shell), `aborted` and `failed`. `nwui.ssr.cleanup.errors` counts renders whose cleanup
threw after the page was sent; each is also logged. Collect them with `dotnet-counters` or OpenTelemetry
(`AddMeter("NetWasm.UI.AspNetCore")`).

Moving from earlier previews: the `MapNetWasmUI(root, ...)` overload is concurrent by default.
Keep per-request state in services you create per render or resolve from the request's scope
(see [State ownership](#state-ownership)); a `Signal` shared by two renders throws. To render one
page at a time as before, set `PermitLimit = 1`.

## Any other server: `ServerRenderer`

```csharp
var result = await ServerRenderer.RenderAsync(
    () => new AppRoot(),
    new ServerRenderOptions { Path = "/quotes", Services = services });
string html = ServerRenderer.InjectIntoPage(indexHtml, result);   // mount element: "#app"
```

- `RenderAsync` runs the components as the browser would, with the router at `Path`. It waits
  until no resource is loading, or until `Timeout` (default 2 s) has passed. Then
  `result.TimedOut` is true and the HTML shows the loading state, which the client completes.
  `RenderAsync` renders one page at a time per process. If another render holds the server for
  longer than `QueueTimeout` (default 1 s), it does not render: `result.Rendered` is false and
  `InjectIntoPage` returns the page unchanged, so the browser renders it as a plain client page.
  (`MapNetWasmUI` does not use this gate; see [Concurrent renders](#concurrent-renders).)
- For an app served under a path, set `BasePath` to the base path the browser passes to
  `Router.Install`.
- `InjectIntoPage` writes `result.Html` into the mount element, marks it `data-nwui-hydrate`, and
  adds a small inline script that hydrates the page, then the data as
  `<script type="application/json" id="nwui-state">`, before `</body>`. Pages that are not
  server-rendered never load that code. With a Content Security Policy, allow the inline script
  by its hash or with `'unsafe-inline'` in `script-src`.
- The title the page set (a route's `title` or a `PageTitle`, after its data loaded) replaces the
  page's `<title>`, as with prerendering, so search engines and link previews see each page's own
  title. The page's own title stays beside it in `<meta name="nwui-title">`, which the app
  restores when no title applies. A page without `<title>` gets none added. `MapNetWasmUI` writes
  the title the same way.

In a wasi:http component (`OutputType=Component`, `NetWasmWorld=service`), this is the whole page
handler. See [`samples/Ssr/Ssr.Wasi`](../samples/Ssr/Ssr.Wasi/ServiceExports.cs), which also
serves the client's files and its [Server Functions](server-functions.md#netwasm-wasihttp): a
`ServerFunctionHost` answers `/api/quotes` before the page handler runs, and
`Functions.AddTo(new Services(), request)` gives the render the same guarded `IQuoteApi`, called in
the process. Its results reach the page as transfer state, as on ASP.NET Core.

A wasi:http component has no file system to serve from, so `NwUi.Server` can embed the client in
it. Set `NetWasmUIClientProject` in the server project:

```xml
<NetWasmUIClientProject>..\Client\Client.csproj</NetWasmUIClientProject>
```

Each build of the server then publishes the client (`O0` in Debug, set
`NetWasmUIClientOptimization` to change it) and embeds its files as resources named
`client/<path>`: `GetManifestResourceStream("client/index.html")`. The client's build output
(`.dll`, `.pdb` and `.json` at the top level) and debugging sidecars are left out: the browser never
downloads them.

## NetWasm servers under `wasmtime serve`

Dispose the request in `Handle`, also for requests without a body:

```csharp
public static async partial Task<HttpResponseMessage> Handle(HttpRequestMessage request)
{
    using var _ = request;
    ...
}
```

Until the request body is read or disposed, the component's wasi:http task does not finish after
the response, so wasmtime neither reuses nor frees the instance. With wasmtime's limit of 1000 core
instances, every request from about the 250th on then fails with a 500. The template and
samples/Ssr/Ssr.Wasi do this.

How requests share an instance:

- One request runs in an instance at a time. While a request runs, NetWasm's handler applies
  backpressure, so wasmtime starts another instance for a concurrent request instead of reusing
  this one (`-Sp3` could otherwise reuse an instance for up to 16 concurrent requests).
  `--max-instance-concurrent-reuse-count 1` makes no measurable difference.
- Later requests reuse the instance. Each render resets NetWasm.UI's global runtime state (renderer,
  scheduler, router, transfer state) and gets new `RenderLocal` values, including the query cache.
  A load that ignored its `CancellationToken` and finishes after its render ended is dropped.
- A [streaming query](server-functions.md#streaming) keeps its instance busy until the last item is
  sent: `Handle` returns with the first item, and the rest of the body is written after it, through
  `wasmtime serve`, as the iterator produces items. Keep `using var _ = request;` anyway: the
  arguments are read before the response starts. A long stream holds one instance for its whole
  length, so count open streams against wasmtime's instance limit.
- `ServerRenderer.RenderAsync` still runs one render at a time per instance, for a handler that
  starts several renders itself.
- Your own static fields keep their values between requests on an instance. Keep per-request state
  in the services you pass to the render (see [State ownership](#state-ownership)). Code that
  ignores the `CancellationToken` and keeps running after its render ended runs during later
  requests on that instance. Honor the token.

`tests/NetWasm.UI.WasiRender` checks this under `wasmtime serve`: renders that overlap in one
instance, late loads of a timed-out render, and renders on a reused instance.

## Data: keyed resources

A `Resource` created with a key carries its value from the server to the client:

```csharp
quotes = Resource.Create("quotes", source.LoadAsync, QuoteStore.Serialize, QuoteStore.Deserialize);
```

On the server, the loaded value is serialized into the page. In the browser, the first resource
created with that key takes it when it is constructed and shows it without calling the fetcher, so
the hydrated page makes no request for it. Each value is used once; later refetches and client-side
navigation load as usual. The key must be unique among the keyed resources of a page. Use any string
format: JSON with a source-generated context, or something smaller.

Nothing checks that keys are unique. When two resources on a page use the same key, the page carries
only the value loaded last, and in the browser the first of them to be created takes it and shows it
without loading, which may be the other one's value; the rest load again. So a component that can
appear more than once on a page, such as a list row or a page reached with different parameters,
puts what tells its instances apart into the key (`$"user:{id}"`). One resource that loads again
during the render writes over its own value, which is fine.

Resources without a key load on the server too, and their values are rendered, but the client
loads them again.

When several components read the same data, use a [shared query](data.md) (`NwUi.Data`)
instead: one load per key on the server, one transferred value, and the browser's readers share
it during hydration.

## What runs on the server

- Components, templates, signals, effects, `Resource`, `Suspense`, the router and services run as
  in the browser.
- `OnMount` callbacks do not run: there is no DOM. Start timers, observers and JS interop there.
  `OnCleanup` and `OnInit` run. An exception from cleanup (an `OnCleanup` callback or a scoped
  service's `Dispose`) does not change the page, and the other cleanups and disposals still run:
  `MapNetWasmUI` logs it after the response, and `ServerRenderer.RenderAsync` writes it to stderr.
  Several such errors are reported together as an `AggregateException`. If the render failed too,
  its error is thrown.
- An error that no `ErrorBoundary` or `App.OnError` handles and that nothing can rethrow (an async
  `@bind:after` that fails after its handler returned, say) is logged by `MapNetWasmUI`, with the
  cleanup errors, under the `NetWasm.UI.ServerRendering` category, with the path the request asked
  for (before any change `configure` made to `ServerRenderOptions.Path`), without its query string, so
  tokens in a query stay out of the logs. `ServerRenderer.RenderAsync` writes it to stderr with its
  stack trace.
- Event handlers are not called. They are attached when the client hydrates.
- Timers from `Html.After` and `Html.SetInterval` do not fire.

## State ownership

On ASP.NET Core (and any .NET server), each render has its own runtime state: the renderer, the
scheduler, effects, the router, `UseId` and form ids (which start at 1, as in the browser), the
transfer state, and `App.OnError`. Nothing a render does is seen by another render, or by code
that runs outside renders (a console, `TestRenderer`). Templates, which are static, are shared;
they hold only compile-time markup.

A `Signal` belongs to the render that creates it, or to the first render that uses it if it was
created outside one. Using it in another render (reading or writing `Value`, `Peek`, `Update`,
`Touch`) throws `InvalidOperationException` before anything is read, compared or written: a signal
in a static field (or a singleton service) would show one user's state to another. Keep
per-request state in a store you create for each render:

```csharp
// Not: public static readonly Signal<string?> User = new(null);
public sealed class Session
{
    public Signal<string?> User { get; } = new(null);
}

app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (http, options) =>
        options.Services = new Services().Add(new Session()));   // one Session per request

// In a component:
var session = Inject<Session>();
```

With `ServerRenderer`, pass a new store in `ServerRenderOptions.Services` for each render (or a
scope of your DI container, with `AddServiceProvider`). A signal
that outlives its render (in a cache, say) does not keep the render's state alive, and still
throws if another render uses it. Outside renders, signals work as before, whoever created them.

A component library that keeps UI environment state behind the scenes, such as a stack of open
overlays, keeps it in a static `RenderLocal<T>`: one value per app in the browser, one per render
on a server.

```csharp
private static readonly RenderLocal<OverlayStack> Overlays = new(() => new OverlayStack());

// Overlays.Value is this render's (or this app's) stack.
```

In a NetWasm server (`net10.0-netwasm`, `wasmtime serve`) and in the browser, the runtime state is
plain static fields, as before: one app per Wasm instance, with no per-render lookups or checks.

## Hydration

The client renders its tree, then walks it together with the server's DOM. Where the nodes match
(same element names, in the same places), it keeps the server's node, updates its attributes and
text, and moves its listeners there. Focus, scroll position and what the user has typed are kept.
The app also receives what the user typed, checked or selected before it started: hydration
replays those fields' `input` and `change` events, so their bindings and handlers see the edits.
A field that still has focus gets its `change` when the user leaves it.
Where they differ, the client's node replaces the server's, and the console shows a warning with
the number of nodes that did not match. Common causes:

- the data changed between the server render and the client (for example a time, or a random
  value),
- the HTML parser restructured the markup (a `<div>` in a `<p>`, a `<tr>` outside `<tbody>`),
- a component renders differently on the server, for example from a service that returns other data.

The server writes `<!--nw-->` before a text node that HTML would merge with the text before it,
or drop because it is empty, so that hydration can put it back.

## Limitations (preview)

- The response status is always 200; the not-found route also returns 200.
- `ServerRenderer.RenderAsync` and NetWasm servers (wasi:http) render one page at a time per
  process: in a NetWasm server the runtime is global. Concurrent requests wait for each other, up
  to `QueueTimeout`, and are then served as plain client pages. Keep `Timeout` short if your data
  sources can be slow. Under `wasmtime serve` each concurrent request gets its own instance (see
  [NetWasm servers under wasmtime serve](#netwasm-servers-under-wasmtime-serve)). On ASP.NET Core,
  renders are concurrent (see [Concurrent renders](#concurrent-renders)).
- Streaming (sending the shell before the data) is not supported yet.
- Only keyed resources are transferred. Other state, such as signals set in `OnInit` from a
  service, must render the same on both sides.
