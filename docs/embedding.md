# Embedding and several apps on one page

By default an app owns the page: `app.Mount<App>("#app")` mounts into `#app` and the router
follows `location`. NetWasm.UI can also run as a widget inside another page, in several
independent instances. `samples/Widgets` shows two instances of one module side by side.

## One DOM host per instance

The browser module `nwui.dom` (`dom.mjs`) is normally bundled into the app. To run several
instances, give each Wasm instance its own host instead:

1. In the `.csproj`, turn off the bundled module, declare that the page supplies `nwui.dom`, and
   copy `dom.mjs` to the site:

   ```xml
   <PropertyGroup>
     <NetWasmUIAddDomModule>false</NetWasmUIAddDomModule>
   </PropertyGroup>
   <ItemGroup>
     <NetWasmJavaScriptModule Include="nwui.dom" HostSupplied="true" />
     <Content Include="$(NetWasmUIDomModulePath)" Link="nwui\dom.mjs" CopyToPublishDirectory="PreserveNewest" />
   </ItemGroup>
   ```

   Without the `HostSupplied` item, NetWasm.Sdk 0.16.1 and later stop the build with `NWSDK108`
   (an imported module that nothing supplies). `NetWasmUIDomModulePath` points at `dom.mjs` in the
   `NwUi.Browser` package. The samples in this repository link `src/NetWasm.UI.Browser/dom.mjs`
   directly instead.

2. Create a host per instance and pass it as the `nwui.dom` import module:

   ```js
   import { open } from "/browser/Widgets.mjs";
   import { createDomHost } from "/nwui/dom.mjs";

   async function mount(root, label) {
     const host = createDomHost({ root });
     const app = await open({ modules: { "nwui.dom": host } });
     app.start(label);
     return {
       async close() {
         app.stop();          // a [JSExport] that stops the NetWasm.UI app
         await app.close();   // releases the Wasm instance
         host.dispose();      // removes the event listeners
       },
     };
   }
   ```

3. In C#, mount into the host's root with an empty selector, and keep the app to stop it:

   ```csharp
   private static NetWasmApplication? app;

   [JSExport("start")]
   public static void Start(string label)
   {
       app = NetWasmApp.CreateBuilder().Build();   // no AddRouting: a widget doesn't own the URL
       app.Mount(new CounterWidget(label), "");
   }

   [JSExport("stop")]
   public static void Stop() => app?.Stop();
   ```

Each host has its own node table, templates and event listeners, and delegates events only from
its own root.

An app that uses model binding (`BindSelect`, `BindMultiple`, `BindText`, `DomEvent.IsComposing`,
`DomEvent.Values`) also imports `nwui.binding`. Declare it as well
(`<NetWasmJavaScriptModule Include="nwui.binding" HostSupplied="true" />`), copy
`$(NetWasmUIBindingModulePath)` (`binding.mjs`) next to `dom.mjs`, import it once on the page (`import * as binding from "/nwui/binding.mjs";`), and pass it to each
instance as `{ "nwui.dom": host, "nwui.binding": binding }`; the instances share it. Without it, bound selects aren't
applied again when their options arrive, and events report no composition, selection or contenteditable text.

An app that reads files (`@bind` on a file input, `DomEvent.Files`, `DropZone`) also imports
`nwui.files`. Declare it (`<NetWasmJavaScriptModule Include="nwui.files" HostSupplied="true" />`;
without it the build stops with `NWSDK108`), copy `$(NetWasmUIFilesModulePath)` (`files.mjs`) next to `dom.mjs`, import it once
on the page (`import * as files from "/nwui/files.mjs";`), and pass it to each instance as
`{ "nwui.dom": host, "nwui.files": files }`; the instances share it. Without it, events report no
files.

