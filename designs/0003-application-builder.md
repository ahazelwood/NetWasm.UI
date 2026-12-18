# 0003: Application builder and service lifetimes

**Status: Implemented in #195** | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191)

## One startup model for browser apps

Today [BrowserApp.Start](../src/NetWasm.UI.Browser/BrowserApp.cs) installs routing even for
a counter. Each [mount](../src/NetWasm.UI/App.cs) creates a new root scope. Passing the same
`Services` registrations to two roots does not make a lazy service a singleton across them.
Give the app an explicit owner without adding a general-purpose host or replacing the
[existing service container](../docs/services.md).

For a small client with no routes or registrations, mount in `#app`:

```csharp
NetWasmApp.Run<AppRoot>();
```

For a routed client with a cart and a typed server API, put this in the existing exported
start method:

```csharp
var builder = NetWasmApp.CreateBuilder();

builder.Services.AddSingleton<CartStore>();
builder.Services.AddServerClient<IProductService>();

builder.AddRouting();
builder.AddQueries();

var app = builder.Build();

app.Mount<AppRoot>("#app");
```

`NwUi.Browser` provides startup and routing. Remove the
[server client](0004-server-functions.md) and [query](0005-queries-and-hydration.md)
registrations and a routed app needs neither package. Extensions register with the
builder; the browser package must not call into optional packages.

The small contract that extensions target lives in core `NwUi`: `NetWasmAppBuilder`
(`Services`, `BaseUri`, `OnStart`, `OnStop`, `Build`), `NetWasmAppServices` and
`NetWasmApplication` (`Mount`, `Stop`). `NwUi.Browser` only creates the builder
(`NetWasmApp.CreateBuilder`, `Run`) and adds `AddRouting`. Shared projects reference
`NwUi.ServerFunctions` for contract attributes and `NwUi.Data` for `Query<T>`. If either
package extended a type in `NwUi.Browser`, every Shared project, and through it the server,
would reference the browser host. Extensions use only that public surface, never
`InternalsVisibleTo`: an extension in a user's Shared project could not.

**Decision: core, not generator-emitted methods.** Measured on identical Counter builds
(Release, Oz, published `_framework`, bytes raw / Brotli):

| Startup | Counter.wasm | All published files |
|---|---|---|
| Baseline before #195 (`BrowserApp.Start`) | 348,925 / 93,988 | 583,491 / 150,833 |
| Legacy `BrowserApp.Start` after #195 | 348,958 / 93,973 | 583,668 / 150,868 |
| `NetWasmApp.Run<AppRoot>()` | 335,087 / 90,893 | 569,797 / 147,787 |
| Bare `CreateBuilder().Build().Mount<AppRoot>()` | 336,035 / 91,014 | 570,745 / 147,906 |
| `CreateBuilder().AddRouting().Build().Mount<AppRoot>()` | 353,846 / 95,195 | 588,556 / 152,090 |

An app that does not use the builder pays nothing material: +33 raw / −15 Brotli in the
Wasm, from sharing DOM initialization, plus +144 / +50 in `page.mjs` for the `baseUri`
export. `Run` and the bare builder are about 3 KB Brotli smaller than legacy startup,
because nothing references the history installer. The routed builder costs +4.9 KB raw /
+1.2 KB Brotli over legacy. Removing pieces one at a time attributes about 0.5 KB raw to
`AddRouting` itself (closures, the stop hook, the base path). The rest is the app runtime
(start, stop, the app scope and its singletons) and the builder, which generator-emitted
methods would also need. Moving the contract out of core would therefore save nothing for
routed apps and nothing for the others, while making extensions depend on generator output.

