# Embedding and several apps on one page

Run a NetWasm.UI app as a widget inside a page you don't own (a CMS page, an app in another
framework), or run several independent instances of it side by side. By default an app owns the
whole page: `app.Mount<App>("#app")` renders into `#app` and the router follows the address bar.
For that normal case, see [Set up an app](setup.md).

[`samples/Widgets`](../samples/Widgets) shows two instances of one module on one page.

## Run several instances on one page

Each instance needs its own DOM host: the `nwui.dom` JavaScript module (`dom.mjs`) that applies
the app's DOM changes and delegates its events. Normally that module is bundled into the app.
Here, the page creates one host per instance and passes it in.

**1. Let the page supply `nwui.dom`.** In the `.csproj`, turn off the bundled module, declare that
the page supplies it, and copy `dom.mjs` to the site:

```xml
<PropertyGroup>
  <NetWasmUIAddDomModule>false</NetWasmUIAddDomModule>
</PropertyGroup>
<ItemGroup>
  <NetWasmJavaScriptModule Include="nwui.dom" HostSupplied="true" />
  <Content Include="$(NetWasmUIDomModulePath)" Link="nwui\dom.mjs" CopyToPublishDirectory="PreserveNewest" />
</ItemGroup>
```

- `NetWasmUIDomModulePath` points at `dom.mjs` in the `NwUi.Browser` package. (The samples in this
  repository link `src/NetWasm.UI.Browser/dom.mjs` directly instead.)
- Without the `HostSupplied` item, NetWasm.Sdk 0.16.1 and later stop the build with `NWSDK108`
  (an imported module that nothing supplies).

**2. Create a host per instance in JavaScript**, and pass it to `open()` as the `nwui.dom` module:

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

const first = await mount(document.getElementById("first"), "First");
const second = await mount(document.getElementById("second"), "Second");
```

**3. Mount with an empty selector in C#.** An empty selector mounts directly into the host's
`root`. Keep the app so that you can stop it:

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

Each host has its own node table, templates and event listeners, and handles events only from its
own root.

## Add the other `nwui.*` modules

Some features use more JavaScript modules. When the page supplies `nwui.dom`, it must supply
these too. Copy each one the app uses next to `dom.mjs`, import it once on the page, and pass it
to every instance. The instances share it.

| Module | Needed for | File (MSBuild property) | Notes |
|---|---|---|---|
| `nwui.binding` | `@bind` on a `<select>`, and model binding: `BindSelect`, `BindMultiple`, `BindText`, `DomEvent.IsComposing`, `DomEvent.Values` | `binding.mjs` (`$(NetWasmUIBindingModulePath)`) | Without it, bound selects aren't applied again when their options arrive and don't write their first option when their value is empty, and events report no composition, selection or contenteditable text. |
| `nwui.files` | Reading files: `@bind` on a file input, `DomEvent.Files`, `DropZone` | `files.mjs` (`$(NetWasmUIFilesModulePath)`) | Without it, events report no files. |
| `nwui.announce` | `RouterOptions.Focus` or `Announce` | `announce.mjs` (`$(NetWasmUIAnnounceModulePath)`) | The instances share its one live region. It looks for the focus target in the whole document, not only inside the app's root. |
| `nwui.resize` | Observing sizes: `Html.OnResize` (`Accordion` and `AnchoredPanel` use it too) | `resize.mjs` (`$(NetWasmUIResizeModulePath)`) | Loading it plugs it into `dom.mjs`, so import it before the first instance starts. |
| `nwui.events` | Acting on the live event: `DomEvent.PreventDefault()`, `DataTransferTypes`, `DataTransferText`, `ClipboardTypes`, `ClipboardText`, `ReadDataTransferText(maxLength)`, `ReadClipboardText(maxLength)` | `events.mjs` (`$(NetWasmUIEventsModulePath)`) | |
| `nwui.eventdata` | Reading the live event's `DomEvent.TargetScroll`, `Offset`, `Page`, `WheelDelta`, `Touches`, `ChangedTouches`, `Code` or `IsTrusted` | `eventdata.mjs` (`$(NetWasmUIEventDataModulePath)`) | |
| `nwui.pointer` | `DomEvent.PointerId` | `pointer.mjs` (`$(NetWasmUIPointerModulePath)`) | |
| `nwui.target` | `DomEvent.TargetMatches(…)`, `DomEvent.TargetAttribute(…)` | `target.mjs` (`$(NetWasmUITargetModulePath)`) | |
| `nwui.capslock` | `DomEvent.CapsLock` | `capslock.mjs` (`$(NetWasmUICapsLockModulePath)`) | |
| `nwui.keys` | `@onkeydown:keys` in a template | `keys.mjs` (`$(NetWasmUIKeysModulePath)`) | |
| `nwui.capture` | `Element.HasPointerCapture(pointerId)` | `capture.mjs` (`$(NetWasmUICaptureModulePath)`) | |
| `nwui.selection` | `Element.GetSelectionRange()` | `selection.mjs` (`$(NetWasmUISelectionModulePath)`) | |
| `nwui.textselection` | `Element.GetTextSelection()`, `Element.SetTextSelection(…)`, `Html.SelectedText()` | `textselection.mjs` (`$(NetWasmUITextSelectionModulePath)`) | |
| `nwui.scroll` | `DomEvent.Scroll`: the scroll position a listener added with `ListenerFlags.ScrollPosition` gets | `scroll.mjs` (`$(NetWasmUIScrollModulePath)`) | Like `nwui.resize`, loading it plugs it into `dom.mjs`, so import it before the first instance starts. |
| `nwui.formreset` | `Html.OnFormReset` | `formreset.mjs` (`$(NetWasmUIFormResetModulePath)`) | |
| `nwui.keep` | Kept pages and content: `Route.KeepAlive`, `Html.KeepAlive` | `keep.mjs` (`$(NetWasmUIKeepModulePath)`) | It restores the scroll position of the whole window, not only of the app's root. |
| `nwui.time` | The user's time zone: `UserTime` | `time.mjs` (`$(NetWasmUITimeModulePath)`) | |
| `nwui.version` | `AppVersion` | `version.mjs` (`$(NetWasmUIVersionModulePath)`) | It finds the running version in its own URL, `…/v/<version>/browser/version.mjs`; anywhere else there is none. |
| `nwui.assets` | `Html.Asset`, `~/` in a template | `assets.mjs` (`$(NetWasmUIAssetsModulePath)`) | The path the app is served under comes from the page's `<base href>`, or else from the module's own URL, `…/browser/assets.mjs`; anywhere else it is `/`. |

Declare each module the app uses in the `.csproj`, like `nwui.dom` in step 1. Without the
declaration, the build stops with `NWSDK108`:

```xml
<NetWasmJavaScriptModule Include="nwui.binding" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.files" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.announce" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.resize" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.events" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.eventdata" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.pointer" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.target" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.capslock" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.keys" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.capture" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.selection" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.textselection" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.scroll" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.formreset" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.keep" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.time" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.version" HostSupplied="true" />
<NetWasmJavaScriptModule Include="nwui.assets" HostSupplied="true" />
```

Then import them once on the page and pass them to `open()`:

```js
import * as binding from "/nwui/binding.mjs";
import * as files from "/nwui/files.mjs";
import * as announce from "/nwui/announce.mjs";
import * as resize from "/nwui/resize.mjs";
import * as events from "/nwui/events.mjs";
import * as eventdata from "/nwui/eventdata.mjs";
import * as pointer from "/nwui/pointer.mjs";
import * as target from "/nwui/target.mjs";
import * as capslock from "/nwui/capslock.mjs";
import * as keys from "/nwui/keys.mjs";
import * as capture from "/nwui/capture.mjs";
import * as selection from "/nwui/selection.mjs";
import * as textselection from "/nwui/textselection.mjs";
import * as scroll from "/nwui/scroll.mjs";
import * as formreset from "/nwui/formreset.mjs";
import * as keep from "/nwui/keep.mjs";
import * as time from "/nwui/time.mjs";
import * as version from "/nwui/version.mjs";
import * as assets from "/nwui/assets.mjs";

