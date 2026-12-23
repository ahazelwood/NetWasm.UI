# Troubleshooting

## The page is blank or a module fails to load

- **Opened from `file://`.** ES modules and Wasm need HTTP. Use the dev server or any static
  server on `http://localhost`.
- **Wrong MIME type.** `.mjs` must be served as `text/javascript` and `.wasm` as
  `application/wasm`. Browsers cache a wrong module MIME type aggressively, so hard-reload
  (Ctrl+Shift+R) after fixing the server.
- **Deep link returns 404 or loads `/todos/browser/App.mjs`.** The server needs an SPA fallback
  to `index.html`, and `index.html`/`app.mjs` must use absolute URLs (`/app.mjs`,
  `/browser/App.mjs`). See [Publishing](deployment.md#hosting).
- **A deep link returns 404 with `dotnet run`.** The NetWasm SDK's own server has no SPA
  fallback. Use `dotnet nwui-dev`.
- **A path containing a dot returns 404.** The dev server only falls back to `index.html` for
  paths without a file extension (`/users/john.doe` looks like a file). Avoid dots in the last
  segment of routes, or configure your production server's fallback differently.
- **A Content Security Policy error in the console.** See [Security](security.md#content-security-policy):
  NetWasm needs `'wasm-unsafe-eval'` and `blob:` in `script-src`.
- **An old browser.** NetWasm needs Chrome/Edge 137, Firefox 131 or Safari 18.4. See
  [Compatibility](compatibility.md#browsers).
- **Nothing mounts.** `BrowserApp.Start(root, "#app")` needs an element matching the selector in
  `index.html`.

## The browser shows old code after a change

The dev server sends `Cache-Control: no-cache`, so a normal reload is enough. Other servers may
cache `browser/*.wasm` because NetWasm file names do not change between builds; see
[Caching](deployment.md#caching).

## A change does not show up

- `Build()` runs once. Reading `count.Value` directly in `Build()` (or in `OnInit`, or reading a
  `Prop<T>` there) is a snapshot. Read it inside a `Func`: `Text(() => count.Value)`,
  `Class(() => …)`, `When(() => …)`, or `@count` in a template.
- Plain component properties are read once. Use `Prop<T>` (`@prop` in templates) or pass a
  `Signal<T>` for values that change. See [Props](components.md#props).
- A list was mutated in place. Assign a new list or call `signal.Touch()`.
- `Use(context)` was called inside a `Computed` or after an `await`, where there is no scope to
  look in. Call it while building and keep the result.

## Build errors

- `NWUI001`–`NWUI003` come from the template generator and point at the `.nwui` file; see
  [Templates](templates.md#errors).
- `NWUI005` next to `CS0246` at a tag: a tag starting with an upper-case letter is a component, and
  none of that name exists. Write the HTML element in lower case (`<div>`), or fix the component
  name it suggests. `CS0246` alone at a tag: check the component's name and the `@using` for its
  namespace.
- `NWUI010`: a type passed to `Services.AddLazy<TService, TImplementation>()` cannot be
  constructed (abstract, private, several constructors, or `ref`/`params` parameters); see
  [Services](services.md#auto-wired-services). If that call instead throws
  `InvalidOperationException` at run time, the generator did not intercept it: check that the
  project references NwUi and that `InterceptorsNamespaces` includes `NetWasm.UI.Generated`.
- Reflection is not available on NetWasm. For `System.Text.Json`, use a source-generated
  `JsonSerializerContext`. Remove references to the retired `NetWasm.System.*` packages: the
  framework includes them from NetWasm.Sdk 0.14. See [Libraries and packages](libraries.md).
- `NU1202` for a NuGet package: the package has only `net8.0` or later assets. NetWasm can use
  packages with a `net10.0`, `net9.0`, `net8.0` or .NET Standard asset.
- `PlatformNotSupportedException` from a library: it reached reflection or another operation
  NetWasm does not support. See [Libraries and packages](libraries.md#nuget-packages).
- `NWSDK078`: the page module could not be written. Check that the app has a `[JSExport]` start
  method; it does not need a `Main`.
- `[JSImport]` methods must be `static extern`. A host function used as `JSSubscription` must
  return an object with a `dispose()` method. See [JavaScript interop](js-interop.md#pitfalls).
- `NWSDK108` for `nwui.dom`, `nwui.binding`, `nwui.files`, `nwui.announce`, `nwui.resize`, `nwui.events` or
  `nwui.scroll`: the app sets `NetWasmUIAddDomModule=false` and
  passes its own host to `open()`. Declare the modules with
  `<NetWasmJavaScriptModule Include="nwui.dom" HostSupplied="true" />`; see [Embedding](embedding.md).
- `nwui.dom` is missing at runtime. The `NwUi.Browser` package adds `dom.mjs` to apps
  with `OutputType` `JsModule` or `Exe`. With `NetWasmUIAddDomModule=false` you must pass your
  own host to `open()`; see [Embedding](embedding.md).

## The build is very slow

`wasm-opt` at `Oz` can take minutes for an app that uses `HttpClient` or `System.Text.Json`. Use
`-p:NetWasmOptimization=O1` for Debug builds, as `samples/Fetch` does, and keep `Oz` for
releases. The dev server uses `Debug` and `O0` unless you pass `--release`.

## The Wasm got much bigger

Look for string interpolation with non-string values, interface calls such as `IFormattable`,
new generic instantiations, and `Uri.EscapeDataString`. See
[Keeping the Wasm small](deployment.md#keeping-the-wasm-small).

## Known limitations

- NetWasm has no reflection, so libraries that rely on it throw at run time (see
  [Libraries and packages](libraries.md)).
- One app per Wasm module instance: in the browser, `Scheduler`, `Renderer`, the tracker and
  `Router.Current` are static. An app can mount
  [several roots](services.md#one-app-several-roots-netwasmappcreatebuilder). On a .NET server each
  render has its own; see [State ownership](ssr.md#state-ownership).
- An exception thrown outside the framework (your own `JSImport` callbacks, timers) is not
  caught by an `ErrorBoundary`. See [Error handling](error-handling.md).
- No hash routing. [Server-side rendering](ssr.md) is in preview. Server-rendered pages are
  hydrated, and prerendered pages are when `NetWasmUIHydrate` is on; a node that does not match the
  client render is replaced, with a console warning.
- No hot reload: the dev server rebuilds (~3 s) and reloads the page. `int`/`bool`/`string`
  signals, form fields, focus and scroll are restored; lists and objects are not. See
  [Getting started](getting-started.md#developing).
- `.nwui` editor support is syntax highlighting (VS Code) plus C# IntelliSense through
  [SharpLsp](templates.md#intellisense-with-sharplsp). Control flow is only
  `@if`/`@switch`/`@foreach`.