**Follow-up (#203): trimming the routed builder.** Re-measured on NetWasm.Sdk 0.17.0 with
a per-function diff of the pre-`wasm-opt` name section (Counter.wasm, raw / Brotli):

| Startup | Before #203 | After #203 |
|---|---|---|
| Legacy `BrowserApp.Start` | 348,678 / 94,005 | 348,678 / 94,005 (byte-identical) |
| `NetWasmApp.Run<AppRoot>()` | 335,168 / 90,756 | 333,902 / 90,701 |
| Bare builder, `Mount<AppRoot>()` | 336,106 / 91,123 | 334,463 / 90,854 |
| Routed builder, `Mount<AppRoot>()` | 353,792 / 95,193 | 352,152 / 94,966 |

The gap from the routed builder to legacy startup dropped from +5,114 / +1,188 to
+3,474 / +961. Three things that only the builder paid for were removed:

- A failed start called `Stop()`, which made `App.Unmount` (and its batch and root list
  copy) reachable in every builder app. A failed start mounted nothing, so it now only runs
  the stop callbacks and disposes the app scope. `App.Unmount` is only linked in when the app
  calls `Stop()`.
- Start and stop callbacks each ran through `Scope.Run(Action)`. They now share one owner
  switch for the whole list.
- `Mount<TRoot>()` compiled `new TRoot()` into `Activator.CreateInstance<TRoot>` and its
  reflection exceptions. The generator now intercepts calls with a known root type and
  rewrites them to `Mount(new TRoot(), selector)`.

What remains is the builder contract itself, which legacy startup does not have: the
builder and its hooks (`CreateBuilder`, constructor, `OnStart`/`OnStop`, `Build`; about
1.4 KB before `wasm-opt`), starting and releasing the app scope (`Start`, `Release`,
`RunAll`; about 1.3 KB), `AddRouting` and its two closures (about 1 KB), the path of
`BaseUri` as the router's base (`PathOf`, about 0.45 KB; legacy startup asks the DOM host
instead, but the builder takes any `BaseUri` through its public constructor), and the stop
path for routing (`BrowserHistory.Detach`, `Router.Reset`). Legacy startup can never stop,
so it has none of these.

`builder.Services` is a builder-specific registration type that the app scope applies, not
the existing `Services`. `AddSingleton` exists only there. On `Services` the name would be
wrong: `Html.Provide` gives one instance per subtree. `AddLazy` keeps its current meaning
everywhere.

## Lifetime and ownership

| Registration | One instance per | Disposed by |
|---|---|---|
| Client `builder.Services.AddSingleton<CartStore>()` | Built app, created on first use | App on `Stop()` |
| Existing `Services.AddLazy<T>(...)` | Providing scope, created on first use | Providing scope |
| Existing `Services.Add(instance)` | Supplied instance | Caller |
| Server `builder.Services.AddScoped<CartStore>()` | ASP.NET Core request | Request scope, not the renderer |

Create one app scope with a child scope per root. Resolve singletons and their constructor
dependencies from the app scope, not from whichever subtree asks first. Keep `@inject` and
`Html.Inject<T>()` unchanged. A subtree can shadow an app service without replacing it for
other roots. Borrow a supplied `IServiceProvider`; do not change ownership of factory-created
providers.

Extend [ServiceGenerator](../src/NetWasm.UI.Generator/ServiceGenerator.cs) at the concrete
`AddSingleton<T>()` call site. Reuse constructor diagnostics and emit a factory without
reflection. A generic wrapper around `AddLazy<T>()` would hide the concrete type from the
interceptor and still give the wrong lifetime if provided separately to each root.
Microsoft's DI container remains an [optional integration](../docs/services.md#using-microsoftextensionsdependencyinjection),
not a cost imposed on all Wasm clients.

## Startup and shutdown

1. `Build()` freezes registration. It neither mounts components nor issues network calls.
   Reject repeated builds and changes through a retained services reference.
2. Support one active app per Wasm instance with multiple roots. Reuse DOM initialization
   and connection from `BrowserApp`. Only `AddRouting()` installs browser history on the new
   path, once before the first render. Resolve the document's base URI once and use it for
   routing and HTTP, even under a subdirectory. Server clients use an `HttpClient` the app
   registered or one app-owned client with that base address. The `origin` argument in the
   hosted template's `start` then becomes optional.
3. `Mount<TRoot>(selector)` creates the root and follows the existing hydration marker.
   No separate `AddHydration()` is required. `Run<TRoot>()` takes the direct path without
   constructing an unused builder or referencing the history installer.
4. `Stop()` unmounts roots, cancels outstanding work and releases app-owned services and
   routing. Dispose each owned disposable once, even after a failed mount. Reject competing
   activation and mounting on a stopped app. A new app can start without stale listeners.

## Migration and acceptance

Keep `BrowserApp.Start(new AppRoot())` with automatic routing and its existing overloads.
When migrating, add `AddRouting()` for routed pages, retain the selector and base path, and
move only truly shared state into singletons. On the server use request-scoped services
instead of mutable statics. DI does **not** copy a cart to the browser: transfer only approved
initial data through a query.

Keep `[JSExport("start")]` and match its parameters in `app.mjs`. Preserve any separate
publish-time prerender entry point. The standalone template already uses routes, so it
should use the builder with routing, not the minimal shortcut.

Compile consumers against packed packages. Check service identity across two roots and
navigation, subtree overrides, cleanup, failed startup, restart, live reload and mounting
with and without a marker. Compare identical Counter builds using legacy startup, `Run`,
the bare builder and the builder with routing. Measure published Wasm/JS, startup allocations,
first interaction and [per-update cost](../CONTRIBUTING.md#performance-guards). A runtime
flag that skips installing history is not proof that its code was removed.
