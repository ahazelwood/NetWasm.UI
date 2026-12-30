# Components and the C# API

This page shows how to build UI in C#: components, elements, text, attributes, events, lists and
slots. Everything is a static method on `NetWasm.UI.Html`. `.nwui` [templates](templates.md)
compile to the same calls, so what you learn here also explains what a template does.

Add these usings to a C# component file:

```csharp
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;
```

## Write a component

A component is a class that derives from `Component` and returns its UI from `Build()`:

```csharp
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

Use it anywhere content is expected: `Div(new CounterView())`.

`Build()` runs **exactly once**. It is not a render function, and nothing runs it again. The page
updates through the reactive pieces inside it (`Text(() => …)`, `Class(() => …)`, `When`, `Each`,
…). Each of them owns a small effect that changes only its own part of the DOM. (A signal is a
value that notifies its readers when it changes; see [Reactivity](reactivity.md).)

Details:

- `Build()` runs untracked, inside the component's own scope. Everything created there (effects,
  listeners, child components) is disposed with the component.
- `Render()` builds the component (once) and returns its root node. `Root` is that node.
- `Dispose()` removes the component from the DOM and disposes everything in its scope.

### Use a method for UI without state

A piece of UI without state doesn't need a class. A plain method that returns a `Node` works
anywhere content is expected:

```csharp
private static Node Card(string title, string body) =>
    Div(Class("card"),
        H3(title),
        P(body));

Section(
    Card("Fast", "Signals update only what changed."),
    Card("Small", "About 150 KB Brotli for the demo app."));
```

The method runs once, when it is called. It has no scope of its own: its reactive parts, such as
`Text(() => …)`, belong to the component that called it. Use a `Component` when you need local
signals, lifecycle hooks or `Dispose()`.

## Create elements

Each HTML element has a method. Attributes, events and children can be mixed in any order:

```csharp
Div(Class("card"), H3("Title"), P("Body"), Button(OnClick(Save), "Save"))
```

Element methods take `params Content[]`. `Content` converts implicitly from `string`, `Node`,
`Attr`, `Listener`, `Component` and fragments (`When`, `Each`, `Slot`, `Routes`).

Elements with a method: `Div`, `Span`, `P`, `H1`–`H3`, `Ul`, `Ol`, `Li`, `Button`, `Input`,
`Label`, `Form`, `Section`, `Header`, `Footer`, `Main`, `Nav`, `A`, `Strong`, `Em`, `Small`,
`Table`, `Thead`, `Tbody`, `Tr`, `Th`, `Td`, `Select`, `Option`, `Textarea`, `Pre`, `Code`, `Img`,
`Br`, `Hr`. For any other element, use `El("article", …)`.

For SVG, create the `<svg>` element and everything inside it with `SvgEl`:

```csharp
SvgEl("svg", Attr("viewBox", "0 0 10 10"), SvgEl("circle", Attr("r", "4")))
```

`El` always creates an HTML element, and the browser does not draw HTML elements inside an
`<svg>`. Keep every other `SvgEl` inside an `<svg>`: in server-rendered HTML, one outside it
becomes an ordinary HTML element.

Keep a reference to an `Element` to focus it later (`input.Focus()`) or to add more content
(`el.Add(...)`).

## Show text

| Call | Updates when |
|---|---|
| `"literal"` or `Text("literal")` | never |
| `Text(signal)` | the signal or computed changes |
| `Text(() => a.Value + " " + b.Value)` | any signal read in the lambda changes |
| `Text(() => count.Value)` | same; numbers, `bool` and strings are formatted without boxing, `null` prints nothing |

## Set attributes and properties

| Call | Notes |
|---|---|
| `Attr("data-x", "1")`, `Attr("aria-label", () => …)` | static or reactive attribute; returning `null` removes it |
| `Class(…)`, `Style(…)` | a `string` or a `Func<string?>` |
| `Id`, `Type`, `Href`, `Src`, `Alt`, `Placeholder`, `Title` | static attributes |
| `Disabled(bool)`, `Disabled(() => …)` | toggled attribute |
| `Autofocus()` | |
| `Value("…")`, `Value(() => …)` | sets the `value` **property** (what the user sees), not the attribute |
| `Checked(() => …)` | sets the `checked` property |

A reactive attribute only updates the DOM when its value actually changed.

## Events

Attach a handler with `OnClick`, `OnInput` and the other helpers, or `On(name, handler)` for any
event:

```csharp
Button(OnClick(() => count.Value++), "+1")
Input(OnInput(e => name.Value = e.Value))
Input(OnKeyDown(e => { if (e.Is(Keys.Enter)) Add(); }))
Form(OnSubmit(_ => Save()), …)                       // OnSubmit prevents the default submit
Div(On("pointerdown", e => Start(e.ClientX, e.ClientY), ListenerFlags.StopPropagation))
```

Each handler runs inside a scheduler batch, so a handler that writes ten signals still produces
one DOM update.

Helpers: `OnClick`, `OnInput`, `OnChange`, `OnKeyDown`, `OnSubmit`, `OnDblClick`, `OnBlur`, and
`On(name, handler, flags)` for any event.

### Listener flags

`ListenerFlags` (in `NetWasm.UI.Dom`) are passed as the last argument of `On`:

| Flag | Effect |
|---|---|
| `PreventDefault` | calls `preventDefault()` |
| `StopPropagation` | stops the event from reaching handlers on ancestors |
| `PreventDefaultPlainClick` | prevents only an unmodified primary click (used by `Link`) |
| `PreventDefaultFiles` | prevents only when the event carries files (drag and drop, paste) |
| `PreventDefaultKeys` | prevents only the keys in a list; see [Prevent the default for some keys](#prevent-the-default-for-some-keys) |
| `Capture` | runs in the capture phase, before listeners below |
| `Passive` | promises not to call `preventDefault()`, for `touchmove`, `wheel` and `scroll` |

`Capture` and `Passive` listeners are added to the element itself instead of being delegated
(see [How events are delegated](#how-events-are-delegated)). `Passive` with `PreventDefault`
throws.

### Keys and shortcuts

`Keys` has the names of the keys that don't type a character, and of the space bar. They are
constants with the browser's own names (`e.Key`), so they cost nothing in the compiled app, and any
other text still works:

```csharp
if (e.Key is Keys.Enter or Keys.Space) Open();

