# JavaScript interop

Call JavaScript from C#, and C# from JavaScript, with NetWasm's `[JSImport]` and `[JSExport]`.
NetWasm.UI renders the DOM through its own interop layer (`dom.mjs`), so most apps never need
this. You need it for:

- **JS libraries** that own a piece of the DOM: charts, maps, editors.
- **Browser APIs** the framework does not wrap, such as geolocation, canvas and
  `IntersectionObserver`. Look in the `NetWasm.Browser` package first: it has the
  [clipboard](components.md#copy-and-paste-text), `localStorage`, IndexedDB, and picking and saving
  files.
- **Embedding**: letting an existing JavaScript page call into your app.

This page covers what matters in a NetWasm.UI app. For every supported type and option, see
NetWasm's [JavaScript interop](https://github.com/zion-sati/NetWasm/blob/main/docs/javascript-interop.md)
guide. The examples come from `samples/Interop`, which CI builds and tests.

## Call a JavaScript function

1. Write the function in an ES module:

   ```js
   // meter.mjs
   export function setValue(meter, value) { meter.setValue(value); }
   ```

2. Register the module in the project file under a module name:

   ```xml
   <ItemGroup>
     <NetWasmJavaScriptModule Include="meter.mjs" Module="interop.meter" />
   </ItemGroup>
   ```

3. Declare the function in C# and call it like any static method:

   ```csharp
   using System.Runtime.InteropServices.JavaScript;

   internal static class MeterJs
   {
       private const string Module = "interop.meter";

       [JSImport("setValue", Module)]
       public static extern void SetValue(JSObject meter, int value);
   }
   ```

   In a template, `@onclick="MeterJs.SetValue(meter, level.Value)"` calls it on each click.

- An import must be `static extern` and must name its module. (`static partial` also works, but
  only with an access modifier; otherwise you get `NWJS001`.)
- The module is bundled into the app's generated `.mjs`. A missing file is `NWSDK093`.
- Modules for the page host run in the page, so they can use `document` and `window`.
- Keep the JS module thin. Pass strings and numbers, not big object graphs. A synchronous import
  with only primitive parameters and a primitive result compiles to a direct Wasm call.
- An error thrown in JS arrives in C# as a `JSException`.

## Show times in the user's time zone

In the browser, .NET's local time zone is UTC. `DateTime.Now`, `DateTime.Today` and `ToLocalTime()`
give UTC, so near midnight `Today` can be another day than the user's. `UserTime` asks the browser
instead:

```csharp
var today = UserTime.Today;                               // the user's date
var now = UserTime.Now;                                   // a DateTimeOffset with the user's offset
var created = UserTime.FromUtc(order.CreatedUtc);         // a UTC DateTime from your data
var shipped = UserTime.From(order.Shipped);               // a DateTimeOffset
var text = created.ToString("yyyy-MM-dd HH:mm");
```

- The offset is for the time you convert, not for now, so daylight saving time is right.
- Store and send UTC. Convert only what you show.
- A [prerendered](deployment.md#prerendering) or [server-rendered](ssr.md) page is not made in the
  user's browser, so it can't know the time zone, and `UserTime` gives UTC there. The app shows the
  user's time when it starts, so a time can change on screen. A text that differs is corrected without a
  warning. Elements that differ, as from an `@if` on `UserTime.Today`, are replaced, and the console warns
  that nodes did not match. Show the time after mount to avoid both.
- `UserTime.Now` doesn't update what it is shown in. For a clock, set a signal in
  `Html.SetInterval`.
- In unit tests, `TestRenderer.RenderIn(timeZone, component)` renders for a user in that time zone. See
  [Testing](testing.md).
- An app that doesn't use `UserTime` downloads nothing for it.

## Await a JavaScript promise

An import that returns `Task` or `Task<T>` awaits a JS `Promise`. Use a plain `[JSImport]`, not
`JSImportPromise`:

```js
export async function load() {
  lib = await import(new URL("vendor/meter-lib.mjs", document.baseURI).href);
}
```

```csharp
[JSImport("load", Module)]
public static extern Task Load();
```

To show the result in the UI, wrap the call in a [`Resource`](async.md):

```csharp
var position = Resource.Create(ct => GeoJs.GetPositionAsync().WaitAsync(ct));
```

JS promises cannot be cancelled. `WaitAsync(ct)` stops waiting when the resource is refetched or
disposed, but the JS work keeps running.

## Keep a reference to a JS object

An import that returns `JSObject` gives C# a reference to a JS object. Pass it back to other
imports:

```csharp
[JSImport("create", Module)]
public static extern JSObject Create(string selector, int max);
```

A `JSObject` owns a handle. Dispose it when you are done, or the JS object stays alive.

## Callbacks from JavaScript

To let JS call you back, write a JS function that takes the callback and returns an object with
`dispose()`:

```js
export function onChange(meter, fn) {
  meter.onChange = fn;
  return { dispose() { meter.onChange = undefined; } };
}
```

Declare it with exactly one delegate parameter and a `JSSubscription` result. Any other shape is
`NW1003`:

```csharp
[JSImport("onChange", Module)]
public static extern JSSubscription OnChange(JSObject meter, Action<int> handler);
```

- Disposing the subscription calls `dispose()` and releases the C# delegate.
- The callback runs outside the framework's event handlers. Wrap signal writes in
  `Scheduler.Batch` so that effects and the DOM update once (see
  [Batching](reactivity.md#batching)).
- An exception in the callback is **not** caught by an `ErrorBoundary`. Catch it in the callback,
  for example to set an error signal. See [Error handling](error-handling.md).

## Wrapping a JS library in a component

A library that owns DOM needs an element to render into, and it must be torn down with the
component. `samples/Interop/Meter.cs` shows the pattern:

```csharp
public sealed class Meter : Component
{
    private static int instances;

    public Signal<int> Level { get; set; } = null!;

    protected override Node Build()
    {
        var id = "meter-" + (++instances).ToString();
        var level = Level;
        JSObject? meter = null;
        JSSubscription? changes = null;

        OnMount(() =>                                        // 1. the element is in the document
        {
            meter = MeterJs.Create("#" + id, 10);
            MeterJs.SetValue(meter, level.Peek());
            changes = MeterJs.OnChange(meter, v => Scheduler.Batch(() => level.Value = v));
        });

        new Effect(() =>                                     // 2. signal -> library
        {
            var value = level.Value;
            if (meter is not null)
            {
                MeterJs.SetValue(meter, value);
            }
        });

        OnCleanup(() =>                                      // 3. component removed
        {
            changes?.Dispose();
            if (meter is not null)
            {
                MeterJs.Destroy(meter);
                meter.Dispose();
            }
        });

        return Div(Id(id), Class("meter"));                  // empty: the library owns it
    }
}
```

1. **Create the library object in `OnMount`.** While `Build` runs, the element is not in the
   browser yet. `OnMount` runs after the DOM operations were applied. Either give the container a
   unique `id` (from `UseId()`) and look it up in JS with `document.querySelector`, or pass the
   element itself: `BrowserDom.GetHandle(element)` returns its `HTMLElement` as a `JSObject` for
   an import that takes `JSObject` (dispose it with the library).
2. **Push changes with an `Effect`.** The effect reads the signal, so it re-runs on every change.
   Its first run happens during `Build`, before the library exists, which is why it checks for
   `null`. In `OnMount`, `Peek()` reads the signal without subscribing.
3. **Tear down in `OnCleanup`.** It runs when the component, `When` branch, `Each` row or page is
   removed. Call the library's destroy function, then dispose the `JSObject` and every
   `JSSubscription`. Otherwise the JS object and the C# callback stay alive.

Do not render framework children inside the library's container: both sides would change the
same DOM.

### Example: a three.js scene

The [JS interop example](https://netui.dev/examples/js-interop/) shows a three.js cube, with its
source. Libraries that draw continuously, such as three.js and Babylon.js, need two more things:

- **Keep the render loop in JavaScript.** Call into C# when something happens (a click, a finished
  animation) and from C# when a signal changes, not once per frame.
- **Load the library when it is needed.** `await import(…)` in a `load` function keeps it out of the
  app's startup. The component can be removed while it loads, so check that before creating the
  scene:

```csharp
OnMount(() => _ = StartAsync());
OnCleanup(() =>
{
    removed = true;
    scene.Peek()?.Dispose();
});

async Task StartAsync()
{
    await ThreeJs.Load();
    if (!removed)
    {
        var created = new Scene("#" + id);              // wraps the JSObject
        Scheduler.Batch(() => scene.Value = created);
    }
}

new Effect(() => scene.Value?.SetColor(color.Value));   // runs when the scene is ready, too
```

Keeping the scene in a signal means its effects run once it exists, so no value has to be pushed by
hand. In `Dispose`, stop the loop and call the library's own `dispose()` functions: three.js does not
free GPU memory by itself.

The example puts its imports behind an interface and gets it with `@inject IThreeJs Three`, because
the page is also rendered on a server, where there is no JavaScript. The browser registers the
`[JSImport]` implementation and the server one that is never called, since `OnMount` does not run
there. See [Services and DI](services.md).

## Call C# from JavaScript

`[JSExport]` makes a static method callable from the page. The generated module's `open()`
returns an object with the exports:

```csharp
public static partial class Program
{
    [JSExport("start")]
    public static async Task Start()
    {
        await MeterJs.Load();
        NetWasmApp.Run<InteropPage>();
    }
}
```

```js
import { open } from "/browser/Interop.mjs";
const app = await open();
await app.start();
```

- An async export returns a `Promise` to JS.
- To update the UI from an export, write signals inside `Scheduler.Batch`.
- If the build reports `NWSDK078`, add a `Main` method next to the export, even an empty one.
- See [Embedding](embedding.md) for start and stop exports, and several apps on one page.

## Pitfalls

| Symptom | Cause |
|---|---|
| `NW1003` | A callback import needs exactly one delegate parameter and a `JSSubscription` result. |
| `NWJS001` | A `static partial` import without an access modifier. Use `static extern`. |
| `NWSDK093` | The `NetWasmJavaScriptModule` file does not exist. |
| `NWSDK108` | A `[JSImport]` names a module that is neither bundled nor declared. Add a `NetWasmJavaScriptModule` with the file, or `Include="name" HostSupplied="true"` when the page passes the module to `open()`. |
| `NWSDK109` | Two different files are declared for one module name. |
| `NWSDK110` | A library declares a `HostSupplied` module. Only the app may declare one. |
| `NWSDK078` | The page module could not be written. Check first that the app has a `[JSExport]` method. |
| `JSException` | The JS function threw. The message is the JS value's `toString()`, such as `TypeError: x is undefined`. |
| `querySelector` returns `null` | It was called while building. Move the call to `OnMount`. |
| The library keeps running after navigation | `OnCleanup` is missing, or a `JSObject`/`JSSubscription` was not disposed. |
| The UI updates several times per callback | Signal writes outside `Scheduler.Batch`. |
| Blocked by Content Security Policy | NetWasm needs `script-src 'self' blob: 'wasm-unsafe-eval'`. See [Security](security.md#content-security-policy). |

Every import adds code to the Wasm module. In a size-sensitive app, keep imports few and simple.
