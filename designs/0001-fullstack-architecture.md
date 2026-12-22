# 0001: Fullstack architecture

**Status: Implemented in #193–#199** ([Start from the template](../docs/ssr.md#start-from-the-template)) | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191)

## A Weather page as the test

The [existing SSR template](../docs/ssr.md#start-from-the-template) already delivers HTML and
data together. But its author writes a client proxy, maps an endpoint, registers a different
service on each side and supplies a key and two serialization functions to the page. Also,
one slow page can hold up every other server render in the process.

The proposed template should produce a publishable ASP.NET Core app with no further edits:

```shell
dotnet new netwasm-ui-hosted --fullstack --ssr -o Weather
dotnet publish Weather/Weather.Server -c Release
```

| Project | Written in the app | Supplied by the framework or generator |
|---|---|---|
| `Weather.Shared` | `AppRoot`, pages, DTOs, `IWeatherApi`, JSON context | Typed query helpers and contract metadata |
| `Weather.Server` | `WeatherStore`, access policy, ASP.NET Core startup | Scoped dispatch, HTTP endpoints and isolated SSR |
| `Weather.Client` | Browser startup, `wwwroot` | HTTP proxy, active queries and hydration |

Both hosts reference Shared. Neither Shared nor Client references Server. Move `WeatherStore`
out of Shared for this variant. Read sample data asynchronously with cancellation, for example
from a packaged JSON file. Use controlled waits in tests, not artificial delays in the app.

## One page, two paths to data

1. A direct request for `/weather` reaches the [SSR host](0002-concurrent-ssr.md). Within the
   request, the page calls the [typed service](0004-server-functions.md) directly, not over
   loopback HTTP. The HTML contains the forecast and one explicitly transferable result.
2. The [browser app](0003-application-builder.md) mounts the same root. A
   [query](0005-queries-and-hydration.md) consumes that result. The browser keeps the server's
   table and attaches handlers. There is no second forecast request.
3. Refresh calls `GET /api/weatherforecast` once. Navigating from Home to Weather after the
   last reader left makes one data request, not a new document request. Reloading the URL
   starts a new server render.

No persistent server connection, remote UI event loop or new rendering language is needed.
Keep the three projects rather than a single build that must decide which source and
dependencies are safe to send to the browser.

## Package boundaries

Keep the packages in this repository so a change to a generator, its runtime and the
consumer tests can be reviewed together. Do not add a mandatory fullstack package.

| Package | Responsibility in the proposal |
|---|---|
| `NwUi` | Existing UI primitives, scopes, resources, the transfer format and the app builder contract |
| `NwUi.Browser` | Client startup and optional routing |
| `NwUi.Server` and `NwUi.AspNetCore` | Isolated rendering and ASP.NET Core admission policy, respectively |
| `NwUi.ServerFunctions` | Optional contract attributes, generator and client registration |
| `NwUi.ServerFunctions.Server` | Host-agnostic server registration, guards, filters and local dispatch; `ServerFunctionHost` for wasi:http |
| `NwUi.ServerFunctions.AspNetCore` | ASP.NET Core registration and HTTP mapping on top of it |
| `NwUi.Data` | Optional shared queries, with browser registration only in the client |

The Shared project must not bring in a browser host or ASP.NET Core. It references
`NwUi.ServerFunctions` and `NwUi.Data`, so client registration in those packages targets a
[builder contract in core](0003-application-builder.md#one-startup-model-for-browser-apps),
not `NwUi.Browser`. Extensions depend on the packages they extend, not the reverse. The target framework alone cannot distinguish
a shared component from a server-only type.

## Delivery order

Start with **1. A performance baseline**. Then two tracks can progress independently:

| Server | Client and data |
|---|---|
| 2. Isolate render state behind the existing gate. | 4. Add the application builder and service lifetimes. |
| 3. Enable bounded concurrent rendering in ASP.NET Core. | 5. Generate server calls. 6. Share queries and transfer results using the contract from 5. |

**7. Hosted integration** exercises both tracks using locally packed NuGet packages. Each
change should build and work on its own. Split a change further if that makes it easier to
review. Keep progress and dependencies in the tracking issue, not a second checklist here.

## What to measure before changing the runtime

Add a repeatable harness under `benchmarks/`. Measure the renderer alone and an actual HTTP
host separately. Compare the same workload, revision of the toolchain, configuration, machine
and response size. Record warm-up, repetitions, spread and a regression threshold before
drawing conclusions. Keep wall-clock comparisons off shared CI runners.

- Run at 1, 8 and 64 concurrent requests. Include a synchronous page, a template-heavy list,
  genuinely suspended I/O, a child load created after its parent completes and a mix of slow
  and fast pages. `Task.FromResult` alone cannot show overlap.
- Count complete SSR, partial SSR, client fallbacks, cancellations and errors separately.
  Report complete renders per second, time to first byte, p50/p95/p99 latency, queue time,
  CPU, allocated bytes per completed render and peak memory. Measure allocations across
  threads for asynchronous work. Serving more empty shells is not a speedup.
- Publish Counter with `Oz` and compare exact raw and Brotli Wasm and total asset sizes, not
  just whether they fit the [budget](../size-budget.json). Keep the existing
  [update and allocation guards](../CONTRIBUTING.md#performance-guards). Server-only changes
  should add no browser work.
- Compare manual `--ssr` and generated Weather with equivalent data. Report HTML and state
  bytes, JS, Wasm, time to first working click, request counts and which handwritten files
  and registrations remain. Do not infer a transport's cost from two unrelated samples.

## Compatibility and release criteria

`--fullstack --ssr` is the app above. `--fullstack` alone keeps the contract, store and query in a
client-rendered app: the pages stay in Client and the server serves `index.html` without
rendering or hydration. `--fullstack --server netwasm` keeps the NetWasm wasi:http server and serves
the contract with `ServerFunctionHost` (it was first rejected, rather than silently changing hosts,
until the server side stopped depending on ASP.NET Core). Keep hosted apps
without either flag, manual `--ssr` and both WASI variants. Publish-time prerendering still
uses its existing opt-in hydration setting. A standalone client must not need an HTTP client,
JSON, the data package or ASP.NET Core.

Both app templates use `NwUiApp` as the `dotnet new` replacement token (it was `NetWasmApp`
before the builder, #195), so the framework type `NetWasmApp` survives template expansion.
Generate apps with different names and verify namespaces, references, filenames, imports and
the literal `NetWasmApp.CreateBuilder()` in the **generated** projects.

Publish every supported combination from a local feed. Run the published app under both `/`
and a path base. Check HTML without JS, then delay Wasm startup and assert node identity,
request counts, interaction, history navigation, fallback and live reload. Use the existing
[SSR browser tests](../tests/NetWasm.UI.E2E/SsrTests.cs) for both server types. Keep old entry
points working. Any intentional break needs a demonstrated benefit, affected callers, a
before/after migration and a rollback path under the [versioning policy](../docs/compatibility.md).

Commands, generated routes, prefetch, new transports and alternate rendering engines are
separate decisions. Compare simpler improvements first; none blocks this preview. In
particular, profile shell reads, template cloning and page injection before generating a
second renderer. A direct HTML experiment must keep its emitter out of the browser build,
preserve escaping and hydration, and handle mixed C# and `.nwui` pages without running
initialization twice.
