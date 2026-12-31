# Troubleshooting

Find your symptom below. Each entry gives the cause and the fix.

## The page is blank or a module fails to load

Open the browser's developer console first; the error there usually points to one of these:

- **The page was opened from `file://`.** ES modules and Wasm need HTTP. Run the dev server
  (`dotnet nwui-dev`) or any static server on `http://localhost`.
- **Wrong MIME type.** Serve `.mjs` as `text/javascript` and `.wasm` as `application/wasm`.
  Browsers cache a wrong module MIME type aggressively, so hard-reload (Ctrl+Shift+R) after you
  fix the server.
- **A Content Security Policy error.** NetWasm needs `'wasm-unsafe-eval'` and `blob:` in
  `script-src`. See [Security](security.md#content-security-policy).
- **An old browser.** NetWasm needs Chrome/Edge 137, Firefox 131 or Safari 18.4. See
  [Compatibility](compatibility.md#browsers).
- **Nothing mounts.** `app.Mount<App>()` mounts into `#app` by default, and
  `app.Mount<App>("#root")` into another selector. `index.html` needs an element that matches.

## A deep link returns 404

A deep link is a URL such as `/todos/3` that the user opens directly, not by clicking a link in
the app.

- **The server has no SPA fallback.** The server must answer unknown paths with `index.html`. If
  the page instead loads `/todos/browser/App.mjs`, `index.html` and `app.mjs` use relative URLs:
  make them absolute (`/app.mjs`, `/browser/App.mjs`). See [Hosting](deployment.md#hosting).
- **You started the app with `dotnet run`.** The NetWasm SDK's own server has no SPA fallback.
  Use `dotnet nwui-dev`.
- **The path contains a dot.** The dev server falls back to `index.html` only for paths without a
  file extension, and `/users/john.doe` looks like a file. Avoid dots in the last segment of a
  route, or configure your production server's fallback differently.

## The browser shows old code after a change

The dev server sends `Cache-Control: no-cache`, so a normal reload is enough. Other servers may let browsers
keep `browser/*.wasm`, whose name does not change between builds. Publish with
[versioned files](deployment.md#versioned-files), and have the pages sent with `Cache-Control: no-cache`.

If a worker call fails with "A value between the app and a worker can't be read: they may be from
different builds", the browser has an old file of the app or of the worker.

## A change does not show up

`Build()` runs once, so a value only updates where the framework can track it:

- **A signal was read directly in `Build()`.** Reading `count.Value` in `Build()` or `OnInit`, or
  reading a `Prop<T>` there, takes a snapshot. Read it inside a `Func` instead:
  `Text(() => count.Value)`, `Class(() => …)`, `When(() => …)`, or `@count` in a template.
- **A plain component property changed.** Plain properties are read once. Use `Prop<T>` (`@prop`
  in templates) or pass a `Signal<T>` for values that change. See [Props](components.md#props).
- **A list was changed in place.** Assign a new list, or call `signal.Touch()`.
- **`Use(context)` returned nothing.** It was called inside a `Computed` or after an `await`, where
  there is no scope to look in. Call it while building and keep the result.

## `DateTime.Now` or `DateTime.Today` is wrong

They are in UTC in the browser, not in the user's time zone, and `ToLocalTime()` changes nothing.
Use `UserTime.Now` and `UserTime.Today`. See [Show times in the user's time zone](js-interop.md#show-times-in-the-users-time-zone).

## Build errors

### Template and service errors

- **`NWUI001`–`NWUI003`.** Errors from the template generator. They point at the line in the
  `.nwui` file; see [Templates](templates.md#errors).
- **`NWUI005` next to `CS0246` at a tag.** A tag that starts with an upper-case letter is a
  component, and no component of that name exists. Write an HTML element in lower case (`<div>`),
  or use the component name the error suggests.
- **`NWUI007` at a lower-case tag.** `<stepper>` is an unknown element to the browser, not your
  `Stepper` component. Write `<Stepper>`. If you do mean an element of your own, give its name a
  hyphen, as custom elements need one.
- **`CS0619` at an `@on…` attribute.** The value returns a delegate that isn't a handler for that
  event. Return an `Action` or `Action<DomEvent>`, or the type of the component's event; or end the
  value with `;` to run it on each event. See [Code as a handler](templates.md#code-as-a-handler).
- **`CS0246` alone at a tag.** Check the component's name and the `@using` for its namespace.
- **`NWUI010`.** A type passed to `builder.Services.AddSingleton<TService, TImplementation>()` (or
  `Services.AddLazy<TService, TImplementation>()`) cannot be constructed: it is abstract, has a
  private constructor or several constructors, or has `ref`/`params` parameters. See
  [Services](services.md#auto-wired-services).
- **That call throws `InvalidOperationException` at run time.** The generator did not intercept
  it. Check that the project references NwUi and that `InterceptorsNamespaces` includes
  `NetWasm.UI.Generated`.

- **`NWUI101`.** A worker contract has a method or a type that can't be sent; the message names it. For
  a type that contains itself, such as a tree node, give the contract a `JsonContext`. See
  [Send your own types](workers.md#send-your-own-types).

### Package and reflection errors

- **`NU1202` for a NuGet package.** The package has only assets NetWasm cannot use. NetWasm can
  use packages with a `net10.0`, `net9.0`, `net8.0` or .NET Standard asset.
- **`PlatformNotSupportedException` from a library.** The library reached reflection or another
  operation NetWasm does not support. See [Libraries and packages](libraries.md#what-fails-at-run-time).
- **`System.Text.Json` fails.** NetWasm has no reflection. Use a source-generated
  `JsonSerializerContext`; see [Serialize JSON](libraries.md#serialize-json).
- **References to `NetWasm.System.*` packages.** These packages are retired. Remove the references:
  the framework includes them from NetWasm.Sdk 0.14. See [Libraries and packages](libraries.md).

### JavaScript and SDK errors

- **`NWSDK078`.** The page module could not be written. Check that the app has a `[JSExport]`
  start method; it does not need a `Main`.
- **A `[JSImport]` method does not compile or bind.** `[JSImport]` methods must be `static extern`.
  A host function used as `JSSubscription` must return an object with a `dispose()` method. See
  [JavaScript interop](js-interop.md#pitfalls).
- **`NWSDK108` for `nwui.dom`, `nwui.binding`, `nwui.files`, `nwui.announce`, `nwui.resize`,
  `nwui.events`, `nwui.pointer`, `nwui.target`, `nwui.capslock`, `nwui.keys`, `nwui.capture`, `nwui.selection`,
  `nwui.textselection`, `nwui.scroll` or `nwui.formreset`.** The app sets `NetWasmUIAddDomModule=false` and passes its own
  host to `open()`.
  Declare the modules with
  `<NetWasmJavaScriptModule Include="nwui.dom" HostSupplied="true" />`; see
  [Embedding](embedding.md).
- **`nwui.dom` is missing at run time.** The `NwUi.Browser` package adds `dom.mjs` to apps with
  `OutputType` `JsModule` or `Exe`. With `NetWasmUIAddDomModule=false`, you must pass your own
  host to `open()`; see [Embedding](embedding.md).

## The build is very slow

`wasm-opt` at `Oz` can take minutes for an app that uses `HttpClient` or `System.Text.Json`.

- Use `-p:NetWasmOptimization=O1` for Debug builds, as `samples/Fetch` does, and keep `Oz` for
  releases.
- The dev server already uses `Debug` and `O0`, unless you pass `--release`.

## The Wasm got much bigger

Look for:

- string interpolation with non-string values,
- interface calls such as `IFormattable`,
- new generic instantiations,
- `Uri.EscapeDataString`.

See [Keeping the Wasm small](deployment.md#keeping-the-wasm-small).

## Known limitations

- **No reflection.** Libraries that rely on it throw at run time. See
  [Libraries and packages](libraries.md).
- **One app per Wasm module instance.** In the browser, `Scheduler`, `Renderer`, the tracker and
  `Router.Current` are static. An app can mount
  [several roots](services.md#one-app-several-roots-netwasmappcreatebuilder). On a .NET server each
  render has its own; see [State ownership](ssr.md#state-ownership).
- **`ErrorBoundary` does not catch everything.** An exception thrown outside the framework (your own
  `JSImport` callbacks, timers) is not caught. See [Error handling](error-handling.md).
- **No hash routing.**
- **[Server-side rendering](ssr.md) is in preview.** Server-rendered pages are hydrated.
  Prerendered pages are hydrated when `NetWasmUIHydrate` is on. A node that does not match the
  client render is replaced, with a console warning.
- **No hot reload.** The dev server rebuilds (~3 s) and reloads the page. `int`/`bool`/`string`
  signals, form fields, focus and scroll are restored; lists and objects are not. See
  [Getting started](getting-started.md#developing).
- **Limited editor support.** `.nwui` files get syntax highlighting in VS Code, and C#
  IntelliSense through [SharpLsp](templates.md#intellisense-with-sharplsp).
- **Template control flow is only `@if`, `@switch` and `@foreach`.**
