# Server-side rendering and hydration (preview)

With server-side rendering (SSR), the server renders each request to HTML. The browser shows the
page right away, before the Wasm has loaded. Links work and the text can be read even without
JavaScript. When the app starts, it *hydrates* the page: it adopts the DOM the server sent instead
of building it again. The data the server loaded comes with the page, so the client does not fetch
it a second time.

`NwUi.Server` does the rendering. It runs in two kinds of server:

- **ASP.NET Core** (`net10.0`): `MapNetWasmUI(...)` from `NwUi.AspNetCore`.
- **A NetWasm wasi:http component** (`net10.0-netwasm`): call `ServerRenderer` from your
  `ServiceExports.Handle`, and run the component with `wasmtime serve`, Spin or wasmCloud.

[`samples/Ssr`](../samples/Ssr/) has one app with both servers. [Set up an app](setup.md) shows
how each kind of server project is laid out.

> **SSR or prerendering?** [Prerendering](deployment.md#prerendering) renders a fixed list of
> routes once, at publish time, without data. SSR runs for every request: any route, with current
> data. The client always hydrates server-rendered pages. It hydrates prerendered pages only when
> the client project sets `<NetWasmUIHydrate>true</NetWasmUIHydrate>`; otherwise it replaces them.

## Start from the template

```shell
dotnet new netwasm-ui-hosted -o MyApp --fullstack --ssr        # ASP.NET Core, Server Functions and shared queries
dotnet new netwasm-ui-hosted -o MyApp --ssr                    # ASP.NET Core server (.NET 11)
dotnet new netwasm-ui-hosted -o MyApp --ssr --server netwasm   # NetWasm wasi:http server
dotnet new netwasm-ui-hosted -o MyApp --fullstack --ssr --server netwasm   # wasi:http, Server Functions and shared queries
```

`--ssr` moves the pages and `AppRoot` into `MyApp.Shared` (`net10.0`, with `NwUi`). Both the
server and the client reference it. Without `--ssr`, the template prerenders at publish time
instead.

**`--fullstack --ssr`** is the shortest way to a server-rendered page with data. The weather page
reads a [Server Functions](server-functions.md) contract, `IWeatherApi`, through a
[shared query](data.md):

- The server implements `IWeatherApi` with `WeatherStore`, which reads `weather.json` once,
  asynchronously. `MapServerFunctions()` maps it to `GET /api/weatherforecast`.
- The client registers the generated HTTP client with `AddServerClient<IWeatherApi>()`, and
  `AddQueries()`. There is no hand-written HTTP code.
- A server render reads the store directly and sends the result with the page, so hydrating makes
  no API request. Refresh and client-side navigation call the endpoint.
- Run the server with `--PathBase /weather-app` to serve it under a path.

`--fullstack` without `--ssr` creates the same contract, store and query in an app that renders in
the browser: the pages stay in `MyApp.Client`, the server serves `index.html` for every page
(`MapNetWasmUI()`), and the browser loads the forecast from the API.

**`--fullstack --server netwasm`** builds the same app on a wasi:http server. The server registers
`WeatherStore` in a `ServerFunctionHost` (`NwUi.ServerFunctions.Server`), which answers
`/api/weatherforecast` and gives the server render the same guarded `IWeatherApi`. `WeatherStore`
reads `weather.json` from an embedded resource. See
[Server Functions on NetWasm wasi:http](server-functions.md#netwasm-wasihttp).

**`--ssr`** alone uses a hand-written `IWeatherApi`. The server registers `WeatherStore`, which
reads the data directly; the client registers `HttpWeatherApi`, which calls `/api/weatherforecast`.
The page loads the data with a [keyed resource](#data-keyed-resources), which sends it with the
page. [Server Functions](server-functions.md#migrating-a-hand-written-api) can generate the client,
the endpoint and an authorization guard from the interface instead.

**`--ssr --server netwasm`** builds the server as a wasi:http component. Run it with:

```shell
dotnet publish MyApp.Server -c Release -o publish
wasmtime serve -Sp3 -Scli --addr 127.0.0.1:5180 publish/MyApp.Server.wasm
```

## Share the app between server and client

Put the components in a library that both the server and the client reference. A service that
differs between the two goes behind an interface: for example, an API client in the browser and
direct data access on the server.

```
App/      netstandard2.1 (or net10.0-netwasm;net10.0): components, pages, IQuoteSource
Client/   net10.0-netwasm: app.Mount<AppRoot>() with a fetch-based IQuoteSource
Server/   ASP.NET Core or a wasi:http component: renders App with a direct IQuoteSource
```

The client needs no changes. It starts as usual, with the [builder](setup.md#the-client).
`app.Mount` hydrates when the mount element has `data-nwui-hydrate`, which the server sets, and
mounts normally otherwise.

## Render on ASP.NET Core

Register the NetWasm.UI services, then map the root component after your API:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<IQuoteSource, QuoteStore>();
builder.Services.AddNetWasmUI();          // the render limit, see Concurrent renders

var app = builder.Build();
app.MapGet("/api/quotes", ...);           // map your API first
app.MapNetWasmUI<AppRoot>();              // Inject<IQuoteSource>() resolves from the request's scope
app.Run();
```

Every extension-less path that no endpoint handles is rendered at its path and query into the
client's `shell.html` (else `index.html`). The request's `PathBase` becomes the router's base path.
Client publishing, the client files and `UseNetWasmUIDevServer` work as in
[ASP.NET Core with an API on the same origin](deployment.md#aspnet-core-with-an-api-on-the-same-origin).

`MapNetWasmUI<AppRoot>()` throws when the app starts if `AddNetWasmUI()` was not called.

To pass services without the DI container, give `MapNetWasmUI` a root factory and set the services
for each request:

```csharp
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (http, options) =>
        options.Services = new Services().Add<IQuoteSource>(new QuoteStore()));
```

This overload works without `AddNetWasmUI()` and then uses the default limits.

## Concurrent renders

On ASP.NET Core, renders run at the same time, each with its own state (see
[State ownership](#state-ownership)). While one page awaits its data, others render. Set the limits
with `AddNetWasmUI`:

```csharp
builder.Services.AddNetWasmUI(o =>
{
    o.PermitLimit = 64;                          // renders at once, including those awaiting data
    o.QueueLimit = 256;                          // requests waiting for a permit, oldest first
    o.QueueTimeout = TimeSpan.FromSeconds(1);    // then the request gets the client shell
});
```

These values are the defaults. `MapNetWasmUI(root, ...)` also uses them when the app does not call
`AddNetWasmUI`. Invalid values throw when the app starts. Each app has one limit, shared by all its
render endpoints. API endpoints are not counted.

### When all permits are taken

A request that finds every permit taken waits in the queue. It gets the client shell unchanged, and
the browser renders the page, when:

- the queue is full, or
- the request has waited `QueueTimeout`. `ServerRenderOptions.QueueTimeout` in `configure`
  overrides it per request; `TimeSpan.Zero` means "don't wait".

That response is a 200, not an error. When the client aborts a request, its queue slot or permit is
given back.

### Loads hold their permit

A render holds its permit, its request and the request's services until every load it started has
finished. When `Timeout` passes first, the page is sent with the loading state and the loads are
cancelled. A load that ignores its `CancellationToken` keeps the permit (and its scoped services,
such as a `DbContext`) until it returns. Honor the token.

Because loads hold permits, `PermitLimit` also caps the concurrent calls that renders make to a
database or an API. Set it at or below what that dependency allows, such as its connection pool
size. Requests above it then queue instead of timing out inside the pool.

### Run UI code on its render

A component that starts work with `Task.Run` (or anything else that runs outside the render's
context) and touches signals, effects or the router there gets an `InvalidOperationException` that
says so. Load data with `Resource` and await it instead.

### Memory

Each permit can reuse a cleared render state from a process-wide pool (up to 256), so a render
doesn't allocate its runtime state. An idle server keeps as many states as were in use at once,
with the buffers their pages grew: a few MB after 64 concurrent 1000-row lists.

### Metrics

The meter `NetWasm.UI.AspNetCore` reports the limiter:

| Instrument | What it counts |
|---|---|
| `nwui.ssr.active` | Renders holding a permit |
| `nwui.ssr.queued` | Requests waiting for a permit |
| `nwui.ssr.queue.duration` | Seconds a request waited |
| `nwui.ssr.renders` | Renders by `outcome`: `full`, `partial` (sent at `Timeout`), `rejected` (client shell), `aborted` and `failed` |
| `nwui.ssr.cleanup.errors` | Renders whose cleanup threw after the page was sent (each is also logged) |

Collect them with `dotnet-counters` or OpenTelemetry (`AddMeter("NetWasm.UI.AspNetCore")`).

### Moving from earlier previews

The `MapNetWasmUI(root, ...)` overload is now concurrent by default. Keep per-request state in
services you create for each render or resolve from the request's scope (see
[State ownership](#state-ownership)). A `Signal` shared by two renders throws. To render one page
at a time as before, set `PermitLimit = 1`.

## Any other server: `ServerRenderer`

On a server other than ASP.NET Core, render the page yourself and insert it into the client's
`index.html`:

```csharp
var result = await ServerRenderer.RenderAsync(
    () => new AppRoot(),
    new ServerRenderOptions { Path = "/quotes", Services = services });
string html = ServerRenderer.InjectIntoPage(indexHtml, result);   // mount element: "#app"
```

`RenderAsync` runs the components as the browser would, with the router at `Path`. It waits until
no resource is loading, or until `Timeout` (default 2 s) has passed:

- On timeout, `result.TimedOut` is true and the HTML shows the loading state. The client completes
  it.
- `RenderAsync` renders one page at a time per process. If another render holds the server for
  longer than `QueueTimeout` (default 1 s), it does not render: `result.Rendered` is false and
  `InjectIntoPage` returns the page unchanged, so the browser renders it as a plain client page.
  `MapNetWasmUI` does not use this gate; see [Concurrent renders](#concurrent-renders).
- For an app served under a path, set `BasePath` to the base path the browser passes to
  `Router.Install`. If your `index.html` has a `<base>` with a path of its own, that path is `BasePath` too.
- For an app that uses `~/` or `Asset` with [versioned files](deployment.md#images-and-other-files-in-templates), set `Page` to
  `indexHtml`, so both renders give the same addresses.

`InjectIntoPage` writes `result.Html` into the mount element and marks it `data-nwui-hydrate`.
Before `</body>`, it adds a small inline script that hydrates the page, and the data as
`<script type="application/json" id="nwui-state">`. Pages that are not server-rendered never load
that code. With a Content Security Policy, allow the inline script by its hash, or with
`'unsafe-inline'` in `script-src`.

The title the page set (a route's `title` or a `PageTitle`, after its data loaded) replaces the
page's `<title>`, as with prerendering, so search engines and link previews see each page's own
title. The page's own title stays beside it in `<meta name="nwui-title">`, which the app restores
when no title applies. A page without `<title>` gets none added. `MapNetWasmUI` writes the title
the same way.

In a wasi:http component (`OutputType=Component`, `NetWasmWorld=service`), this is the whole page
handler. See [`samples/Ssr/Ssr.Wasi`](../samples/Ssr/Ssr.Wasi/ServiceExports.cs), which also
serves the client's files and its [Server Functions](server-functions.md#netwasm-wasihttp):

- A `ServerFunctionHost` answers `/api/quotes` before the page handler runs.
- `Functions.AddTo(new Services(), request)` gives the render the same guarded `IQuoteApi`, called
  in the process. Its results reach the page as transfer state, as on ASP.NET Core.

### Embed the client in a wasi:http component

A wasi:http component has no file system to serve from, so `NwUi.Server` can embed the client in
it. Set `NetWasmUIClientProject` in the server project:

```xml
<NetWasmUIClientProject>..\Client\Client.csproj</NetWasmUIClientProject>
```

Each build of the server then publishes the client and embeds its files as resources named
`client/<path>`. Read them with `GetManifestResourceStream("client/index.html")`.

- The client is built with `O0` in Debug. Set `NetWasmUIClientOptimization` to change it.
- The client's build output (`.dll`, `.pdb` and `.json` at the top level) and debugging sidecars
  are left out: the browser never downloads them.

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
the response, so wasmtime neither reuses nor frees the instance. wasmtime allows 1000 core
instances, so from about the 250th request on, every request then fails with a 500. The template
and `samples/Ssr/Ssr.Wasi` dispose the request.

How requests share an instance:

- **One request at a time.** While a request runs, NetWasm's handler applies backpressure, so
  wasmtime starts another instance for a concurrent request instead of reusing this one. (`-Sp3`
  could otherwise reuse an instance for up to 16 concurrent requests.)
  `--max-instance-concurrent-reuse-count 1` makes no measurable difference.
- **Later requests reuse the instance.** Each render resets NetWasm.UI's global runtime state
  (renderer, scheduler, router, transfer state) and gets new `RenderLocal` values, including the
  query cache. A load that ignored its `CancellationToken` and finishes after its render ended is
  dropped.
- **A stream holds its instance.** A [streaming query](server-functions.md#streaming) keeps its
  instance busy until the last item is sent: `Handle` returns with the first item, and the rest of
  the body is written after it, through `wasmtime serve`, as the iterator produces items. Keep
  `using var _ = request;` anyway: the arguments are read before the response starts. A long
  stream holds one instance for its whole length, so count open streams against wasmtime's
  instance limit.
- **One render per instance.** `ServerRenderer.RenderAsync` still runs one render at a time per
  instance, for a handler that starts several renders itself.
- **Your static fields survive.** They keep their values between requests on an instance. Keep
  per-request state in the services you pass to the render (see
  [State ownership](#state-ownership)). Code that ignores the `CancellationToken` and keeps running
  after its render ended runs during later requests on that instance. Honor the token.

`tests/NetWasm.UI.WasiRender` checks this under `wasmtime serve`: renders that overlap in one
instance, late loads of a timed-out render, and renders on a reused instance.

## Data: keyed resources

A `Resource` created with a key sends its value from the server to the client:

```csharp
quotes = Resource.Create("quotes", source.GetQuotesAsync, QuoteStore.Serialize, QuoteStore.Deserialize);
```

On the server, the loaded value is serialized into the page. In the browser, the first resource
created with that key takes it when it is constructed and shows it without calling the fetcher, so
the hydrated page makes no request for it.

- Each value is used once. Later refetches and client-side navigation load as usual.
- The key must be unique among the keyed resources of a page.
- Use any string format: JSON with a source-generated context, or something smaller.
- Resources without a key load on the server too, and their values are rendered, but the client
  loads them again.

### Keep keys unique

Nothing checks that keys are unique. When two resources on a page use the same key, the page
carries only the value loaded last. In the browser, the first of them to be created takes it and
shows it without loading, which may be the other one's value; the rest load again. So a component
that can appear more than once on a page, such as a list row or a page reached with different
parameters, puts what tells its instances apart into the key (`$"user:{id}"`). One resource that
loads again during the render writes over its own value, which is fine.

When several components read the same data, use a [shared query](data.md) (`NwUi.Data`) instead:
the server loads each key once and transfers one value, and the browser's readers share it during
hydration.

## What runs on the server

- Components, templates, signals, effects, `Resource`, `Suspense`, the router and services run as
  in the browser.
- `OnInit` and `OnCleanup` run.
- `OnMount` callbacks do not run: there is no DOM. That makes `OnMount` the place to start timers,
  observers and JS interop.
- `OnActivated` and `OnDeactivated` callbacks do not run either, and nothing is kept between requests.
- Event handlers are not called. They are attached when the client hydrates.
- Timers from `Html.After` and `Html.SetInterval` do not fire.

An exception from cleanup (an `OnCleanup` callback or a scoped service's `Dispose`) does not change
the page, and the other cleanups and disposals still run. `MapNetWasmUI` logs it after the
response; `ServerRenderer.RenderAsync` writes it to stderr. Several such errors are reported
together as an `AggregateException`. If the render failed too, its error is thrown.

Some errors no `ErrorBoundary` or `App.OnError` handles, and nothing can rethrow them, such as an
async `@bind:after` that fails after its handler returned. `MapNetWasmUI` logs them with the cleanup
errors, under the `NetWasm.UI.ServerRendering` category. The log has the path the request asked for
(before any change `configure` made to `ServerRenderOptions.Path`), without its query string, so
tokens in a query stay out of the logs. `ServerRenderer.RenderAsync` writes them to stderr with
their stack traces.

## State ownership

On ASP.NET Core (and any .NET server), each render has its own runtime state: the renderer, the
scheduler, effects, the router, `UseId` and form ids (which start at 1, as in the browser), the
transfer state, and `App.OnError`. Nothing a render does is seen by another render, or by code
that runs outside renders (a console, `TestRenderer`). Templates are static and shared; they hold
only compile-time markup.

### Keep per-request state in a service

A `Signal` belongs to the render that creates it. If it was created outside a render, it belongs to
the first render that uses it. Using it in another render (reading or writing `Value`, `Peek`,
`Update`, `Touch`) throws `InvalidOperationException` before anything is read, compared or
written. This stops a signal in a static field (or a singleton service) from showing one user's
state to another. Keep per-request state in a store you create for each render:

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

With `ServerRenderer`, pass a new store in `ServerRenderOptions.Services` for each render, or a
scope of your DI container with `AddServiceProvider`.

A signal that outlives its render (in a cache, say) does not keep the render's state alive, and it
still throws if another render uses it. Outside renders, signals work as before, whoever created
them.

### State in a component library: `RenderLocal<T>`

A component library that keeps UI environment state behind the scenes, such as a stack of open
overlays, keeps it in a static `RenderLocal<T>`. It holds one value per app in the browser, and one
per render on a server:

```csharp
private static readonly RenderLocal<OverlayStack> Overlays = new(() => new OverlayStack());

// Overlays.Value is this render's (or this app's) stack.
```

In a NetWasm server (`net10.0-netwasm`, `wasmtime serve`) and in the browser, the runtime state is
plain static fields: one app per Wasm instance, with no per-render lookups or checks.

## Hydration

The client renders its tree, then walks it together with the server's DOM. Where the nodes match
(same element names, in the same places), it keeps the server's node, updates its attributes and
text, and moves its listeners there.

- Focus, scroll position and what the user has typed are kept.
- The app also receives what the user typed, checked or selected before it started: hydration
  replays those fields' `input` and `change` events, so their bindings and handlers see the edits.
  A field that still has focus gets its `change` when the user leaves it.
- The server writes `<!--nw-->` before a text node that HTML would merge with the text before it,
  or drop because it is empty, so that hydration can put it back.

### Fix hydration mismatches

Where the nodes differ, the client's node replaces the server's, and the console shows a warning
with the number of nodes that did not match. Common causes:

- The data changed between the server render and the client (for example a time, or a random
  value).
- The HTML parser restructured the markup (a `<div>` in a `<p>`, a `<tr>` outside `<tbody>`).
- A component renders differently on the server, for example from a service that returns other
  data.

## Limitations (preview)

- The response status is always 200, also for the not-found route.
- `ServerRenderer.RenderAsync` and NetWasm servers (wasi:http) render one page at a time per
  process, because in a NetWasm server the runtime is global. Concurrent requests wait for each
  other, up to `QueueTimeout`, and are then served as plain client pages. Keep `Timeout` short if
  your data sources can be slow. Under `wasmtime serve`, each concurrent request gets its own
  instance (see [NetWasm servers under wasmtime serve](#netwasm-servers-under-wasmtime-serve)). On
  ASP.NET Core, renders are concurrent (see [Concurrent renders](#concurrent-renders)).
- Streaming (sending the shell before the data) is not supported yet.
- Only keyed resources and shared queries are transferred. Other state, such as signals set in
  `OnInit` from a service, must render the same on both sides.