if (e.Is(Keys.Enter, EventModifiers.Ctrl)) Send();   // exactly Ctrl+Enter
if (e.CtrlOrMeta && e.Is("k")) OpenSearch();         // Ctrl+K, or Cmd+K on a Mac
```

| Write | It is true for |
|---|---|
| `e.Is("k")` | that key, whatever modifiers are held. A single character matches in either case, as `e.Key` is `K` with Shift or Caps Lock |
| `e.Is("k", EventModifiers.Ctrl)` | that key with exactly these modifiers. Combine them with `\|` |
| `e.Ctrl`, `e.Shift`, `e.Alt`, `e.Meta` | any key while that modifier is held. Meta is Cmd on a Mac |
| `e.CtrlOrMeta` | any key while Ctrl or Meta is held |

In a template, `:keys` runs the handler for some keys only, so the handler needs no `if`. With
`:preventDefault`, those keys, and no others, also lose their default action:

```razor
<g role="button" tabindex="0" @onclick="Select(station)"
   @onkeydown="Select(station)" @onkeydown:keys="Enter Space" @onkeydown:preventDefault>
```

The list is written as in the next section, but a name no key has, such as `Esc`, is a build error.
It is text, not C#: `Enter`, not `@Keys.Enter`. Holding a key down runs the handler again and again,
which matters when it opens something or sends; return early when `e.Repeat` is true. The handler
doesn't run while an input method composes text, so the Enter that commits it doesn't send a message
half-way. An `if` on `e.Key` or `e.Is` has no such check.

A `<button>` handles Enter and Space by itself: use one where you can. `e.Code` is something else: the place
of the key on the keyboard, the same on every layout.

### Prevent the default for some keys

A keydown handler that handles some keys, such as the arrow keys of a list, can prevent the
default action of those keys only. They don't scroll the page, while Tab, typing and shortcuts
keep working. Which keys those are is fixed, so give them with the listener. The browser side
then prevents them without asking the handler (for the other way, see
[Cancel or read the live event](#cancel-or-read-the-live-event)):

```csharp
Div(On("keydown", OnKey, ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown Home End"))
OnDocument("keydown", OnKey, ListenerFlags.PreventDefaultKeys, within: null, keys: "Ctrl+K Meta+K")
```

- The list holds `KeyboardEvent.key` values separated by spaces. Tabs and line breaks also work;
  other whitespace and control characters throw. `Space` is the space bar.
- A plain key matches with Ctrl, Alt and Meta up, with or without Shift.
- A key written with modifiers (`Ctrl+`, `Alt+`, `Shift+`, `Meta+`, as in `Alt+ArrowDown` or
  `Shift+Tab`) matches only with exactly those of Ctrl, Alt and Meta, and needs Shift when it
  names it.
- A single character matches in either case, as `e.key` is `k` for Ctrl+K and `K` with Shift or
  Caps Lock. So `Ctrl+K` and `Ctrl+k` mean the same, and `Shift+K` asks for Shift.
- Every repeat of a held key is prevented. No key is prevented while an input method composes
  text.
- The handler still gets every key.
- `PreventDefaultKeys` without a list, a list without the flag, an empty list, and `Passive` with
  it throw.
- The list is fixed when the listener is added, so list the keys the handler acts on in every
  state.

In templates, write `@onkeydown:preventKeys="ArrowUp ArrowDown"`; see the
[syntax reference](templates.md#events-and-binding).

### Read the event

The handler's `DomEvent` carries:

- `Value`, `Checked`, `Key`, `Repeat`, `Ctrl`/`Shift`/`Alt`/`Meta`, `Button`,
  `ClientX`/`ClientY` and `IsPlainClick`.
- `PointerType`: `"mouse"`, `"pen"` or `"touch"` for `pointer…` events, empty otherwise.
- For overlays: `TargetId` and `RelatedTargetId`, the ids of the framework elements involved (0
  otherwise; test with `e.IsTarget(element)`); `Inside`/`RelatedInside` (see `within` under
  [Listen on the document or window](#listen-on-the-document-or-window)); and `NewState`
  (`"open"`/`"closed"` for `toggle` events of `popover` and `<details>`).

### Cancel or read the live event

A handler runs while the browser is still dispatching its event. So it can read more of the event,
and cancel it, as it decides. Nothing extra is sent for listeners that don't ask:

```csharp
void OnDragOver(DomEvent e)
{
    if (e.DataTransferTypes.Contains("application/x-row")) e.PreventDefault();   // only our own rows
}

void OnPaste(DomEvent e)
{
    if (TryInsert(e.ClipboardText)) e.PreventDefault();   // the browser pastes when we don't
}
```

- `PreventDefault()` cancels the default action and returns `true`. It returns `false` when it
  can't: the event isn't cancelable (a `Passive` listener), an input method is composing text, the
  event was queued (see below), or the handler has already returned.
- `DataTransferTypes` and `DataTransferText` serve drag and drop (the text is empty until the
  drop). `ClipboardTypes` and `ClipboardText` serve paste, copy and cut.
  `ReadDataTransferText(max)` and `ReadClipboardText(max)` cut the text in the browser before it
  crosses.
- `Offset` (in the event's target) and `Page` are fractional coordinates of mouse and pointer
  events. `WheelDelta` has the wheel's `X`, `Y` and `Mode` (0 pixels, 1 lines, 2 pages). `Touches`
  and `ChangedTouches` are lists of `TouchPoint`; on `touchend` the lifted finger is only in
  `ChangedTouches`.
- `TargetScroll` is the scroll position of the event's target, as a `ScrollPosition`.
- `Code` is the physical key (`KeyA` on any layout), next to `Key`, the character it types.
- `CapsLock` tells whether Caps Lock is on; see [Show that Caps Lock is on](#show-that-caps-lock-is-on).
- `TargetMatches(selector)` and `TargetAttribute(name, selector)` tell what the event hit; see
  [Ask what was hit](#ask-what-was-hit).
- `IsTrusted` is `false` for an event that page script dispatched.

These are valid **during the handler only**, like `Files`. After an `await`, or on a copy kept in a
field, `PreventDefault()` returns `false` and the members return empty values. A Debug build throws
`InvalidOperationException` there, since that is a mistake in the handler. A host without a live
event (the prerenderer, the server) gets the same empty answers quietly.

To test a handler, build the event with the values it should see:
`new DomEvent("paste") { ClipboardText = "x" }`.

#### Choose a flag or a call

There are two ways to cancel an event. Prefer the flag:

- **`ListenerFlags`, for a fixed decision.** `PreventDefault`, `PreventDefaultPlainClick`,
  `PreventDefaultFiles` and `PreventDefaultKeys` are applied by the browser side as the event
  arrives, before the handler runs, so the decision needs no call into Wasm. They hold for every
  event the listener gets, including a queued one. The primitives use them.
- **`PreventDefault()`, for a decision that depends on the event.** Use it when the answer needs
  what the event holds: the type being dragged, the text being pasted, the state the handler
  reads. It needs this listener's handler to run, synchronously, before the browser's dispatch
  ends.

**An event queued while a batch is being applied can't be cancelled.** The browser fires some
events synchronously while NetWasm.UI changes the DOM: `focus` and `blur` when an update moves
focus, and any event a custom element or other script on the page dispatches in reaction to the
change. Those events are queued and handled as soon as the batch is done, after the browser has
finished dispatching them. So `PreventDefault()` returns `false` for them, in every build, and the
members return empty values. A flag still works for them, as it is applied before the event is
queued.

This matters most for `dragover`. A drop target has to cancel each `dragover`: one that isn't
cancelled shows "no drop", and a drop right after it doesn't land.

- A drop target that accepts any drag should use `ListenerFlags.PreventDefault` (or
  `PreventDefaultFiles` for files only), which no queued event or `await` can miss.
- Use `PreventDefault()` when only some drags should land. Call it before any `await`, and decide
  from what `dragover` can read: `DataTransferTypes`, since the browser keeps `DataTransferText`
  empty until the drop.

#### Choose how to read the scroll position

```csharp
void OnScroll(DomEvent e)
{
    if (e.TargetScroll.Remaining < 200) LoadMore();   // near the bottom
}
```

- **`TargetScroll`, for a read now and then.** It asks the browser when the handler reads it. All
  six numbers come in one call, so read it once and keep the result: reading them can force a
  layout.
- **`ListenerFlags.ScrollPosition`, for a listener that needs it with every event**, such as a
  virtual list. The numbers come with the event as `Scroll`, with no call back, and they stay valid
  after the handler.

`Scroll` is the position of the element the listener is on. `TargetScroll` is that of the event's
target. For `scroll` events they are the same element, but a `wheel` or `click` that bubbles up from
a child has the child as its target, so use `ListenerFlags.ScrollPosition` there. For an event on
the document or window, both give the page's position.

#### Ask what was hit

`e.IsTarget(element)` compares the target with one element you have. To ask about any element, also
one in a template that no code refers to, use a CSS selector:

```csharp
card = Div(On("pointerdown", e =>
{
    if (e.TargetMatches("button, a, input, [data-no-drag]", within: card)) return;   // not a drag
    StartDrag(e);
}), …);

Table(OnClick(e =>
{
    if (e.TargetAttribute("data-row", "tr") is { } row) Open(row);   // one listener for all rows
}), …);
```

- `TargetMatches` is `true` when the target or an ancestor of it matches. With `within`, only an
  element inside that one counts, not the element itself.
- `TargetAttribute` reads an attribute of the target or, with a selector, of the closest element
  from the target outwards that matches it. It is `null` when there is no such element or attribute.
- Write selectors in your code, never from user input. An invalid one throws.
- The target of an event from inside another component's shadow root is that component's element.
- In tests, `TestRenderer.Dispatch` answers them for the element it dispatches at.

#### Show that Caps Lock is on

```csharp
Input(Type("password"),
    On("keydown", e => capsLock.Value = e.CapsLock),
    On("keyup", e => capsLock.Value = e.CapsLock),
    On("blur", _ => capsLock.Value = false))
```

- Listen to both key events. Platforms differ on which of them has the new state when the user
  presses Caps Lock itself, and on some the hint is right only from the next key.
- Mouse and pointer events have it too. Before the first such event no browser tells the state, so
  show nothing until then, and clear the hint on `blur`.

#### Things to keep in mind

- **Pasted and dropped data is untrusted.** It comes from other pages and apps. Render it as text
  (`@expression`, `Text(...)`), never through `Template(html)` or a raw-HTML binding without a
  sanitizer. Check a dropped or pasted URL as [Security](security.md) shows before using it as
  `href` or `src` (a dropped `javascript:` link arrives as is). Use `IsTrusted` to ignore scripted
  pastes and drops, and the capped reads for text that may be large.
- **Keys.** Use `e.Is("k")`, which ignores case, for a shortcut named by its letter, and `Code` for one
  placed by position. Cancel only the keys you handle, never Tab or Escape. `PreventDefault()`
  never cancels a key while an input method composes text, so it can't stop the input method from
  committing.
- **Right to left.** In a `dir="rtl"` element `TargetScroll.Left` is 0 at the start and negative
  toward the end.
- **Accessibility.** Give drag and drop a keyboard path too (for example move up and down
  buttons). Cancelling `touchstart` also cancels the click that follows the tap, so do the click's
  work yourself there. Keyboard and assistive-technology activation arrive as a `click` with an
  empty `PointerType` and often no coordinates, so don't depend on either in `click`.

### How events are delegated

Common bubbling events (`click`, `input`, `change`, `keydown`, `submit`, pointer/mouse up/down,
`focusin`/`focusout`, …) are delegated: `dom.mjs` has one listener per event type on `document`
and walks up from the target. `StopPropagation` stops that walk. Because the delegated handler
runs at the document, a native listener you add yourself on an ancestor runs **before** it.
Other events (`blur`, `focus`, `scroll`, `mouseenter`, …) get a listener on the element.

## Bind an input to a signal

`Bind` keeps an input and a signal in sync both ways. Place it with `Spread`:

```csharp
var name = new Signal<string>("");
var done = new Signal<bool>(false);

Input(Placeholder("Name"), Spread(Bind(name)))
Input(Type("checkbox"), Spread(Bind(done)))
```

`Bind` returns the `value` (or `checked`) property plus the matching listener. It takes a
`Signal<string>` or `Signal<bool>`, or a form `Field` (see [Forms](forms.md)).

## Conditionals and lists

`When` shows content while a condition is true. `Each` renders one row per item of a list:

```csharp
When(() => user.Value is null,
     () => P("Signed out"),
     () => P("Hello ", Text(() => user.Value!.Name)))   // the else branch is optional

Ul(Each(items, i => i.Id, item =>
    Li(Class(() => item.Done.Value ? "todo done" : "todo"),
       Label(Input(Type("checkbox"), Spread(Bind(item.Done))), " ", item.Title),
       Button(OnClick(() => Remove(item)), "×"))))
```

`When`:

- It rebuilds only when the condition flips, not each time a signal in it changes.
- The shown branch gets its own scope and is disposed when it is hidden.

`Each(items, key, render)`:

- `items` is a `Func<IReadOnlyList<T>>` or an `IReadOnlySignal<IReadOnlyList<T>>`.
- Rows are keyed: a row is built once per key. When the list is reordered, rows are moved, not
  rebuilt (a longest-increasing-subsequence diff gives the minimum number of moves).
- Put per-row state that changes in signals on the item (`item.Done`).
- To change the list, assign a new list (`items.Value = newList`), or mutate it and call
  `items.Touch()`.
- A row shows its key's item. If a new list has a different item for a key that stays (another
  object, or for a value type or a string a value that is not equal), that row is disposed and
  rendered again for the new item, in the same place, and its local state starts over. Keep the
  same object to keep the row; an equal string counts as the same item.

### Exit animations

Add `.AnimateExit()` to `When(…)` or `Each(…)` to let removed content animate out before it
leaves the DOM. In templates, write `@if (…) animate-exit` or `@foreach (…) animate-exit`. The
animation itself is plain CSS:

```css
.toast { transition: opacity .2s, translate .2s; }
@starting-style { .toast { opacity: 0; translate: 0 8px; } }      /* entering */
.toast[data-state=closed] { animation: fade-out .2s forwards; }   /* leaving */
@keyframes fade-out { to { opacity: 0; } }
@media (prefers-reduced-motion: reduce) {                          /* users who asked for less motion */
  .toast, .toast[data-state=closed] { transition: none; animation: none; }
}
```

How it works:

- Shown content and new rows get `data-state="open"` on their root element.
- When a branch is hidden or a row removed, its root element gets `data-state="closed"` and
  `inert`. It is removed once its CSS animations and transitions, and those of its descendants,
  have finished. With none, it is removed at once. So turning them off under
  `prefers-reduced-motion: reduce`, as above, removes the content at once for users who asked for
  less motion.
- The C# side is done with the content at once: its scope is disposed, and a new branch or row can
  render beside it while it fades.
- A row that is rebuilt for a new item (see above) does not animate.

A `<dialog>` or `popover` element needs no `AnimateExit`: it stays in the DOM. Animate it with
`transition-behavior: allow-discrete` on `display` and `overlay`:

```css
dialog { opacity: 0; transition: opacity .2s, display .2s allow-discrete, overlay .2s allow-discrete; }
dialog[open] { opacity: 1; }
@starting-style { dialog[open] { opacity: 0; } }
```

## Choose a component at run time

`DynamicComponent` shows the component that a factory returns, and swaps it when the factory
changes:

```csharp
DynamicComponent(() => editing.Value ? Editor : Viewer, Class("pane"))

Component Editor() => new DocEditor { Doc = doc };
Component Viewer() => new DocViewer { Doc = doc };
```

- It builds a new component only when the returned `Func<Component>` changes. Delegates compare
  by method and target, so a method group, or a lambda that captures nothing or only `this`, keeps
  the component when the outer lambda runs again for another reason.
- The old component is disposed. A null factory shows nothing.
- The arguments after the factory go to each component's `Attributes`, as on a tag (see
  [Accept attributes from the caller](#accept-attributes-from-the-caller)).

In templates: `<DynamicComponent Component="@(…)" class="pane" />`; see
[Dynamic components](templates.md#dynamic-components).

## Keep tabs and wizard steps

`When` disposes a branch when it goes. `KeepAlive` shows the content for a key and keeps the content
of earlier keys, with its state and elements, for when the key comes back:

```csharp
KeepAlive(() => tab.Value, name => TabPage(name), max: 5)
```

```razor
<KeepAlive key="@tab.Value" context="name" max="5">
    <TabPage Name="@name" />
</KeepAlive>
```

- `max` (10 unless you set it) limits the contents put aside. Past it, the one shown longest ago is
  disposed. All of them go with the component around the `KeepAlive`.
- In a template, `key` must be an `@` expression, the content must have exactly one root node, and
  the `<KeepAlive>` can't be the only content of a template or block. `context` names the key inside
  the content.
- While put aside, the content follows the rules of [kept
  pages](routing.md#keep-a-page-while-another-is-shown): it is out of the document, its effects wait,
  and `OnActivated`, `OnDeactivated` and `RefreshIf` work in it.
- A `BeforeLeave` guard in a tab asks when the user leaves the page, also while the tab is hidden:
  what they typed there would be lost.
- When a user signs out, take away the component around the `KeepAlive`. `RemoveKeptPages` removes
  pages only.

## Static templates (fast rows)

Use a `Template` for markup that is created many times, such as list rows or cards. `Div(…)`,
`Td(…)` and the other element methods send one op (one DOM instruction) per element, attribute
and text. A `Template` parses the static HTML once and clones it, so creating a row costs one op
plus one per hole (a place you fill in) instead of one per node:

```csharp
static readonly Template RowTemplate = new(
    "<tr><td class=\"col-md-1\"><!--$--></td>" +
    "<td class=\"col-md-4\"><a $><!--$--></a></td>" +
    "<td><a $><span class=\"remove\">×</span></a></td><!--@--></tr>");

Node Row(Item item) => RowTemplate.Clone()
    .With(0, Class(() => selected.Value == item.Id ? "danger" : null))   // hole 0 = root
    .Text(1, item.Id.ToString())                                          // <!--$-->
    .With(2, OnClick(() => Select(item)))                                // <a $>
    .Text(3, () => item.Label.Value)                                     // reactive text
    .With(4, OnClick(() => Remove(item)))
    .With(5, When(() => item.Open.Value, () => Td("details")))          // <!--@-->
    .Root;
```

`.nwui` templates do this for you.

Holes are numbered in document order. The root element is always hole 0:

| Marker | Hole | Fill with |
|---|---|---|
| root element, or an element with a bare `$` attribute | element | `With(i, attrs, events, children…)`, `Ref(i, out el)`, `Element(i)` |
| `<!--$-->` | text node | `Text(i, "…")`, `Text(i, () => …)`, `Text(i, () => number)` |
| `<!--@-->` | insertion point | `With(i, …)`: content is inserted before the marker (`When`, `Each`, components, nodes) |

Rules:

- The HTML must have one root element.
- Whitespace-only text that contains a line break is dropped, as in templates.
- The template is sent to the browser once and then cloned with `cloneNode`.
- Markup that is cloned into an `<svg>`, such as a row of circles, is SVG content. Create it with
  `Template.Svg("<circle $ r=\"1\"></circle>")`, so its elements are SVG elements.

## Props

A component's public properties are its props: the values a parent passes in. A plain property is
read once, when the parent builds:

```csharp
public sealed class Badge : Component
{
    public string Label { get; set; } = "";
    protected override Node Build() => Span(Class("badge"), Label);
}

Div(new Badge { Label = "new" })
```

### Follow a value that changes with `Prop<T>`

For a value the child should follow, use `Prop<T>`. It holds either a fixed value or a getter.
Reading `.Value` inside a reactive context tracks whatever the getter reads:

```csharp
public sealed class ProgressBar : Component
{
    public Prop<int> Value { get; set; } = 0;
    public Prop<int> Max { get; set; } = 100;

    protected override Node Build() =>
        Div(Class("progress"),
            Span(Text(() => Value.Value.ToString() + " / " + Max.Value.ToString())));
}

new ProgressBar { Value = done }                          // Signal<int> or Computed<int>
new ProgressBar { Value = new(() => done.Value * 10) }    // any expression
new ProgressBar { Value = 3 }                             // a fixed value
```

Read `Value.Value` inside `Text(() => …)` or another reactive call. Read directly in `Build()`,
it gives a snapshot, because `Build` is untracked.

### Share state both ways

For two-way state, pass the `Signal<T>` itself, so parent and child read and write the same
signal: `public Signal<int> Count { get; set; } = new(0);`.

## Child content (slots)

A `Slot` is content the parent supplies and the child places:

```csharp
public sealed class Card : Component
{
    public Slot? Actions { get; set; }
    public Slot? ChildContent { get; set; }

    protected override Node Build() =>
        Section(Class("card"),
            Div(Class("actions"), Actions),     // an unset slot renders nothing
            Div(Class("body"), ChildContent));
}

new Card
{
    Actions = new Slot(() => Button(OnClick(Reset), "Reset")),
    ChildContent = new Slot(() => P("Body ", Text(count))),
}
```

The slot is built where the child places it. So it lives in the child's scope (and is disposed
with it), but it still reads the parent's signals.

### Read the text of a slot

A component that needs the text of plain-text content, as a select shows the chosen option's
text, marks the slot `[SlotText]` and reads `Slot.Text`:

```csharp
public sealed class Option : Component
{
    [SlotText] public Slot? ChildContent { get; set; }

    protected override Node Build() => Span(ChildContent?.Text ?? "(rich content)");
}
```

A template then passes content that is only text (`<Option>France</Option>`) as
`new Slot("France")`, and `Text` is `"France"` while building and on the server. For other
content it is null. Slots without the attribute keep the usual form.

### Pass a value to a slot

A `Slot<T>` takes an argument, for per-item content such as table cells. Place it with
`slot.With(arg)`; in a template, `@render(slot, arg)`:

```csharp
public Slot<Person>? Cell { get; set; }

Td(Cell?.With(person))

new Table { Cell = new(p => Span(p.Name)) }
```

## Group content with `Spread`

`Spread(params Content[])` groups several pieces of content into one. Use it for helpers that
return attributes plus listeners (`Bind` is one):

```csharp
static Content Tooltip(string text) => Spread(Attr("title", text), Attr("aria-label", text));
```

## Attributes

Every component has `Attributes`, a `Content[]` of extra attributes and listeners from the caller.
This lets a `MyButton` component take `class`, `aria-label` or a click handler without a property
for each.

### Accept attributes from the caller

Apply `Attributes` to an element with `Splat`:

```csharp
protected override Node Build() =>
    Button(Attr("type", "button"), Splat(Attributes, baseClass: "btn"), Text(() => Label.Value));
```

The caller sets them like any other property:

```csharp
new MyButton { Label = label, Attributes = [Class("wide"), Attr("aria-label", "Save"), OnClick(Save)] }
```

- `Splat` joins `class` and `style` with the base value you give it. The base value is applied
  even when the caller passes no `class` or `style`.
- It attaches a fresh listener each time it is applied.
- In templates, the lowercase or dashed attributes and `@on…` handlers on a component's tag fill
  `Attributes`; see [Attribute splatting](templates.md#attribute-splatting).

## Building component libraries

The core has no dialog, popover or select. It has the pieces to build them in a separate library:
`NwUi.Primitives` is one, and `samples/Primitives` shows it. For a step-by-step guide, see
[Building a headless library](headless-libraries.md).

### Call DOM methods

Open a `<dialog>` from an effect:

```csharp
var dialog = El("dialog", On("close", () => open.Value = false), content);
new Effect(() => { if (open.Value) dialog.ShowModal(); else dialog.Close(); });
```

- `Element.Call(method, args…)` calls a method on the DOM element with string arguments, after
  the pending DOM updates.
- Helpers: `ShowModal()`, `Show()`, `Close(returnValue)`, `ShowPopover()`, `HidePopover()`,
  `TogglePopover()`, `Focus()`, `Blur()`, `Select()` and `ScrollIntoView(block)`.
- Call them from an event handler, an effect or `OnMount`.
- `showModal()` needs the element in the document. If the dialog can start open, wait for
  `OnMount` first (see `src/NetWasm.UI.Primitives/Dialog.cs`).
- For anything else, such as a JS library, `BrowserDom.GetHandle(element)` (in
  `NetWasm.UI.Browser`) returns the element as a `JSObject`.

### Listen on the document or window

`OnDocument(event, handler, flags, within)` and `OnWindow(…)` listen outside the component. Add
them inside an effect to listen only while a panel is open:

```csharp
new Effect(() =>
{
    if (!open.Value) return;
    OnDocument("pointerdown", e => { if (!e.Inside) open.Value = false; }, within: panel);
    OnDocument("keydown", e => { if (e.Key == "Escape") { open.Value = false; trigger.Focus(); } });
});
```

- With `within`, the handler gets `e.Inside` (the target is inside that element) and
  `e.RelatedInside`.
- The handler looks up `Use` and `Inject` from the component that added it, also when it was
  added from an effect, `OnMount` or an event handler.
- `OnResize(element, rect => …)` observes an element's size and is removed the same way. The
  browser measures the rect once per observation, before any handler runs, so several handlers on
  one element get the same one even if an earlier handler changed the layout. Call `GetRect()` for
  the size at that moment.

When the listener is removed:

| Added from | Removed with |
|---|---|
| building a component, or `OnMount` | the component or `@if` branch that added it |
| an effect | the next run of the effect, or the effect itself |
| an event handler | the handler's component (or `@foreach` row), not the `@if` branch the handler's element is in |
| outside any component, effect or handler | never; dispose it yourself |

`OnFormReset(control, …)`, which tells a control that its form was reset, is removed the same way; see
[Follow a form reset](forms.md#follow-a-form-reset).

So an "Edit" button that hides itself and listens for a click outside the editor keeps that
listener. Each call returns an `IDisposable`: dispose it to remove the listener sooner, for
example when a popover opened by a click closes again.

### Follow one pointer

A slider, a split pane or a drag handle follows the pointer that pressed it, also when it leaves the
element. Capture that pointer on `pointerdown`:

```csharp
int? drag = null;
Element thumb = null!;
thumb = Div(Style("touch-action: none"),
    On("pointerdown", e =>
    {
        if (drag is not null || e.Button != 0) return;   // a second finger doesn't take over
        drag = e.PointerId;
        thumb.SetPointerCapture(e.PointerId);
    }),
    On("pointermove", e => { if (e.PointerId == drag) MoveTo(e.ClientX); }),
    On("lostpointercapture", e => { if (e.PointerId == drag) drag = null; }));
```

- `e.PointerId` tells the pointers apart. It is -1 for an event without a pointer; 0 is a real one.
  Read it during the handler only, like the other live members. The number itself can be kept.
- `SetPointerCapture` must come before any `await`. The browser refuses a pointer that is no longer
  down, with an error in the console.
- The browser ends the capture on `pointerup` and `pointercancel`. `lostpointercapture` comes however
  it ends, so clean up there. `ReleasePointerCapture` ends it sooner, for example on Escape.
- `thumb.HasPointerCapture(id)` tells whether an element holds a pointer, for code that doesn't keep
  track of the drag itself. It follows the rules of [the other DOM reads](#read-the-dom).
- When the element can be removed during a drag, end the drag from the document too: listen with
  `OnDocument` for `lostpointercapture`, `pointerup` and `pointercancel`. The first goes to the document
  when the element is gone. A capture takes effect only at the pointer's next event, and when the
  element goes before that, Chromium and Firefox don't send `lostpointercapture` at all (WebKit does).
- Without `touch-action: none` (or `pan-y`, for a horizontal slider), a finger scrolls the page and
  the browser cancels the pointer.

### Read and move the caret

`input.GetSelectionRange()` gives the selection of an `<input>` or `<textarea>` (`Start` and `End`,
the same number for a caret), and `SetSelectionRange(start, end)` changes it. For example, Backspace
removes the last chip only when there is nothing before the caret:

```csharp
OnKeyDown(e =>
{
    if (e.Key == "Backspace" && input.GetSelectionRange() is { Start: 0, End: 0 }) RemoveLastChip();
})
```

A new value moves the caret to its end. A masked field that formats what the user types puts it back
once the new value is in the field:

```csharp
OnInput(e =>
{
    if (e.IsComposing) return;                          // an input method is still at work
    var caret = input.GetSelectionRange()?.Start ?? e.Value.Length;
    var (text, at) = Format(e.Value, caret);
    masked.Value = e.Value;                             // what the field holds now, so a rejected
    masked.Value = text;                                // character is taken out again too
    Scheduler.AfterFlush(() => input.SetSelectionRange(at, at));
})
```

- The numbers are indexes into the C# string.
- Input types without a selection (`number`, `email`, `date`…) and other elements give `null`.
  `SetSelectionRange` on one only logs an error in the console. For a masked number, use
  `type="text"` with `inputmode="numeric"`.
- `IsBackward` is true when the user selected from the end to the start. `SetSelectionRange(range)`
  puts a `SelectionRange` back with its direction.
- `GetSelectionRange` follows the rules of [the other DOM reads](#read-the-dom). It is not tied to
  an event, so it also works after an `await`.

### Read and select text on the page

Text outside fields has one selection for the whole page. `SelectedText()` gives its text, and
`element.GetTextSelection()` the part inside one element, or `null` when none of it is. For example, a
"Quote" button that appears when the reader selects part of an article:

```csharp
OnDocument("selectionchange", _ =>
    quote.Value = article.GetTextSelection() is { IsCollapsed: false } ? SelectedText() : "");
```

- The numbers are indexes into the element's `textContent`, across the elements inside it. A line
  break between blocks or from a `<br>` isn't part of that text.
- `element.SetTextSelection(start, end)` selects text. In a `contenteditable`, call
  `element.Focus()` first; the same number twice puts the caret there.
- Pressing the mouse on a button can clear the selection. Give a toolbar's buttons
  `On("mousedown", _ => { }, ListenerFlags.PreventDefault)`, so they leave it alone.
- They follow the rules of [the other DOM reads](#read-the-dom).

### Read the DOM

`element.GetRect()`, `element.GetText()`, `element.GetSelectionRange()`,
`element.GetTextSelection()`, `element.HasPointerCapture(id)`, `element.Contains(other)`,
`element.HasFocus()`, `SelectedText()`, `ActiveElementId()` and `Viewport()` read the live DOM
synchronously. They apply the pending DOM updates first.

- `GetText()` is the text a person reads, as typeahead needs it: the `textContent` without the
  text of `aria-hidden="true"` elements in any case (icons, check marks), with each run of white
  space made one space and the ends trimmed.
- Call them from event handlers or `OnMount`.
- They throw while building or inside an effect, because a read would make the effect depend on
  layout.
- Under a host without reads (for example the prerenderer's) they throw `NotSupportedException`;
  prerendering returns zeros.

`DocumentOrder(nodeIds, order)` follows the same rules. It puts the indices of the node ids
(`element.Id`) in `order`, in the order the nodes are in the DOM. A component whose parts register
as they are built calls it before the arrow keys move, so a keyed `@foreach` that moved them, or an
`@if` that added one, doesn't change where the keys go. A host that cannot tell (the server) keeps
the order given instead of throwing.

### Move focus

- `element.FocusFirst()` and `FocusLast()` focus the first or last tabbable element inside
  `element` (the element itself when there is none). They skip disabled, hidden, `inert`,
  invisible and `tabindex="-1"` elements. They run after the pending DOM updates, so call them
  from `OnMount` to focus a panel that was just rendered.
- `Html.Focus(id)` focuses an element by the id that `ActiveElementId()` returned, to give focus
  back when a panel closes.
- For a modal, use `<dialog>.showModal()`, which traps and restores focus natively.
- A focus scope with a trap, and roving tabindex, are library components built on these; see
  `NwUi.Primitives` (`FocusScope`, `RovingFocus`, `Typeahead`).

### Copy and paste text

The `NetWasm.Browser` package has the clipboard. Add it (`dotnet add package NetWasm.Browser`) and
write the text from a click handler:

```csharp
using NetWasm.Browser;

Button(Type("button"), Text(() => copied.Value ? "Copied" : "Copy"), OnClick(async () =>
{
    try
    {
        await Clipboard.SetTextAsync(code);
        copied.Value = true;
    }
    catch (UnauthorizedAccessException)   // the browser or the user refused
    {
        copied.Value = false;
    }
}))
```

- Call the clipboard first in the handler. After another `await`, such as a request, the browser may
  no longer see the call as part of the click and refuse it.
- It needs HTTPS or localhost. Elsewhere `Clipboard.IsSupported` is `false` and the calls throw
  `PlatformNotSupportedException`, so leave the button out there.
- To handle a paste into a field, listen for `paste` and read `DomEvent.ClipboardText`
  ([Cancel or read the live event](#cancel-or-read-the-live-event)): the browser asks the user
  nothing. `Clipboard.GetTextAsync()` is for a Paste button, and the browser may ask first.
- What is pasted is untrusted, however it is read; see
  [Things to keep in mind](#things-to-keep-in-mind).
- To unit test a component that copies, let it take an `IClipboard`. Pass `Clipboard.Default` in the
  app, and `FakeClipboard` from the `NetWasm.Browser.Testing` package in the test.

The package also copies HTML and images. See
[its README](https://github.com/zion-sati/NetWasm.Libraries/blob/main/src/NetWasm.Browser/README.md#clipboard).

### Render elsewhere with a portal

`Portal(target, content…)` (or `<Portal Target="body">…</Portal>` in a template) renders content
at the end of the element that matches the CSS selector `target`. The content goes inside a
`<div data-nwui-portal style="display:contents">`.

- Use it for toasts and menus that must escape `overflow: hidden` or a stacking context.
- The content still belongs to the component: context, listeners, cleanup and error boundaries
  work as usual, and it is removed with the component.
- A modal `<dialog>` and a `popover` element already render in the top layer and need no portal.

### Generate unique ids

`UseId(prefix)` returns an id that is unique in the app (`"nw7"`), for `aria-labelledby`,
`aria-controls` and `for`. Ids come from a counter, so the same tree built in the same order (as
prerendering and the client do) gets the same ids.

### Delay an action

`After(milliseconds, action)` runs `action` once, later. Dispose the result to cancel it. It is
cancelled with the component or effect run that started it. Combined with `e.PointerType`, it
gives a tooltip's open delay or a menu's hover intent. See [Timers](reactivity.md#timers).

### Generic components

For `@typeparam`, `Slot<T>`, `context=` and `@bind-Prop`, see
[Generic components and slots with parameters](templates.md#generic-components-and-slots-with-parameters).

## Examples

- `samples/Counter/Components` builds the same room UI twice: once as a template
  (`RoomRazor.nwui`) and once in C# (`RoomCode.cs`). Both use a template component with slots
  (`Panel.nwui`), one with `@prop` and two-way binding (`Stepper.nwui`) and a C# component with
  `Prop<T>` (`ProgressBar.cs`).
- The [attribute splatting example](https://netui.dev/examples/splatting/)
  (`site/Site.App/Demos/SplatDemo.nwui`) has a button component that takes `class`, `type`,
  `disabled`, `aria-*` and `@onclick` from its tag, an icon button that forwards them with
  `@attributes`, and a text field that takes `placeholder` and `@onkeydown`.
