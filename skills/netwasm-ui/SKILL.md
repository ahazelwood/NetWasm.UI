---
name: netwasm-ui
description: Build browser apps and component libraries with NetWasm.UI, a signal-driven C# UI framework compiled ahead-of-time to WebAssembly with NetWasm. Use when writing or changing .nwui templates, NetWasm.UI components, signals, forms, routing, services or Resource/Suspense code, or when a project references the NwUi or NwUi.Browser packages.
---

# NetWasm.UI

NetWasm.UI is a reflection-free C# UI framework for the browser. It is inspired by Solid and
Svelte, not Blazor. A component builds its DOM **once**, and fine-grained signals patch only the
nodes that changed. There is no virtual DOM and no re-render. Apps are compiled ahead-of-time to
WebAssembly by the NetWasm SDK (`net10.0-netwasm`).

Full documentation: https://netui.dev/llms-full.txt (one file), or the
guides in https://github.com/matengo/NetWasm.UI/tree/main/docs. Read the relevant guide before
using an API this skill does not show.

## Project setup

```shell
dotnet new install NwUi.Templates
dotnet new netwasm-ui -o MyApp          # app: router, a C# component, .nwui pages, CSS
dotnet new netwasm-ui-hosted -o MyApp   # client + ASP.NET Core server + shared library (.NET 11)
                                        # --ssr: server rendering; --server netwasm: wasi:http server
dotnet new netwasm-ui-lib -o MyUi       # headless component library with tests
cd MyApp
dotnet nwui-dev                         # http://localhost:8765, rebuilds and reloads on save
```

- Package IDs start with `NwUi`; namespaces are `NetWasm.UI.*`. An app references
  `NwUi.Browser`, which brings in `NwUi` (core, forms, router and the `.nwui` generator).
- The NetWasm SDK is pinned in `global.json` (`msbuild-sdks`). The project uses
  `<Project Sdk="NetWasm.Sdk">` and `<TargetFramework>net10.0-netwasm</TargetFramework>`.
- Use `dotnet nwui-dev`, not `dotnet run`: only the dev server falls back to `index.html` for
  deep links. There is no hot reload; a rebuild and reload takes about 3 s.
- `System.Text.Json`, `HttpClient` and LINQ are in the box. Do not add `NetWasm.System.*`
  packages.

## The core model

