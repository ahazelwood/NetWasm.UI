# Lazy routes and views (code splitting)

With NetWasm's code splitting, a page or a view that only some users open can live in a piece of its own:
`<App>.<piece>.lazy.wasm`, fetched the first time it's shown. The app's own `.wasm` gets smaller, so the first page
starts sooner. NetWasm.UI wraps it in three helpers, `LazyPage` for routes, `Lazy` for any view and `<Lazy>` in
templates. See NetWasm's [code splitting](https://github.com/zion-sati/NetWasm/blob/main/docs/code-splitting.md) for
how the build cuts the pieces.

Turn it on in the app's project:

```xml
<PropertyGroup>
  <NetWasmCodeSplitting>true</NetWasmCodeSplitting>
</PropertyGroup>
```

It needs NetWasm's JavaScript host (a `JsModule` app, as the templates make). Without the property, the same code
builds and runs: each lazy view builds its content at once, and its fallback never shows. An app that uses none of
these helpers compiles to the same bytes as before.

## Lazy routes

```csharp
Routes(
    Route("/", Home),
    Route("/reports", LazyPage("reports", _ => new ReportsPage().Render()).Fallback(Spinner), title: "Reports"),
    Route("/users/{id}", LazyPage("user", p => new UserPage(p.Get("id")).Render()).Fallback(Spinner)),
    Route("/settings/*", LazyPage("settings", _ => SettingsLayout())))   // a layout: its nested Routes are in the piece
```

- `LazyPage(piece, p => …)` is a route's page. It gets the route's parameters and renders into a `<div>` of its own.
  `title`, `meta`, nested routes and `Router.Match` work as for any route: the route itself is in the main module.
- `.Fallback(…)` is shown while the piece loads. A method group (`Spinner`) works here. Without a fallback, the page is
  empty until the piece arrives.
- Once a piece is loaded, its pages build at once, without the fallback, for the rest of the session.
- A navigation that leaves before the piece arrives builds nothing.

## Lazy views

```csharp
Div(
    Button("Settings", OnClick(() => open.Value = true)),
    When(() => open.Value, () => Section(Lazy("settings-dialog", () => new SettingsDialog().Render()).Fallback(Spinner))))
```

`Lazy(piece, () => …)` is a region of its parent, like `Suspense`, so it can't be a component's or a page's only node:
put it in an element.

In a template:

```html
<aside>
    <Lazy piece="help">
        <HelpContent />
        <template slot="Fallback"><p>Loading…</p></template>
    </Lazy>
</aside>
```

The content needs exactly one root node, and the `Fallback` slot is optional. `piece` must be a constant name (see
below). `<Lazy>` can't be the only content of a template or block.

A component of your own or of a library can be named `Lazy` too. `<Lazy piece="…">` makes that component only where the
plain name `Lazy` means it: in a template whose namespace is the component's or inside it, or with an alias, such as
`@using Lazy = Kit.Lazy`. A plain `@using Kit` doesn't change the tag. Without a `piece` attribute, `<Lazy>` is never the
built-in tag.

## Preloading

```csharp
NavLink("/reports", "active", PreloadLazyOn("reports"), "Reports")   // on pointerenter and on focus
await PreloadLazy("reports");                                         // from code
```

`PreloadLazyOn` starts fetching a piece the first time the pointer moves over the element or it gets focus, so the
piece is usually there by the click. It tries once per element. A failed preload is ignored: opening the page loads it
again and reports the error there.
`PreloadLazy` completes once the piece is loaded, and throws if the load fails.

Publishing adds `<link rel="preload">` for the app's own module, but not for the pieces: preloading them all at
startup would download what splitting left out.

## When a piece fails to load

A failed load (the network, a changed deployment) goes to the nearest [`ErrorBoundary`](error-handling.md), or else to
`App.OnError`, or else to the console. The piece stays unloaded, so `BoundaryError.Reset()` loads it again:

```csharp
Main(ErrorBoundary(
    () => Div(Routes(/* lazy routes */)),
    e => Div(P("Could not load the page."), Button("Retry", OnClick(e.Reset)))))
```

### After a new deployment

Pieces are not fingerprinted: a new deployment serves new bytes at the same name. A page still running the old main
module checks a piece against its own manifest, so the new piece fails with
"lazily loaded piece '…' failed its integrity check". Loading it again gets the same bytes and fails the same way, so
`Reset` can't help: only a full page reload, which gets the new main module, can. `samples/LazyRouting` reloads the page
when the message says so, and calls `Reset` otherwise:

```csharp
private static void Retry(BoundaryError error)
{
    if (error.Message.Contains("failed its integrity check", StringComparison.Ordinal))
    {
        PageJs.Reload();                                        // [JSImport] of a function that calls location.reload()
        return;
    }

    error.Reset();
}
```

## The rules for a call the build can split

The build moves into a piece the code that only its lambda reaches. It can only do that for a call written like this:

- **The piece name is a string constant** of 1 to 64 lowercase letters, digits and hyphens, starting with a letter or
  digit. It names the file. Calls with the same name share one piece. `Lazy`, `LazyPage`, `PreloadLazy` and
  `PreloadLazyOn` throw `ArgumentException` for any other name, with or without splitting.
- **The body is a lambda written at the call**, not a method group or a local function, and not one the call also
  stores somewhere.
- **The fallback goes after the call**, with `.Fallback(…)`. Code splitting allows only simple values after the body,
  and a lambda there is never one.

A call that breaks a rule still works, but its code stays in the main module, and the build warns `NW1022`:

| Call | Result |
| --- | --- |
| `Lazy("reports", () => …)` | splits |
| `LazyPage("user", p => …)` | splits |
| `Lazy("reports", BuildReports)` | `NW1022`: "its body is not a lambda" |
| `Lazy(name, () => …)` | `NW1022`: "its piece name is not a constant string" |

Code that a piece shares with the main module, or with another piece, stays in the main module. Each piece's line in
the build output gives its size:

```text
NetWasm code splitting: main module 367339 bytes (LazyRouting.wasm).
NetWasm code splitting: piece 'reports' 60947 bytes (LazyRouting.reports.lazy.wasm).
```

### A lazy view in a nested lambda

One shape splits without a warning but doesn't move anything: a `Lazy(…)` in a lambda inside another lambda, whose body
uses only the outer lambda's variables. C# caches that body's delegate in the outer lambda's closure, and the build
doesn't recognize the cache, so the code stays in the main module and the build says nothing:

```csharp
// Doesn't split: the body uses only p, from the outer lambda, and it's made in the ErrorBoundary's lambda.
Route("/users/{id}", p => Div(ErrorBoundary(() => Section(Lazy("user", () => UserPage(p.Get("id")))), Oops)))

// Splits: the body uses a local of the lambda it's made in.
Route("/users/{id}", p => Div(ErrorBoundary(() =>
{
    var id = p.Get("id");
    return Section(Lazy("user", () => UserPage(id)));
}, Oops)))
```

`LazyPage` and the `<Lazy>` tag never have this problem: `LazyPage`'s body gets the parameters itself, and the
template compiler makes each `<Lazy>` body in a scope of its own. Check the build output for the piece if you write
`Lazy(…)` inside `ErrorBoundary`, `Suspense`, `When` or `Each` lambdas.

## Server rendering and prerendering

- **Server rendering** runs the .NET build of NetWasm.UI, where a lazy view builds its content at once. The page is
  rendered in full.
- **Prerendering** runs the published app in Node, which loads pieces, so prerendered pages have the lazy content.
- **Starting over a prerendered or server-rendered page:** the piece isn't loaded when the app starts, so the first
  build shows the fallback in place of the content until the piece arrives, and hydration replaces those nodes. To
  avoid that, load the first page's pieces before starting, for example from the path the start export is given:

  ```csharp
  [JSExport("start")]
  public static async Task Start(string path)                 // app.mjs: await app.start(location.pathname)
  {
      if (path.StartsWith("/reports", StringComparison.Ordinal))
      {
          await PreloadLazy("reports");
      }

      BrowserApp.Start(new AppRoot(), "#app");
  }
  ```

- Hosts that link one module (WASI, components) can't split: keep `NetWasmCodeSplitting` off there, and lazy views
  build at once.

## Sizes

`samples/LazyRouting` (Release, Oz; Brotli at quality 11):

| Module | Raw bytes | Brotli bytes |
| --- | --- | --- |
| One module, without splitting | 747,487 | 195,048 |
| Main module, split | 367,339 | 101,897 |
| `reports` (LINQ grouping, number formatting) | 60,947 | 17,260 |
| `settings` (regular expressions) | 303,270 | 69,971 |
| `user` (dates, `int.Parse`) | 92,264 | 27,496 |
| `docs` (a layout with nested routes) | 2,943 | 947 |
| `help` (a `<Lazy>` in a template) | 1,468 | 608 |

The main module is 51% smaller raw and 48% smaller with Brotli. All six files together are 11% larger than the single
module (stand-ins and imports), and a visitor downloads a piece only when they open its page.

A call from the main module into a loaded piece costs about 6 ns more than a direct call (NetWasm's measurement), and
the first opening of a page costs its piece's download.
