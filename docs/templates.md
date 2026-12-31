# Templates (`.nwui`)

A `.nwui` file is a component written as HTML with Razor-style `@` expressions:

```razor
@* CounterView.nwui → public partial class CounterView : Component *@
<section>
    <h2>Counter</h2>
    <p>Count: <strong>@count</strong> &middot; doubled: @doubled</p>
    <button @onclick="count.Value++">+1</button>
    <button disabled="@(count.Value == 0)" @onclick="count.Value = 0">Reset</button>
    @if (count.Value >= 10) {
        <p class="hint">That's a lot of clicks!</p>
    }
</section>

@code {
    private readonly Signal<int> count = new(0);
    private Computed<int> doubled = null!;

    partial void OnInit() => doubled = new Computed<int>(() => count.Value * 2);
}
```

`@count` shows the signal's value and updates when it changes. `@onclick` runs C# on a click.
`@if` shows the hint while the condition is true. Everything in `@code` becomes members of the
class.

At build time, a Roslyn source generator turns each file into a `partial class` that calls the
[C# API](components.md). There is no template engine at runtime and no reflection. The static HTML
of each element subtree becomes a [static template](components.md#static-templates-fast-rows) that
the browser parses once and clones. Only bindings, handlers, `@expr` text, components and blocks
are set per instance.

## Add a template to your project

Add a `Foo.nwui` file. It becomes `public partial class Foo : Component`. There is nothing to set
up: the `NwUi` package contains the generator and feeds it every `*.nwui` file in the project. The
dev server watches `.nwui` files like `.cs` files.

The class goes in `RootNamespace` plus the folder path, or in the namespace you give with
`@namespace X.Y`. For example, `Pages/Home.nwui` in `MyApp` becomes `MyApp.Pages.Home`. Add
`using MyApp.Pages;` where you use it from another namespace.

Every generated file has these usings, plus your own `@using` lines:

```csharp
using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;
```

To turn the generator off, set `<NetWasmUIEnableTemplates>false</NetWasmUIEnableTemplates>` in
the project file.

## Syntax reference

Each row shows template syntax and the C# it compiles to.

### Text and attributes

| Syntax | Becomes |
|---|---|
| `@name`, `@a.b(c)[0]`, `@(x + 1)` | reactive text `Text(() => expr)`; a `Signal`/`Computed` prints (and tracks) its value. A `Node`, component or other content prints its type name here; insert it with `@render(expr)` |
| `class="a @b"`, `title="@x"` | static `Attr`, or reactive `Attr(name, () => …)` when it contains `@`; a `bool` value is written `"true"`/`"false"` (for `aria-*` and `data-*`) |
| `src="~/images/logo.svg"` | the address from the app's root, `Attr("src", Asset("~/images/logo.svg"))`; also in `srcset`, `poster` and a few others. See [Images and other files in templates](deployment.md#images-and-other-files-in-templates) |
| `disabled="@cond"` (also `checked`, `hidden`, `readonly`, `required`, `selected`, `multiple`, `autofocus`, `open`, `inert`, `novalidate`, `formnovalidate`, `default`, `playsinline`, `nomodule`) | toggled attribute / `checked` property |
| `value="…"` | the `value` property (`Value(...)`) |
| `@* … *@`, `<!-- … -->`, `@@`, `&amp; &times; &minus; &#65;` | comments, a literal `@`, decoded entities (common named ones plus numeric; an unknown `&name;` is an error, and so is a number that is no character, such as `&#0;`; `&#128;` to `&#159;` are the Windows-1252 characters browsers show) |

### Events and binding

| Syntax | Becomes |
|---|---|
| `@onclick="() => …"`, `@onsubmit="Save"` | `On("click", handler)`; the handler is an `Action` or `Action<DomEvent>`. A standard DOM event matches in any case: `@onClick` and `@onclick` both listen for `click`. Any other name is a custom event, kept as written (`@onMyEvent` listens for `MyEvent`) |
| `@onclick="Flip(post)"`, `@onclick="count.Value++"`, `@onclick="Save(); Close()"` | code to run on each event, as in `() => Flip(post)`. See [Code as a handler](#code-as-a-handler) |
| `@onclick:preventDefault`, `@onclick:stopPropagation`, `@onsubmit:preventDefault="false"` | listener flags (`submit` prevents default unless turned off) |
| `@onkeydown:preventKeys="ArrowUp ArrowDown Home End"` | `ListenerFlags.PreventDefaultKeys` with that key list: only those keys have their default action prevented (see [Prevent the default for some keys](components.md#prevent-the-default-for-some-keys)). Modifiers other than `Ctrl`, `Alt`, `Shift` and `Meta` in a key are an error, and so is `:preventKeys` with `:passive` |
| `@onkeydown:keys="Enter Space"` | the handler runs for these keys only (`keydown`, `keyup` and `keypress`), written as for `:preventKeys`; a name no key has is an error. It doesn't run while an input method composes text. `:preventDefault` then applies to these keys only; `:stopPropagation` still applies to every key. See [Keys and shortcuts](components.md#keys-and-shortcuts) |
| `@onfocus:capture`, `@onwheel:passive` | `ListenerFlags.Capture` / `Passive`: the listener goes on the element itself instead of being delegated |
| `@bind="signal"` | `Spread(Bind(signal))` for `Signal<string>` / `Signal<bool>`, and for `Field<string>` / `Field<bool>` (with `id`, touched and ARIA state; see [Forms](forms.md)). A [`[Reactive]`](reactivity.md#reactive-properties) property is bound by its own name: `@bind="Draft"`, `@bind="item.Done"` |
| `<input type="radio" name="size" value="M" @bind="size" />` | `Spread(BindRadio(size, () => "M"))` for a `Signal<string>`: checked while `size` equals the button's `value`, and selecting it sets `size` to that value. The `value` attribute is required |
| `@ref="field"` | assigns the `Element` (or component) to a generated field |

### Control flow

| Syntax | Becomes |
|---|---|
| `@if (c) { … } else if (c2) { … } else { … }` | `When(...)`; a chain shares one memoized selector |
| `@switch (x) { case 1: <p>…</p> case 2 or 3: <p>…</p> default: <p>…</p> }` | the same selector as an `@if` chain, with C# `case` labels; see [`@switch`](#switch) |
| `@foreach (var x in items) { <li @key="x.Id">…</li> }` | a keyed list (see [Rows of an `@foreach`](#rows-of-an-foreach)); `items` may be a list expression or an `IReadOnlySignal<IReadOnlyList<T>>`; without `@key` the item itself is the key |
| `@foreach (var (key, value) in pairs) { … }` | the same, taking each item apart (tuples, records, anything with `Deconstruct`) |
| `@if (c) animate-exit { … }`, `@foreach (…) animate-exit { … }`, `@switch (…) animate-exit { … }` | `.AnimateExit()`: removed content keeps `data-state="closed"` until its CSS animation ends; see [Exit animations](components.md#exit-animations) |

### Components and slots

| Syntax | Becomes |
|---|---|
| `<Badge Label="hi" Count="@n" />` | `new Badge { Label = "hi", Count = n }`. An uppercase tag is a component. Constructor parameters are filled with `Inject<T>()`, see [constructor injection](services.md#constructor-injection). A component is never a void element, so `<Input>` or `<Br>` needs `/>` or a closing tag; write the HTML element in lower case. Tag names are case-sensitive, so `<p>` is closed by `</p>`, not `</P>` |
| `<Button Variant="ghost" class="w-4" aria-label="Save" @onclick="Save" />` | lowercase or dashed names and `@on…` handlers on a component tag go to `Attributes`; see [Attribute splatting](#attribute-splatting) |
| `@attributes="expr"` | applies a `Content[]` (such as a component's `Attributes`) to the element, or passes it on to the component |
| `<Card>…</Card>` | `new Card { ChildContent = new Slot(() => …) }`; place it inside `Card` with `@render(ChildContent)` |
| `<Card><template slot="Header">…</template>…</Card>` | a named slot: `Header = new Slot(() => …)`; the rest still goes to `ChildContent` |
| `<template slot="Row" context="item">…</template>` | a slot with a parameter: `Row = new(item => …)` for a `Slot<T>` property |
| `@render(expr)` | any `Content` (node, component, fragment) inserted as-is |
| `@render(Row, item)` | a `Slot<T>` rendered with an argument (`Row.With(item)`); an unset slot renders nothing. See [Generic components](#generic-components-and-slots-with-parameters) |
| `@render(Header) { <h3>Untitled</h3> }`, `@render(Row, item) { … }` | the slot, or the block whenever the slot renders nothing (not passed, or passed but empty). See [Fallback content](#fallback-content) |
| `<ItemSelect TItem="Fruit" …>`, `<ItemSelect Items="@fruits" …>` | `new ItemSelect<Fruit> { … }`: give each type argument as an attribute, or none to infer them from the other attributes; see [Type inference](#type-inference) |
| `<Dialog @bind-Open="isOpen" />` | `Open = isOpen`: shares the parent's `Signal<T>` with a `Signal<T>` property, so both sides read and write it. A `[Reactive]` property gives the signal behind it. The name matches the property in any case (`@bind-open` sets `Open`) on components of your project and of libraries it references; on any other, it's kept as written |
| `<DynamicComponent Component="@(editing ? Editor : Viewer)" class="pane" />` | `DynamicComponent(() => …, Class("pane"))`: shows the component a `Func<Component>` returns, and a new one when the factory changes; see [Dynamic components](#dynamic-components) |
| `<Link href="/x">…</Link>`, `<NavLink href="/x" activeClass="on">…</NavLink>` | `Html.Link` / `Html.NavLink` |
| `<ErrorBoundary>…<template slot="Fallback" context="error">…</template></ErrorBoundary>` | `Html.ErrorBoundary(() => …, (BoundaryError error) => …)`; see [Error handling](error-handling.md) |
| `<Suspense>…<template slot="Fallback">…</template></Suspense>` | `Html.Suspense(() => …, () => …)`; the content must have exactly one root node, and the `<Suspense>` cannot be the only content of a template or block. See [Async data](async.md) |
| `<Lazy piece="help">…<template slot="Fallback">…</template></Lazy>` | `Html.Lazy("help", () => …).Fallback(() => …)`: with code splitting, the content's code goes into the piece `help`, fetched the first time it's shown. `piece` must be a constant name, the content must have exactly one root node, the `Fallback` slot is optional, and the `<Lazy>` cannot be the only content of a template or block. A component of your own named `Lazy` still wins. See [Lazy routes and views](code-splitting.md) |
| `<KeepAlive key="@tab" context="name" max="5">…</KeepAlive>` | `Html.KeepAlive(() => tab, name => …, 5)`: keeps the content of each key; see [Keep tabs and wizard steps](components.md#keep-tabs-and-wizard-steps). A component of yours named `KeepAlive` is used when the tag has no `key` |

### Code and declarations

| Syntax | Becomes |
|---|---|
| `@code { … }`, `@using X`, `@namespace X` | class members, usings, namespace |
| `@prop int Level = 1;` | a reactive prop: `public Prop<int> Level { get; set; } = 1;` |
| `@prop required string Title;` | a reactive prop the parent must set: `public required Prop<string> Title { get; set; }`; see [Required props](#required-props) |
| `@event Action<Item> Choose;` | an event: `public Action<Item>? OnChoose { get; set; }`, which a parent sets with `@onchoose="…"`; see [Declared events](#declared-events) |
| `@inject IWeatherApi Weather` | a field set from `Inject<IWeatherApi>()` before `OnInit`; see [Services and DI](services.md) |
| `@typeparam TItem where TItem : notnull` | makes the template's class generic (`ItemSelect<TItem>`); repeat for more type parameters |

## Template rules

**Code.**

- `Build()` calls `partial void OnInit()` first, inside the component's scope. Implement it in
  `@code` to call `Use`, `Provide` or `OnMount`, or to create `Computed`s.
- State can be a `Signal<T>` field, or a `[Reactive] private partial int Count { get; set; }`
  property that you read as `@Count` and write as `Count++`. See
  [Reactive properties](reactivity.md#reactive-properties).

**Structure.**

- Each template, `@if`/`else` block, `@switch` case and `@foreach` body must have exactly one root
  node.
- `@if`, `@switch` and `@foreach` must sit inside an element.
- An empty `@if`/`else` block (`@if (busy) { } else { <b>ready</b> }`) or `@foreach` body renders
  nothing.

**Whitespace.**

- Whitespace follows JSX: text on one line is kept, multi-line text is trimmed per line and joined
  with single spaces, and whitespace-only lines disappear.
- Spaces right inside a block's braces aren't content, so `@if (open) { <span>Open</span> }` and
  `@render(Header) { <h3>Untitled</h3> }` work on one line.

**SVG.**

- Markup inside an `<svg>` is SVG, `@if` and `@foreach` blocks included. A `<foreignObject>`
  holds HTML again.
- A component's template is parsed on its own, as HTML. So a component meant to be rendered
  inside an `<svg>` needs an `<svg>` root (nested `<svg>` elements are valid SVG).

### Pass numbers, booleans and enums

Literal attribute values are strings. Pass other types as code: `Step="@(2)"`, `Max="@max"`.

To write them as plain literals, as in Blazor, turn on model binding:

```xml
<PropertyGroup>
  <NetWasmUIModelBinding>true</NetWasmUIModelBinding>
</PropertyGroup>
```

Then a literal value on a component property takes the property's type: `Step="2"`,
`Disabled="true"`, `Placement="Bottom"` (an enum member; `"Bold, Italic"` for flags).

- This works for components written in C# and as `.nwui` templates (their `@prop`s and the public
  properties of their `@code`).
- Numbers are read in the invariant culture, with a `.` for decimals.
- A value that doesn't convert is a build error on the template line.
- A property of any other type (a string, a `char`, a class) gets the text.
- Build cost: the build can't tell an enum member from a string before it knows the property's
  type. So a template that gives a component a value that could be typed (a number, `true` or
  `false`, or any single word, `Title="Hello"` included) is compiled with the C# compilation, like
  a template with `@bind`. Such a template compiles again on every C# edit. With the property on,
  nearly every template that uses components does.

## Rows of an `@foreach`

A list keeps one row per key. Adding, removing and reordering items moves the existing rows; only
new keys get new rows. A row is one template clone and one object, however many bindings and
handlers it has, so long lists stay cheap.

### A row follows its key's item

When the list is replaced by new objects with the same keys (immutable records, a refetch), every
row shows its key's new object, in all of its content:

- A row that is only `@expr` text, bound attributes and `@on…` handlers for
  [delegated events](architecture.md#event-delegation) keeps its DOM and takes the new object.
  Only the values that differ are written.
- A row with anything else (a component, an `@if` or `@foreach` block, `@bind`, `@ref`,
  `@attributes`, a handler for another event) is built again for the new object, in the same
  place. What lived in the old row starts over: a component's state, a typed-in value, focus.

Keep the same object to keep the row. An item counts as different when it is another object, or,
for a value type or a `string`, when it is not equal to the old value. So a list that puts back an
equal string (a constant, a string built again, string keys fetched again) keeps its rows.

Other classes, records included, are compared by reference, even when they override `Equals`. An
`Equals` that compares by an Id, or a record with a mutable member, could call a newer object with
changed data equal, and the row would go on showing the old one.

Without `@key` the items are their own keys, so a row whose key stays already has an equal item
and is kept. A `@foreach` whose body is not compiled to rows, and `Each` in C#, follow the same
rule: the row is built again.

### A row that moves keeps its DOM and focus

Reordering the list moves the row's nodes rather than rebuilding them. A focused tab, button or
input in the row stays focused, with its caret, its selection and an IME composition in progress,
and no blur or focus event fires.

Where the browser has `Element.moveBefore`, the row itself moves, which also keeps running CSS
animations and iframes. Elsewhere, the row that holds focus stays put and the rows between it and
its new place move around it.

### A row's bindings run together

The `@expr` text and bound attributes of a row's own elements are one effect per row. When
something one of them reads changes, all of them are evaluated again, and only the values that
differ are written to the DOM. Keep expensive work in a `Computed`, not in a row's expression.

### A row's handlers cost nothing per row

`@onclick` and the other [delegated events](architecture.md#event-delegation) on a row's elements
are registered once for the whole list. A handler can still use the loop variable:
`@onclick="Remove(item.Id)"` or `@onclick="() => Remove(item.Id)"`.

## Pass reactive props

A reactive prop follows the parent's signals. Declare it with `@prop Type Name [= default];`:

```razor
@* Stepper.nwui: Value is a Signal the parent owns (two-way); the rest are reactive props. *@
<div class="stepper">
    <span class="stepper-label">@Label</span>
    <button disabled="@(Value.Value <= Min)" @onclick="Add(-Step)">&minus;</button>
    <output>@Value</output>
    <button disabled="@(Value.Value >= Max)" @onclick="Add(Step)">+</button>
</div>

@prop string Label = "";
@prop int Step = 1;
@prop int Min = 0;
@prop int Max = 10;

@code {
    public Signal<int> Value { get; set; } = new(0);

    private void Add(int delta)
    {
        var next = Value.Value + delta;
        Value.Value = next < Min ? Min : next > Max ? Max : next;
    }
}
```

```razor
<Stepper Label="Guests (max @max)" Value="@guests" Max="@max" Step="@(2)" />
```

The parent's `Max="@max"` or `Label="Guests (max @max)"` is passed as a getter
(`Max = new(() => max)`), so the stepper updates when `max` changes.

- `@prop` declares a `Prop<T>` property. Any `Prop<T>` property works the same, also in
  hand-written C# components, inherited from a base class, and in components from a referenced
  project or package.
- If two referenced libraries have a component of the same name, and a property is a `Prop<T>` in only
  one of them, a tag passes that property's value once. Use the component's full name
  (`<Kit.Stepper Max="@max" />`), or an alias of it (`@using Stepper = Kit.Stepper`).
- An expression passed to a `Prop<T>` runs each time the component reads the property. Create an
  object once, outside the tag, instead of in it: `Store="@store"`, not `Store="@(new Store())"`.
- Read a prop with `@Label`, in `@if (Max > 3)`, in `disabled="@(…)"` or as `Max.Value` inside a
  `Func`. Those reads are tracked.
- Reading `Max.Value` in `OnInit` or other `@code` gives a snapshot, because `Build` is untracked.
- From C#: `new Stepper { Max = maxSignal }`, `Max = new(() => …)` or `Max = 5`.
- A plain property (`public int Count { get; set; }`) is not reactive: it is evaluated once, when
  the parent builds.
- For two-way state, use a `Signal<T>` property, as `Value` does above.

## Attribute splatting

A component tag can take HTML attributes and `@on…` handlers without a property for each. They
are collected into the component's `Attributes`, and the component puts them on an element with
`@attributes`. This is how a `Button` component can accept `class`, `aria-label`, `disabled` or
`@onclick`.

```html
@* AppButton.nwui *@
<button class="btn btn-@Variant" type="button" @attributes="Attributes">@render(ChildContent)</button>

@code {
    public string Variant { get; set; } = "default";
    public Slot? ChildContent { get; set; }
}
```

```html
<AppButton Variant="primary" class="wide" aria-label="Save" type="submit"
           disabled="@(name.Value.Length == 0)" @onclick="Save">Save</AppButton>
@* → <button class="btn btn-primary wide" type="submit" aria-label="Save" disabled>Save</button> *@
```

Try it in the [live example](https://netui.dev/examples/splatting/). Its source is in
`site/Site.App/Demos` (`SplatDemo.nwui`, `AppButton.nwui`, `IconButton.nwui`, `TextField.nwui`).

### Which names go where

On a component tag:

| Written on the tag | Goes to |
|---|---|
| PascalCase name: `Variant="ghost"`, `Max="@(20)"` | the property of that name |
| name that starts lowercase or contains `-`: `class`, `id`, `title`, `type`, `disabled`, `aria-*`, `data-*` | `Attributes` |
| `@onclick`, `@onkeydown:preventDefault`, any `@on…` with its modifiers | `Attributes` |
| `@attributes="expr"` | `Attributes` (the set is added in place, see [Forwarding](#forwarding)) |

- Everything in `Attributes` keeps source order.
- `Attributes` is a `Content[]`, and is empty when the tag has none.
- `@ref` works on a component tag, and so does `@key` when the tag is the root of an `@foreach`
  body. `@bind` does not: for two-way binding, give the component a `Signal<T>` property (as
  `Stepper` does above).

### How the attributes are applied

- **Order decides.** Attributes are applied in source order and a later one wins: `type="submit"`
  on the tag replaces the template's `type="button"`. A static attribute written *after*
  `@attributes` on the element wins over the splat.
- **`class` and `style` are joined**, not replaced: the element's own value, then each one from
  the set.
- **Bound values stay reactive.** `class="@(on ? "active" : null)"`, `disabled="@(…)"` and
  `aria-pressed="@(…)"` update the element when their signals change; `null` removes the
  attribute.
- A component that never writes `@attributes` ignores the set.

### Events on components

`@on…` handlers on a component tag become listeners on the element that applies `Attributes`. The
handler is an `Action` or an `Action<DomEvent>`, as on an element, and the modifiers work the
same:

```html
<TextField Value="@draft" placeholder="Add a tag" @onkeydown="OnKey" />
<AppButton @onclick="Clear">Clear all</AppButton>

@code {
    private void OnKey(DomEvent e)
    {
        if (e.Is(Keys.Escape)) draft.Value = "";
    }
}
```

Handlers add up: if the component's template also has `@onclick` on that element, both run.

The event is a DOM event. For a value the component computes (a selected item, a validated date),
declare an event instead (below).

### Code as a handler

The value of an `@on…` attribute is a handler (a method name, a lambda, any expression that gives
one) or code to run. Code is what C# allows as a statement: a call, an assignment, `++` and `--`,
`await`, `throw`, or several statements. It runs on each event, exactly as the body of a lambda
would:

```razor
<button @onclick="Flip(post)">Flip</button>
<button @onclick="count.Value++">+1</button>
<button @onclick="await SaveAsync(post); saved.Value = true">Save</button>
<button @onclick="if (dirty.Value) { Save(); } Close()">Done</button>
<ColorPicker @onpick="Log(post)" />
```

- Arguments are read when the event fires, not when the element is built. In a `@foreach` row the
  code can use the loop variable, and is still registered once for the whole list.
- **`e` is the event:** `@onkeydown="OnKey(e, post)"` is `e => OnKey(e, post)`. On a
  [declared event](#declared-events) it is the event's value, so `@onpick="Log(e)"` gets the string of an
  `Action<string>`; code that leaves it out, `@onpick="Log(post)"`, runs too. An event with two values needs
  the lambda. For a `Func<…>` event, what the call returns is the result.
- **When the name `e` is already taken**, it keeps its meaning, in the whole template: a loop variable, a variable of an `@if` condition, a slot's
  `context`, an `@ref`, a member or type in `@code` or the code-behind class, a parameter of its primary
  constructor, or a name from `using static`. Name the event in a lambda then:
  `@onkeydown="key => OnKey(key, post)"`.
- **A call that returns a handler is a handler.** `@onclick="MakeHandler(post)"`, where the method
  returns an `Action` or `Action<DomEvent>`, calls it when the element is built and runs the
  result on each event. In a `@foreach` row it is called again for each event, so it must not keep
  state between them. The same goes for an assignment to a delegate, `@onclick="saved = Make()"`,
  unless it assigns `null`. End the value with `;` to run it on each event and drop what it
  returns: `@onclick="Subscribe(post);"`. A delegate that doesn't fit the event is a build error, and
  so is a handler made from the event, `MakeHandler(e.Key)`: it would exist only after the event.
- `SaveAsync()` without `await` starts the task and does not look at it again, so a failure after
  its first `await` is lost, as with `() => SaveAsync()`. With `await`, it is thrown as from any
  `async void` method.
- **A component's `On…` property takes code too**, after the `@` that makes a property's value C#:
  `<CommandItem OnSelect="@Go(station)" />`, or `OnSelect="@(Close(); Go(station))"` for more than one
  statement. This also works for components of libraries, and for names that are DOM events, such as
  `OnSelect`. The property must be an `Action` or `Func` that can be read. Any other property, such as
  `KeyOf`, gets the value of the expression. When two components of your project share a name and only one
  has such a property, use the full name in the tag (`<Shop.Picker OnSelect="@Go(item)" />`) or a lambda.
- `@bind:after="Save(item)"` takes code in the same way.
- Not code: `busy ? A() : B()` (use `if`), and `new Window()` without a `;`.
- These need the lambda:
  - an event property without a public `get`, and an `init`-only event on an
    [inferred generic tag](#type-inference)
  - a declared event with more arguments than `Action<T1, T2, T3>` or `Func<T1, T2, TResult>` has
  - an `await` on a declared event that returns a `ValueTask<T>`
  - a call that returns `dynamic`

`@` is what makes it C#. `onclick="…"` without it is the browser's own attribute and its value is
JavaScript; see [Security](security.md).

### Declared events

`@event Type Name;` declares an event the component raises: a property `OnName` of that delegate
type. A parent's `@onname="…"` (any case) then sets the property instead of listening for a DOM
event:

```razor
@* ColorPicker.nwui *@
@using System
@event Action<string> Pick;
<div class="swatches">
    @foreach (var color in Colors) {
        <button style="background: @color" @onclick="() => OnPick?.Invoke(color)"></button>
    }
</div>
```

```razor
<ColorPicker @onpick="c => accent.Value = c" class="compact" />
@* the same as OnPick="@(c => accent.Value = c)"; class still goes to Attributes *@
```

- The handler must match the delegate type: `@onpick="c => …"` for an `Action<string>`. Code that
  doesn't need the value can leave it out: `@onpick="Close()"` (see
  [Code as a handler](#code-as-a-handler)).
- `Action` needs `@using System` in a project without implicit usings.
- A public `On…` property counts as a declared event too, so `@onopenchange="…"` sets
  `OnOpenChange`. Its type must be `Action`, `Action<…>` or `Func<…>`, and the parent must be able
  to set it (a `set` or `init` that is public, `internal` or `protected internal`). That holds for
  C# components (including properties inherited from a base class in the same project) and for
  properties in a template's `@code` block.
- A name that is a DOM event in any case is never a component event. `@onclick` on a component tag
  stays a DOM listener (modifiers, a `DomEvent` argument, handlers that add up), even when the
  component has an `OnClick` property. `@event Action Click;` is an error; pick another name.
- Modifiers such as `:preventDefault` are for DOM events; on a declared event they're an error.

**Warning `NWUI004`.** `@onfoo` on a component of this project gets this warning when the
component declares no event `foo` and `foo` is not a DOM event either: the handler would wait for
a DOM event that never fires.

- A name that can't be a C# name, such as `@onsl-change`, is taken as a custom DOM event and isn't
  warned about.
- Components from other assemblies aren't checked, and their `@on…` handlers stay DOM listeners.
- To make it fail the build, add `<WarningsAsErrors>$(WarningsAsErrors);NWUI004</WarningsAsErrors>`
  to the project (or `<NoWarn>` to silence it).

### Forwarding

`@attributes` also works on a component tag, so a wrapper can add its own attributes and pass the
caller's on:

```html
@* IconButton.nwui *@
<AppButton Variant="ghost" class="btn-icon" @attributes="Attributes">@render(ChildContent)</AppButton>
```

```html
<IconButton aria-label="Remove" data-tag="@tag" @onclick="Remove(tag)">&times;</IconButton>
@* → <button class="btn btn-ghost btn-icon" type="button" aria-label="Remove" data-tag="…">×</button> *@
```

### Pitfalls

- Name properties in PascalCase. A property whose name starts lowercase is captured as an
  attribute and never assigned (a breaking change in 0.11.0, see the
  [CHANGELOG](../CHANGELOG.md)).
- A component property named `Attributes` hides the base one.
- From C#, set `Attributes = new Content[] { Class("x"), On("click", Save) }` and apply them with
  `Splat(Attributes, baseClass: "btn")` (see [Components](components.md#attributes)).

## Child content

Declare `public Slot? ChildContent { get; set; }`, plus any named slots such as `Header`. Place
each with `@render(…)`. An unset slot renders nothing.

```razor
@* Panel.nwui *@
<div class="panel">
    <div class="panel-head">
        <h3>@Title</h3>
        @if (Actions is not null) {
            <div class="panel-actions">@render(Actions)</div>
        }
    </div>
    @render(ChildContent)
</div>

@prop string Title = "";

@code {
    public Slot? Actions { get; set; }
    public Slot? ChildContent { get; set; }
}
```

The parent fills a named slot with `<template slot="…">`. Everything else goes to `ChildContent`:

```razor
<Panel Title="Room">
    <template slot="Actions"><button @onclick="Reset">Reset</button></template>
    <p>Temperature: @temp</p>
</Panel>
```

The content is built where the component renders it. So it belongs to the component's scope (and
is torn down with it), while it still reads the parent's signals.

`samples/Counter/Components` shows nesting: `Panel.nwui` (slots) and `Stepper.nwui` (`@prop`,
two-way `Signal<int>`) are templates, `ProgressBar.cs` is a C# component, and `RoomRazor.nwui` /
`RoomCode.cs` build the same UI from them, once as a template and once in C#.

### Fallback content

A block after `@render(…)` is shown whenever the slot renders nothing (like Vue's default slot
content):

```razor
<header>@render(Header) { <h3>Untitled</h3> }</header>
<td>@render(Cell, row) { <span>@row</span> }</td>
```

- The `{` must be on the same line as `@render(…)`; on the next line it is text.
- Like an `@if` block, the block has one root (an element, or text). It's built only while shown,
  in a scope of its own. An exception thrown while building it goes to the nearest error boundary.

When a slot "renders nothing":

- The parent didn't pass the slot, or passed content that currently shows no element and no text
  other than whitespace: an `@if` that's false, an `@foreach` over an empty list, or just spaces.
- When the content fills in, the fallback goes; when it empties, it comes back. The passed content
  stays built meanwhile, so its state is kept.
- Content leaving through `animate-exit` already counts as gone: the fallback shows as soon as the
  exit animation starts, next to the content that is fading out. Such content is recognized by
  `inert` together with `data-state="closed"`, as the exit animation marks it, so content of your
  own marked that way counts as gone too.
- Other hidden elements, such as `display: none` or `hidden`, count as content.
- A child component counts as content even when it looks empty, because it always renders its
  root element.

Cost: the check runs after updates that touched the slot's content, one DOM read per such slot.
A page with many slots doesn't pay for the ones that didn't change. A prerendered page shows the
fallback of a passed-but-empty slot once the app starts.

## Generic components and slots with parameters

Use these to let a list, table or select leave the item markup to the parent. `@typeparam` makes a
template generic, and a `Slot<T>` property is a slot that receives a value:

```razor
@* ItemSelect.nwui *@
@typeparam TItem where TItem : notnull
<ul role="listbox" @attributes="Attributes">
    @foreach (var item in Items) {
        <li role="option" aria-selected="@(Equals(item, Selected.Value))"
            @onclick="() => Selected.Value = item">@render(Option, item)</li>
    }
</ul>

@code {
    public Signal<IReadOnlyList<TItem>> Items { get; set; } = new(new TItem[0]);
    public Slot<TItem>? Option { get; set; }
    public Signal<TItem?> Selected { get; set; } = new(default);
}
```

```razor
<ItemSelect TItem="Fruit" Items="@fruits" @bind-Selected="picked">
    <template slot="Option" context="fruit"><span>@fruit.Emoji @fruit.Name</span></template>
</ItemSelect>
```

- **Type arguments** are given as attributes (`TItem="Fruit"`; the literal text is the C# type),
  or left out to be inferred; see [Type inference](#type-inference). Generic components written
  in C# (`class Table<T> : Component`) work the same way, and so do public ones from a referenced
  project or package. If your project has a component with the same name, a tag means yours.
- **`context="name"`** names the slot's parameter inside the `<template>`. Without `context`, the
  property must be a plain `Slot`.
- **`@render(Option, item)`** renders the slot with an argument. In C#, use `Option?.With(item)`.
- **`@bind-Selected="picked"`** passes the parent's `Signal<T>` to the `Signal<T>` property
  `Selected`. It is the same signal, so both sides see each other's writes.
- Test for an optional slot with `@if (Header is not null) { … }`.
- An `@if` branch is built once and only rebuilt when its condition flips. So content that depends
  on a value (such as `@render(Option, Selected.Value)`) belongs in an `@foreach` over a `Computed`
  list, or in reactive text and attributes.

`samples/Primitives` builds a generic `ItemSelect` and `DataTable` this way, next to the dialog,
popover, tabs and select of `NwUi.Primitives`; see
[Building component libraries](components.md#building-component-libraries).

### Type inference

Leave out all type arguments, and the tag infers them from its other attributes, as C# infers a
generic method's:

```razor
<ItemSelect Items="@fruits" @bind-Selected="picked">…</ItemSelect>   @* ItemSelect<Fruit> *@
```

- Give all type arguments or none.
- When inference isn't possible, the error says why and which attribute to add. A C# error on the
  generated call (such as CS0411, or a broken constraint) points at the tag.

Which attributes count:

- An attribute takes part when its property's type uses a type parameter (`Items` is a
  `Signal<IReadOnlyList<TItem>>`, `Selected` a `Signal<TItem?>`), including `@bind-` and `Prop<T>`
  props. Together they must use every type parameter.
- Only what C# can infer from counts. A lambda (`KeyOf="@(f => f.Name)"`) gives a `Func`'s return
  type but not its parameters (even with explicit parameter types). `@null`, `@default` or
  `@new(…)` give nothing. Such attributes still work when another one fixes the type parameter.
- A `Prop<T>` given a signal (`Value="@count"`, or `@bind-Value="count"`) or a template's own
  `@prop` (`Value="@Level"`) infers `T` as its value's type, as on a tag with explicit type
  arguments. A `Prop` of a signal type (`Prop<IReadOnlySignal<T>>`) takes the signal itself.
- A `Model<T>` given `@bind-` infers `T` from the signal, form field or model it is given
  (`@bind-Value="name"` with a `Signal<string>` makes it a `string`), and, with
  [model binding](forms.md#binding-any-value-with-modelt), from a plain property.

How it works, and its limits:

- C# infers type arguments for methods but not for `new`. So the generator adds a generic method
  to your class and calls it. That method is written in your template's file, so the property
  types must make sense there:
  - For a C# component, any type works.
  - For a template component, only types built from the type parameters, predefined types and
    well-known generic types (lists, dictionaries, `Func`, `Action`, `Signal`, `IReadOnlySignal`,
    `Computed`, `Prop`, `Slot`, `Field`, arrays, tuples). A property of any other type, such as
    `Fruit<TItem>`, needs explicit type arguments.
  - The same goes for the type parameters' constraints.
- That method also takes the tag's other attributes, events and slots, and sets them all in one
  object initializer, as a tag with explicit type arguments does. So `required` and `init`-only
  properties work the same. Only a property whose type can't be written in your file (above) is
  set after the component is created; such a property can't be `required` or `init`-only on an
  inferred tag.
- `@ref` on an inferred tag isn't possible (the field needs its type).

## `@switch`

`@switch` shows the case whose C# label matches:

```razor
<div>
    @switch (status.Value) {
        case Status.Draft:
            <span class="badge">Draft</span>
        case Status.Review or Status.Approved:
            <span class="badge info">In review</span>
        case Status.Failed when retries.Value > 3:
            <span class="badge error">Failed</span>
        default:
            <span class="badge">@status</span>
    }
</div>
```

- Labels are C#: constants, `or`/`and`/`not`, relational and type patterns, `when` clauses.
- Labels in a row share the body after them.
- Spaces or tabs may come before the colon (`case 1    :`, `default :`), so labels can be lined up
  in a column.
- Each case has one root node, or none: an empty case (`case 0: break;`, or a label right before
  the `}`) renders nothing.
- There is no fall-through, so `break;` is optional (accepted for Razor habits). Labels in a row
  share the next body rather than an empty one.
- Comments (`@* … *@`, `<!-- … -->`) can go anywhere between labels and cases.

### Behaviour

- It compiles to the selector an `@if … else if` chain uses. The switch runs once per change of
  what it reads, and the shown case is only rebuilt when another case is selected. A value that
  changes within the same case keeps the case, so read changing data inside it reactively.
- A pattern variable (`case Circle c:`) is bound when its case is built. If the value later
  changes to another `Circle`, `c` still holds the first one. Use it for data that's fixed while
  the case is shown, such as a row's item.
- A value that matches no case shows nothing.

The variables of an `@if` condition are different: they always show what matches now. In
`@if (Selected is { } item) { … } else { … }`, a new `Selected` has the block built again for the new
`item`, as a row of an `@foreach` is; a change in the same object keeps the block. An `else` can use
them too, as in C#. A block whose C# doesn't use them stays as long as the condition holds.

### Text bodies

A case body can be plain text, on one line or several:

```razor
<p>@switch (n) { case 1: One case 2: Two default: Many }</p>
```

Prose may contain the words of a label, so where a label stands decides whether it is one. If
text is read as a label by mistake, wrap it in an element (`<span>see case 2: details</span>`) or
write the whole body as code (`@("see case 2: details")`). Text mixed with `@(…)` doesn't work
here, because a case has one root node.

The exact rules:

- At the start of a body, right after markup, or first on a new line after text, a complete
  label starts the next case: `case`, a C# pattern and `:`, or `default:`.
- In the middle of a line of text (or after an `@expression`), `case …:` starts the next case only
  when its pattern looks like code: a literal (`2`, `"a"`, `'c'`, `true`, `null`), a dotted or
  generic name (`Color.Red`, `global::X`), a relational, parenthesised, property or list pattern
  (`> 5`, `(A)`, `{ Length: 2 }`, `[1, ..]`), `var`, or a `when` clause. `not`, `and` and `or`
  count only with such a part (`not null`, `> 0 and < 10`, `1 or 2`). Plain words, also joined by
  `not`/`and`/`or`, are prose, so "In case of doubt: call us.", "That case closed: done.", "just
  in case you or I: …" and "showcase:" stay text. "see case 2: details" in the middle of a line
  is a label.
- A `default:` in the middle of a line is the default label only when the switch has no
  `default` in one of the positions above. Of several such, only the last one is:
  `case 1: A default: B default: C` shows "A default: B" for 1 and "C" otherwise. With a
  `default:` on a line of its own, "the default: blue" in a body is text.
- `break;` after text ends the case only when the switch's `}` or a label follows it, so "take a
  break; then go" is text.
- `@case` and `@default` are always labels.

## Dynamic components

`<DynamicComponent>` shows a component chosen at run time (like Vue's `<component :is>`):

```razor
<DynamicComponent Component="@(editing.Value ? Editor : Viewer)" class="pane" />

@code {
    private Component Editor() => new DocEditor { Doc = doc };
    private Component Viewer() => new DocViewer { Doc = doc };
}
```

- `Component` is a `Func<Component>?`: a method group or a lambda. Null shows nothing.
- Set the component's properties in the factory. The tag takes only HTML attributes, `@on…`
  handlers and `@attributes`, which go to the component's `Attributes`.
- The component is built again only when the factory changes. Factories are compared like
  delegates are (same method, same target). So a method group, or a lambda that captures nothing
  or only `this`, keeps the component even when the expression runs again for another reason.
- The old component is disposed with its state. The new one is built in the place of
  `<DynamicComponent>`, so it sees the context provided there.
- In C#: `DynamicComponent(() => editing.Value ? Editor : Viewer, Class("pane"))`.

## Required props

Make a prop required so the parent must give it: `@prop required string Title;`, or C#'s
`required` on a property (`public required int Level { get; set; }`). Tags compile to object
initializers, so a tag that leaves it out fails with C#'s `CS9035`, pointing at the tag. A
required `@prop` has no default.

## Hooks for packages

A package can extend `.nwui` templates in two ways:

- own a top-level block, such as a `<style>`, `<docs>` or `<i18n>` beside the root element;
- put attributes on every element of a template.

Using such a package takes nothing but the package reference: it turns the hooks on from its own
build files. Without one, templates compile to the same code as before. The hooks are generic: the
compiler doesn't know what a package uses them for, and several packages can use them in the same
project.

### Package-owned blocks

A package lists the tags it owns in `NetWasmUITemplateBlocks`, adding to what is already there:

```xml
<!-- build/<PackageId>.props -->
<PropertyGroup>
  <NetWasmUITemplateBlocks>$(NetWasmUITemplateBlocks);docs</NetWasmUITemplateBlocks>
</PropertyGroup>
```

A template can then have that block beside its root element:

```html
<div class="card">@Title</div>

<docs>
  Shows a title in a card. `@` and `{ }` are plain text here.
</docs>
```

- A listed block beside the root element is left out of the component: it isn't rendered. Its
  content is raw text up to `</docs>`, not template code. The package reads it from the `.nwui`
  file.
- Tags ignore case, as in HTML: listing `style` takes `<style>`, `<STYLE>` and `<Style>`, closed by
  `</style>` in any case.
- Only top-level elements are blocks; a `<docs>` inside the root is an ordinary element.
- The VS Code extension doesn't know these blocks, so it colors `@` and `{ }` inside them as
  template code.
- A template that is only a listed block compiles as before, with the block as its root.
- A top-level tag that no package lists is the usual `NWUI002` (more than one root node).

### Attributes on every element

A package puts attributes on every element of a template with `NwUiElementAttributes` metadata on
its `.nwui` item. They are written as in HTML and separated by spaces, so each package appends its
own:

```xml
<!-- build/<PackageId>.targets: at evaluation … -->
<ItemGroup>
  <AdditionalFiles Update="**/*.nwui"
                   NwUiElementAttributes="%(NwUiElementAttributes) data-component=&quot;%(Filename)&quot;" />
</ItemGroup>
```

- The attributes go on every element of the template's markup and on the `<a>` that `<Link>` and
  `<NavLink>` create. They don't go on components, which render their own templates.
- Values are plain text. Quotes, `&`, `<`, `>`, `;`, `#` and line breaks, or a name given twice
  (in any case, as HTML attribute names ignore case), are an `NWUI003` error.
- Blank metadata leaves the template unchanged.
- An `@attributes` splat is applied at run time, after the package's attributes (as after the
  element's own static ones). Its `class` and `style` are joined onto the package's, and any other
  attribute it sets replaces the package's value.

**Names the element already has.** A package attribute with the name of an attribute written on
the element, in any case, is an `NWUI003` error at that attribute. Examples: `class=scoped` from a
package and `<div class="card">` in the template, or `data-x` and `<input DATA-X>`.

- This holds for every element, `<Link>` and `<NavLink>` included, and for literal, interpolated
  and bound attributes alike.
- Directives (`@onclick`, `@bind`) and NavLink's `activeClass` don't count, as they aren't
  attributes of the element.
- To fix it in the template, rename or remove the attribute. In the package, use names of its
  own, such as `data-<package>-…`, which templates don't write. The error message says this.

Why an error and not a rule about which one wins: either winner would drop a value silently,
either the author's `class="card"` or the attribute a package relies on (a style scope, say). An
error also leaves room: a later version can define how two values combine without breaking a
package. A package that had come to rely on winning would break if that rule changed.

### Compute settings in a target

A package that computes its settings during the build (a hash of the template, say) lists a target
in `NwUiPrepareTemplatesDependsOn`. The target runs just before the compiler's settings are
written, and can add to both `NetWasmUITemplateBlocks` and `NwUiElementAttributes`:

```xml
<!-- build/<PackageId>.targets -->
<PropertyGroup>
  <NwUiPrepareTemplatesDependsOn>$(NwUiPrepareTemplatesDependsOn);MyPackageScope</NwUiPrepareTemplatesDependsOn>
</PropertyGroup>
<Target Name="MyPackageScope">
  <ItemGroup>
    <AdditionalFiles Condition="'%(Extension)' == '.nwui'">
      <NwUiElementAttributes>%(NwUiElementAttributes) my-scope</NwUiElementAttributes>
    </AdditionalFiles>
  </ItemGroup>
</Target>
```

- To check that its `NwUi` version has these hooks, a package can test
  `'$(NetWasmUIHooksVersion)' != ''` in its `.targets`, and keep working without them otherwise.
- Its asset can be a generated file at a path of its own, added from a target that runs before
  `NwUiPrepareAssets`; see [Libraries](libraries.md#stylesheets-scripts-and-fonts).

## Errors

Template errors are reported with the position in the `.nwui` file:

| Code | Meaning |
|---|---|
| `NWUI001` | syntax error |
| `NWUI002` | structural error: for example, more than one root node, or markup nested too deep (blocks (`@if`, `@foreach`, `@switch`), components and `<template>` more than 64 levels, or any elements and blocks more than 256 levels; split it into components) |
| `NWUI003` | unsupported construct, or `NwUiElementAttributes` that aren't valid or that name an attribute written on the element ([Attributes on every element](#attributes-on-every-element)) |
| `NWUI004` | warning: an `@on…` handler on a component names neither an event it declares nor a DOM event ([Declared events](#declared-events)) |
| `NWUI005` | a capitalized tag names no component; says which element or component was likely meant (`<Div>`: write `<div>`; `<Stpper>`: did you mean `<Stepper>`?). It comes with the C# error at the tag, and only when no type or alias of that name exists anywhere |
| `NWUI006` | `@bind` names a `[Reactive]` property the template can't set, because of a `private set` for instance; says what to change. It comes with the C# error at the same place |
| `NWUI007` | warning: a lower-case tag is not an HTML, SVG or MathML element, and a component the template can use has that name (`<stepper>`: did you mean `<Stepper>`?). A tag with a hyphen is a custom element and never gets it |

Your C# is emitted under `#line`, so C# errors also point at the template, for example
`CounterView.nwui(3,69): error CS0103`.

## Editor support

Two tools cover `.nwui` files:

| What | Tool | Editors |
|---|---|---|
| Syntax highlighting, comments, bracket matching | `tools/vscode-nwui` | VS Code |
| C# IntelliSense: hover, completion, go to definition, find references, rename, live errors | [SharpLsp](https://github.com/Nimblesite/SharpLsp) 0.40.2 or later | VS Code and any editor with an LSP client |

In VS Code, use both: the extension handles the markup and SharpLsp handles the C#. Without
SharpLsp, C# errors still show up in the build and point at the `.nwui` line.

### Syntax highlighting (VS Code)

`tools/vscode-nwui` is a small VS Code extension that highlights `.nwui` files.

To install it, download `nwui.vsix` from the
[latest release](https://github.com/matengo/NetWasm.UI/releases/latest). Then run
`code --install-extension nwui.vsix`, or use **Extensions → … → Install from VSIX…** in VS Code.

It uses VS Code's own HTML and C# grammars, so markup, `@expressions`, `@if`/`@switch`/`@foreach`
with their `case` labels, directive attributes (`@onclick="…"`, `@attributes`), components,
`@prop`, `@event` and `@code { … }` get their normal colors. It also sets up `@* *@` comments,
bracket matching and auto-closing.

To build the extension from source:

```powershell
cd tools/vscode-nwui
npm install
npm run package                     # → nwui.vsix
code --install-extension nwui.vsix
npm test                            # grammar tests
```

### IntelliSense with SharpLsp

[SharpLsp](https://github.com/Nimblesite/SharpLsp) is a C# and F# language server. It gives C#
features in template files whose generator maps the C# back with `#line` directives. The
NetWasm.UI generator does this: each piece of your C# is emitted under `#line` at the same line and
column, and its own scaffolding is under `#line hidden`. Every `.nwui` file is already an
`AdditionalFiles` item through the `NetWasm.UI` package, so the project needs no changes.

What works in a `.nwui` file:

- **Hover** with types and XML docs: fields and methods in `@code`, `@expressions`, lambdas in
  attributes and [code as a handler](#code-as-a-handler) (`@onclick="count.Value++"`), slot context variables (`error.Message`)
- **Completion** after `.` in `@code`, `@(...)`, attribute values and lambdas, including members
  you have just typed and not saved
- **Go to definition** to your own code, other `.nwui` files and framework source
- **Find references** and **rename**: a rename edits the template, never generated code
- **Errors while you type**: C# errors underline the exact characters in the template, for example
  `CS1061` on a misspelled member in `@onclick`

Markup features (HTML tag completion, attribute names, formatting) are not part of this. They stay
with the editor's own `.nwui` extension.

#### Set up SharpLsp in VS Code

1. Install [SharpLsp](https://marketplace.visualstudio.com/items?itemName=nimblesite.sharplsp)
   (`nimblesite.sharplsp`) and the [NetWasm.UI extension](#syntax-highlighting-vs-code).
2. Add this to your workspace `.vscode/settings.json` (or your user settings):

   ```json
   {
     "sharplsp.templates.extensions": [".nwui"]
   }
   ```

3. Reload the window and open a `.nwui` file. The first load of the project takes a few seconds.

#### Set up SharpLsp in other editors

In Neovim, Helix, Zed, Sublime Text and others, run the `sharplsp` server for `.nwui` files as well
as `.cs`, and put a `sharplsp.toml` beside your solution or project:

```toml
[templates]
extensions = [".nwui"]
```

SharpLsp starts at the workspace root and walks upward to find the file. An LSP client can also
pass the same list as the `sharplsp.templates.extensions` initialization option.

#### Known limitations

- Hover and go to definition on a component tag (`<Stepper />`) only work with the cursor on the
  first letter of the name. Errors on the tag, such as an unknown component, are shown correctly.
  Reported in [Nimblesite/SharpLsp#619](https://github.com/Nimblesite/SharpLsp/issues/619).
- On Windows ARM64, the SharpLsp 0.42.0 `win32-arm64` package ships x64 helper processes, and no
  project loads (`Could not load file or assembly 'Microsoft.Build.Framework'`). Use an x64 or
  macOS/Linux machine until that is fixed. See
  [the report](https://github.com/Nimblesite/SharpLsp/issues/619#issuecomment-7946433079).