- `Build()` (or a template's markup) runs **exactly once**, untracked. Reading `signal.Value`
  there, or in `OnInit`, is a snapshot that never updates.
- Only code inside a reactive lambda updates: `Text(() => …)`, `Class(() => …)`, `When(…)`,
  `Each(…)`, `@expr` in a template, or an `Effect`.
- Writing a signal re-runs exactly the lambdas that read it. A write of an equal value notifies
  nobody. A list mutated in place is not seen: assign a new list or call `signal.Touch()`.

## `.nwui` templates

`Foo.nwui` becomes `public partial class Foo : Component` in `RootNamespace` plus the folder
path. HTML with Razor-style `@`:

```razor
<section>
    <h2>@Title</h2>
    <p>Count: <strong>@Count</strong> · doubled: @doubled</p>
    <button @onclick="Count++">+1</button>
    <button disabled="@(Count == 0)" @onclick="Reset">Reset</button>
    @if (Count >= 10) {
        <p class="hint">That's a lot of clicks!</p>
    }
    <ul>
        @foreach (var todo in todos) {
            <li @key="todo.Id">@todo.Text</li>
        }
    </ul>
</section>

@prop string Title = "Counter";

@code {
    [Reactive] private partial int Count { get; set; }
    private readonly Signal<IReadOnlyList<Todo>> todos = new(new Todo[0]);
    private Computed<int> doubled = null!;

    partial void OnInit() => doubled = new Computed<int>(() => Count * 2);

    private void Reset() => Count = 0;
}
```

Rules that cause most mistakes:

- Every template, `@if`/`else` branch, `@switch` case and `@foreach` body has **exactly one root
  node**, and `@if`/`@switch`/`@foreach` must sit inside an element.
- Only `@if`/`else if`/`else`, `@switch` (C# `case` labels, no fall-through, `break;` optional)
  and `@foreach` exist. There is no `@for` or `@while`.
- Create `Computed`, `Resource` and effects, and call `Use`/`Provide`/`OnMount`, in
  `partial void OnInit()`, not in field initializers.
- An uppercase tag is a component: `<Badge Label="hi" Count="@n" />`. Literal attribute values
  are strings; pass other types as code: `Step="@(2)"`.
- PascalCase names on a component tag set properties. Lowercase or dashed names (`class`,
  `aria-*`) and `@on…` handlers go to the component's `Attributes`; the component applies them
  with `@attributes="Attributes"`.
- Plain component properties are read once. Use `@prop Type Name = default;` (a `Prop<T>`) for
  values that follow the parent's signals, or a `Signal<T>` property for two-way state
  (`<Dialog @bind-Open="isOpen" />`).
- Child content: `public Slot? ChildContent { get; set; }` and `@render(ChildContent)`. Named
  slots: `<template slot="Header">…</template>`. Slots with a value: a `Slot<T>` property,
  `<template slot="Row" context="item">…</template>` and `@render(Row, item)`.
- Generic components: declare type parameters with `@typeparam TItem`. A tag infers them from its
  attributes (`<ItemSelect Items="@fruits" @bind-Selected="picked">` is an `ItemSelect<Fruit>`). Give
  them explicitly (`TItem="Fruit"`) when no attribute fixes them (for example, only lambdas, `@null` or
  `@new(…)`), to use `@ref` on the tag, or when the attribute's property type isn't one a template
  can name (for example `Model<T>`, or your own generic types such as `Fruit<TItem>`, on a `.nwui`
  component), or when a type parameter's constraint names your own type
  (`@typeparam TItem where TItem : IEntity`). See Type inference in `docs/templates.md`.
- `@foreach` needs `@key` on its root when items have an identity. Replacing an item with a new
  object under the same key rebuilds rows that contain components or `@bind`; keep the same
  object to keep the row.
- `@on…` takes a handler (`Save`, `e => OnKey(e)`) or code to run on each event: `Remove(item.Id)`,
  `Count++`, `await SaveAsync(); Close()`. Write the lambda when the code needs the event. A call that
  returns an `Action` is called at build, for its handler; end it with `;` to run it per event.
- Other directives: `@using`, `@namespace`, `@inject IApi Api`, `@ref="field"`,
  `@onclick:preventDefault`, `@onkeydown:preventKeys="ArrowUp ArrowDown"` (prevent only those keys;
  `ListenerFlags.PreventDefaultKeys` in C#), `@* comment *@`, `@@` for a literal `@`. DOM event names match in any
  case (`@onClick` listens for `click`); other names are custom events, kept as written.
- An uppercase tag is a component, never a void element: write `<input>`, `<br>`, `<img>` in
  lower case.
- Generator errors are `NWUI001` (syntax), `NWUI002` (structure, such as several root nodes) and
  `NWUI003` (unsupported). C# errors point at the `.nwui` line. `NWUI005` next to `CS0246` at a
  capitalized tag means no component of that name exists: write the element in lower case or use
  the component it suggests. The warning `NWUI007` at `<stepper>` means the component `<Stepper>`.

## Components in C#

Templates compile to these calls; use C# when it is clearer.

```csharp
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

public sealed class CounterView : Component
{
    private readonly Signal<int> count = new(0);

    protected override Node Build()
    {
        var doubled = new Computed<int>(() => count.Value * 2);
        return Section(
            H2("Counter"),
            P("Count: ", Strong(Text(count)), " · doubled: ", Text(doubled)),
            Button(OnClick(() => count.Value++), "+1"),
            Button(Disabled(() => count.Value == 0), OnClick(() => count.Value = 0), "Reset"),
            When(() => count.Value >= 10, () => P("That's a lot of clicks!")));
    }
}
```

- Elements take `params Content[]`: attributes, listeners, text and children mix in any order.
  Unlisted elements: `El("article", …)`; SVG: `SvgEl("circle", …)`.
- Keyed lists: `Ul(Each(items, item => item.Id, item => Li(item.Text)))`.
- `Value(() => …)` and `Checked(() => …)` set DOM properties, not attributes.
- Lifecycle: `OnMount(() => …)` after the DOM is applied, `OnCleanup(() => …)` on teardown,
  `SetInterval(tick, ms)` stops by itself, `After(ms, action)` runs once (dispose to cancel).
  `e.PointerType` is `"mouse"`, `"pen"` or `"touch"` on `pointer…` events.

## State

- `Signal<T>`: `.Value` (tracked), `.Peek()` (untracked), `.Update(f)`, `.Touch()`.
- `[Reactive] public partial int Count { get; set; }` in any `partial` class or `@code` block;
  it also generates `CountSignal`. Initial values must be constants (`[Reactive("Ada")]`); use a
  `Signal<T>` field for lists and objects.
- `Computed<T>` caches derived values; `Effect` is only for side effects.
- `Selector<T>` for "is this row selected?" across many rows.
- `Scheduler.Batch(() => …)` around several writes outside event handlers (timers, JS callbacks).
- Shared state: a store class with signals, provided with `Provide(Context, value)` and read with
  `Use(Context)` while building, or registered as a service (below).
- `EventChannel<T>` for things that happen (toasts, messages), not for state.

## Services

```csharp
// Program.cs: the builder, like ASP.NET Core. One instance per app, disposed by app.Stop().
var builder = NetWasmApp.CreateBuilder();
builder.Services
    .Add(new HttpClient { BaseAddress = new Uri(origin) })
    .AddSingleton<IWeatherApi, WeatherApi>();   // constructor-injected by a source generator
builder.AddRouting();                           // only if the app has routes
var app = builder.Build();
app.Mount<App>("#app");
```

Use the builder in new code. Web Workers (NwUi.Workers) register on it too:
`builder.Services.AddWorker<T>()` or `AddWorkerPool<T>()`. A worker contract sends your classes and
records without a `JsonContext`; only a type that contains itself and some framework types need one.
`BrowserApp.Start(root, services)` is
the older form; it still works. Per-subtree services: `Provide(new Services().AddLazy<T>())`.

Resolve with `Inject<T>()` while building, `@inject IWeatherApi Api` in a template, or a
component constructor parameter. There is no reflection-based container.

## Async data

```csharp
users = Resource.Create(ct => api.GetUsersAsync(ct));
// Reloads when the source changes; a null source loads nothing:
details = Resource.Create(() => selected.Value == 0 ? (int?)null : selected.Value,
                          (id, ct) => api.GetDetailsAsync(id, ct));
```

Read `State`, `Value` (throws on error), `Latest`, `Loading`, `Error`. Wrap content in
`<Suspense>` with a `<template slot="Fallback">`, and that in an `<ErrorBoundary>`. Create the
resource inside the suspended content. Use a source-generated `JsonSerializerContext` for JSON.

## Forms

```razor
<form novalidate @onsubmit="form.Submit(SaveAsync)">
    <label for="@email.Id">E-mail</label>
    <input @bind="email" type="email" />
    @render(FieldError(email))
    <button type="submit" disabled="@form.Submitting">Save</button>
</form>

@code {
    private readonly Form form = new();
    private Field<string> email = null!;
    partial void OnInit() => email = form.Field("", Validators.Required(), Validators.Email());
    private Task SaveAsync() => Task.CompletedTask;
}
```

`@bind` covers `Field<string>`, `Field<bool>`, `Signal<string>` and `Signal<bool>`, and radio
buttons bound to a `Signal<string>` (each `<input type="radio">` needs its `value`). For other
controls, bind the value yourself and add `@attributes="FieldAttributes(field)"`.

## Routing

```csharp
Routes(
    NotFound,
    Route("/", Home),
    Route("/todos/{id}", p => new TodoPage(p.GetInt("id")).Render()),
    Route("/settings/*", () => SettingsLayout()))   // nested Routes inside are relative
```

Links: `<Link href="/x">`, `<NavLink href="/x" activeClass="on">`; code:
`Router.Current!.Navigate("/x")`. Pages are disposed on navigation; keep state in a store, or keep the
page (below). The server needs an SPA fallback to `index.html`; there is no hash routing.

Routes that depend on state: pass a function, and create each `Route` once, outside it. The function goes
first, the not-found function second.

```csharp
Routes(() => user.Value.IsAdmin ? [home, admin] : [home], NotFound)
```

Kept pages: `Route("/inbox", Inbox).KeepAlive()` puts the page aside with its state, elements and scroll
position. Its effects wait until it is shown again; `.RunWhileHidden()` lets them run. In the page,
`OnActivated(returning => …)` runs each time it is shown and stops what it started when the page is put
aside. `RefreshIf(() => stale)` builds it again on return. Call `Router.Current!.RemoveKeptPages()` when a
user signs out. See `docs/routing.md`.

Tabs and wizard steps that keep their state: `KeepAlive(() => tab.Value, name => TabPage(name), max: 5)`, or
`<KeepAlive key="@tab.Value" context="name" max="5">…</KeepAlive>` with one root node inside. The same callbacks
work in them.

Lazy routes and views (with `<NetWasmCodeSplitting>true</NetWasmCodeSplitting>`): a page or view whose code is a
piece, fetched when first shown.

```csharp
Route("/reports", LazyPage("reports", p => new ReportsPage().Render()).Fallback(Spinner))
Div(Lazy("help", () => new HelpPanel().Render()).Fallback(Spinner))   // a region, like Suspense: inside an element
NavLink("/reports", "active", PreloadLazyOn("reports"), "Reports")    // preload on hover and focus
```

In templates: `<Lazy piece="help">…<template slot="Fallback">…</template></Lazy>`. The piece name must be a string
constant (lowercase letters, digits, hyphens) and the body a lambda written at the call; put the fallback in
`.Fallback(…)`, never as an argument. Otherwise the build warns `NW1022` and the code stays in the main module. A
`Lazy(…)` in a nested lambda whose body uses only the outer lambda's variables doesn't split and doesn't warn: copy
them into a local first. A failed load goes to the nearest `ErrorBoundary`; `Reset()` retries.

Deployments: `<NetWasmUIVersionedFiles>true</NetWasmUIVersionedFiles>` for Release publishes into `v/<version>/`, so
users never run old cached files. `<VersionNotice />` in the root component tells an open page about a new version; its content
replaces the message (a button there calls `AppVersion.Reload`), and `AppVersion.Watch()` with `UpdateAvailable` does it by hand; retry a failed piece with `OnClick(() => AppVersion.ReloadOr(error.Reset))`. An
image in a template is `src="~/images/logo.svg"` (in C#, `Asset("images/logo.svg")`), and `<NetWasmUIVersionedFile Include="images" />`
versions it. See `docs/deployment.md`.

## NetWasm constraints

- **No reflection.** Libraries that use it throw `PlatformNotSupportedException`. Use
  source-generated JSON, and packages with `net8.0`–`net10.0` or .NET Standard assets.
- **Keep the Wasm small**: avoid `ToLowerInvariant`, `char.IsWhiteSpace`,
  `StringComparison.OrdinalIgnoreCase`, `Regex` and interpolating non-string values where you can;
  they pull in large tables. Prefer ASCII loops.
- JS interop: `[JSImport]` methods are `static extern`; a JS Promise maps to `Task`/`Task<T>`.
  See `docs/js-interop.md`.
- One app per Wasm module; several apps on a page need separate modules (`docs/embedding.md`).

## When something does not update

1. Is the read inside a lambda or `@expr`? A read in `Build`/`OnInit` is a snapshot.
2. Is it a plain property instead of `@prop`/`Prop<T>` or a `Signal<T>`?
3. Was a list mutated in place without `Touch()`?
4. Was `Use(context)` called inside a reactive lambda instead of while building?
