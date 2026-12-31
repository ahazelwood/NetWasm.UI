# Error handling

Wrap part of the UI in an `ErrorBoundary` to show a fallback, instead of a broken page, when
something inside it throws. The user can retry from the fallback.

An exception thrown inside the UI goes to the nearest `ErrorBoundary`. If there is none, it goes
to [`App.OnError`](#handle-uncaught-errors-with-apponerror). If that is not set either, it is
rethrown once the current update has reached the DOM, so it still shows up in the browser console.

## Show a fallback with ErrorBoundary

In a template, put the content and a `<template slot="Fallback">` inside `<ErrorBoundary>`.
`context` names the `BoundaryError` variable (default `error`):

```razor
<section>
    <ErrorBoundary>
        <Dashboard />
        <template slot="Fallback" context="error">
            <p>Something went wrong: @error.Message
               <button @onclick="error.Reset()">Retry</button></p>
        </template>
    </ErrorBoundary>
</section>
```

In C#:

```csharp
using static NetWasm.UI.Html;

Div(
    ErrorBoundary(
        () => new Dashboard().Render(),
        error => P(
            "Something went wrong: " + error.Message,
            Button("Retry", OnClick(_ => error.Reset())))));
```

When something inside the content throws, the content is torn down (nodes, effects and listeners)
and the fallback is rendered in its place.

The fallback gets a `BoundaryError`:

| Member | Meaning |
|---|---|
| `Exception` | The exception that was caught |
| `Message` | `Exception.Message` |
| `Reset()` | Clears the error and builds the content again, with fresh state |

### Template rules

- The content and the fallback must each have one root node.
- `<ErrorBoundary>` takes no attributes.
- It cannot be the only content of a template or a block, such as an `@if`/`else` branch, a
  `@switch` case, an `@foreach` body, a `@render` fallback, or the content or fallback of another
  `<ErrorBoundary>` or `<Suspense>`. Wrap it in an element, like `<section>` above.

## What is caught

| Where the exception is thrown | Where it goes |
|---|---|
| While building the content (components, `Build`, templates) | The enclosing boundary |
| An effect, `Text(() => …)`, reactive attribute, `When`/`Each` re-running later | The boundary around where the effect was created |
| An event handler | The boundary around the element with the listener |
| An `OnMount` or `OnActivated` callback | The boundary around the component that registered it |
| A [kept page](routing.md#keep-a-page-while-another-is-shown) or [tab](components.md#keep-tabs-and-wizard-steps) that is put aside, `OnDeactivated` included | A boundary inside it. Without one, the error goes to `App.OnError`, and it is removed with the next change of page or tab |
| A `RefreshIf` callback | The boundary around the `Routes` or `KeepAlive`. The page or tab is built again |
| A `SetInterval` tick or an `After` callback | The boundary around the component that started the timer |
| A `Scheduler.AfterFlush` action | The boundary around the code that asked for it |
| An effect's cleanup (`OnCleanup` inside an effect) | The boundary around where the effect was created; the next one out when that boundary goes away with the effect |
| An `OnCleanup` callback registered while building | `App.OnError` (the boundary may already be gone) |
| The fallback itself | The next boundary out |
| The initial `app.Mount` with no boundary | `App.OnError` |

A row of a list (`Each`, `@foreach`) that throws while the list changes, with no boundary around the list, is left
out: the other rows show the new list, the error goes to `App.OnError`, and the list tries the row again at its next
change. To show something in the row's place, put an `ErrorBoundary` inside the row. A row that throws as the list is
first shown fails what is being built around the list, as any content does.

DOM changes made before the exception are still applied. For example, an event handler that
updates a signal and then throws still updates the page.

Code that runs outside the framework is not caught. That includes your own `JSImport` callbacks
and timers that do not go through an event handler. See
[Callbacks from JavaScript](js-interop.md#callbacks-from-javascript).

## Handle uncaught errors with App.OnError

`App.OnError` receives every error that no boundary handled. Set it before `app.Mount`:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.AddRouting();
var app = builder.Build();

App.OnError = ex => errorMessage.Value = ex.Message;
app.Mount<AppRoot>("#app");
```

Here `errorMessage` is a `Signal<string?>` that the app shows, for example in a banner.

- `OnError` is a single `Action<Exception>`, not an event. Setting it replaces the previous handler.
- To send errors to a server, add [the app's version](deployment.md#name-your-versions), `AppVersion.Name`: a page can stay
  open for days after a deployment.
- An `OnError` that throws while effects re-run does not cut the update short: the other effects
  still run, the DOM gets the changes, and then the first exception that escaped an effect comes out.
- Without a hook, the first unhandled error is rethrown after the update has been flushed to the
  DOM. The page stays consistent and the error shows up in the browser console.
- An async `@bind:after` (`BindOptions.AfterAsync`) that fails after its handler has returned has
  nothing to rethrow into. Its error is written to the console as one line:
  `Unhandled exception: <type>: <message>`.

## Size

The error routing in the runtime costs about 3 KB raw (under 1 KB Brotli) in the Wasm module.
Using `ErrorBoundary` and showing `Exception.Message` adds more, about 14 KB raw (2 KB Brotli) in
the demo app.