const app = await open({
  modules: {
    "nwui.dom": host,
    "nwui.binding": binding,
    "nwui.files": files,
    "nwui.announce": announce,
    "nwui.resize": resize,
    "nwui.events": events,
    "nwui.eventdata": eventdata,
    "nwui.pointer": pointer,
    "nwui.target": target,
    "nwui.capslock": capslock,
    "nwui.keys": keys,
    "nwui.capture": capture,
    "nwui.selection": selection,
    "nwui.textselection": textselection,
    "nwui.scroll": scroll,
    "nwui.formreset": formreset,
    "nwui.keep": keep,
    "nwui.time": time,
    "nwui.version": version,
    "nwui.assets": assets,
  },
});
```

## `createDomHost` options

| Option | Default | Meaning |
|---|---|---|
| `root` | `document` | Where events are delegated from and mount selectors are resolved. An empty selector mounts directly into `root`. |
| `basePath` | the path of `<base href>`, or `""` | The path the app is served under. See [Routing](routing.md#hosting-and-base-path). |
| `history` | `window.history` | Replaces the browser History API, for a widget that must not change the URL or a shell that owns it. See below. |

A custom `history` object has:

- `currentPath()`, returning the current path;
- `navigate(path, replace)`;
- `onPopState(fn)`, returning `{ dispose() }`. That `dispose()` is called once, by `app.close()`
  or `host.dispose()`, whichever comes first;
- optionally `setTitle(title)`, to take route and page titles over (`title` is null when none
  applies). Without it, titles go to the document.
- optionally `position()` and `go(delta)`, which the router uses to undo a back navigation that
  was refused.

Instances on one page share `location`. Give at most one of them the window history, or give each
its own `history` object.

## Pitfalls

- Form field ids (`nwf1`, …) are only unique per instance. Set `Field.Id` explicitly when
  instances share a page. See [Forms](forms.md#set-a-fields-id).
- Every instance downloads and compiles the same `.wasm` once (the browser caches it), but each
  has its own memory and state. Share data through the page, for example with a `[JSExport]`
  method or a custom event.
- `app.Stop()` unmounts all components and disposes their effects and the app's singletons. Call
  it before `app.close()` in JavaScript.
- With a strict Content Security Policy, see [Security](security.md#content-security-policy).