An app that turns on `RouterOptions.Focus` or `Announce` also imports `nwui.announce`. Declare it
(`<NetWasmJavaScriptModule Include="nwui.announce" HostSupplied="true" />`; without it the build stops
with `NWSDK108`), copy `$(NetWasmUIAnnounceModulePath)` (`announce.mjs`) next to `dom.mjs`, import it once on the page
(`import * as announce from "/nwui/announce.mjs";`), and pass it to each instance as
`{ "nwui.dom": host, "nwui.announce": announce }`; the instances share it, and its one live region. It looks for the
focus target in the whole document, not only inside the app's root.

An app that observes sizes (`Html.OnResize`, which `Accordion` and `AnchoredPanel` use too) also
imports `nwui.resize`. Declare it (`<NetWasmJavaScriptModule Include="nwui.resize" HostSupplied="true" />`;
without it the build stops with `NWSDK108`), copy `$(NetWasmUIResizeModulePath)` (`resize.mjs`) next
to `dom.mjs`, import it once on the page (`import * as resize from "/nwui/resize.mjs";`), and pass it
to each instance as `{ "nwui.dom": host, "nwui.resize": resize }`; the instances share it. Loading it
is what plugs it into `dom.mjs`, so import it before the first instance starts.

An app that acts on the live event (`DomEvent.PreventDefault()`, `DataTransferTypes`,
`DataTransferText`, `ClipboardTypes`, `ClipboardText`, `ReadDataTransferText(maxLength)` or
`ReadClipboardText(maxLength)`) also imports `nwui.events`. Declare it
(`<NetWasmJavaScriptModule Include="nwui.events" HostSupplied="true" />`; without it the build stops
with `NWSDK108`), copy `$(NetWasmUIEventsModulePath)` (`events.mjs`) next to `dom.mjs`, import it once
on the page (`import * as events from "/nwui/events.mjs";`), and pass it to each instance as
`{ "nwui.dom": host, "nwui.events": events }`; the instances share it.

An app that reads `DomEvent.Scroll` (the scroll position a listener added with
`ListenerFlags.ScrollPosition` gets) also imports `nwui.scroll`. Declare it
(`<NetWasmJavaScriptModule Include="nwui.scroll" HostSupplied="true" />`; without it the build stops
with `NWSDK108`), copy `$(NetWasmUIScrollModulePath)` (`scroll.mjs`) next to `dom.mjs`, import it once
on the page (`import * as scroll from "/nwui/scroll.mjs";`), and pass it to each instance as
`{ "nwui.dom": host, "nwui.scroll": scroll }`; the instances share it. As with `nwui.resize`, loading
it plugs it into `dom.mjs`, so import it before the first instance starts.

## `createDomHost` options

| Option | Default | Meaning |
|---|---|---|
| `root` | `document` | Where events are delegated from and mount selectors are resolved. An empty selector mounts directly into `root`. |
| `basePath` | the path of `<base href>`, or `""` | The path the app is served under. See [Routing](routing.md#hosting-and-base-path). |
| `history` | `window.history` | An object with `currentPath()`, `navigate(path, replace)` and `onPopState(fn)` returning `{ dispose() }`, and optionally `setTitle(title)` to take route and page titles over (`title` is null when none applies; without it they go to the document). Pass your own for a widget that must not change the URL. That `dispose()` is called once, by `app.close()` or `host.dispose()`, whichever comes first. |

Instances on one page share `location`. Give at most one of them the window history, or give
each its own `history` object.

## Things to watch

- Form field ids (`nwf1`, …) are only unique per instance. Set `Field.Id` explicitly when
  instances share a page. See [Forms](forms.md#fields).
- Every instance downloads and compiles the same `.wasm` once (the browser caches it), but each
  has its own memory and state. Share data through the page, for example with a `[JSExport]`
  method or a custom event.
- `app.Stop()` unmounts all components, disposes their effects and the app's singletons. Call
  it before `app.close()` in JavaScript.
- With a strict Content Security Policy, see [Security](security.md).
