# Reactivity

State lives in signals. A signal is a value that remembers who read it. When you write it, only the
code that read it runs again: a text node, an attribute, a list. There is no virtual DOM and no
component re-render.

```csharp
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

public sealed class Counter : Component
{
    protected override Node Build()
    {
        var count = new Signal<int>(0);
        return Button(OnClick(() => count.Value++), Text(() => "Clicked " + count.Value.ToString() + " times"));
    }
}
```

`Build` runs once. Each click writes `count`, and only the `Text` node updates.

A read subscribes only inside a *reactive context*: a lambda passed to an element helper (`Text`,
`Class`, `When`, `Each`), a `Computed` or an `Effect`. Each of these belongs to a *scope* that cleans
it up; see [Scopes and ownership](#scopes-and-ownership).

## Store state in a signal

```csharp
var count = new Signal<int>(0);

count.Value++;              // read and write
var now = count.Peek();     // read without subscribing
count.Update(c => c * 2);   // write a value computed from the current one
```

A write that does not change the value notifies nobody. Values are compared with
`EqualityComparer<T>.Default`, or with a comparer you pass:

```csharp
var name = new Signal<string>("", StringComparer.OrdinalIgnoreCase);
```

A signal does not see changes inside its value. After you mutate a list in place, call `Touch()`
to notify readers:

```csharp
items.Value.Add(item);
items.Touch();
```

## Reactive properties

`[Reactive]` turns a `partial` property into a signal, so you read and write it like a plain
property:

```csharp
public partial class CounterStore
{
    [Reactive] public partial int Count { get; set; }
    [Reactive("Ada")] public partial string Name { get; private set; }
}

store.Count++;              // a signal write
Text(() => store.Count)     // a signal read, so it updates
Text(store.CountSignal)     // the signal itself
```

The source generator writes the property and a private `Signal<T>` field behind it, with the same
equality rules as `Signal<T>`. It also adds a `NameSignal` property for APIs that take a signal,
such as `Text(signal)`, form bindings or a component's `Signal<T>` prop. When the setter is more
restricted than the property (`private set`), `NameSignal` is an `IReadOnlySignal<T>`.

In a template, `@bind` takes the property's own name and binds the signal behind it, so you don't
need `NameSignal` there:

```html
<input @bind="Draft" />
@foreach (var item in Items)
{
    <input type="checkbox" @bind="item.Done" />
}

@code {
    [Reactive("")] public partial string Draft { get; set; }
}
```

With an object that may be null, bind through `?.`: `@bind="Selected?.Name"`. While `Selected` is null the
input is empty and typing does nothing, and it follows `Selected` when that changes. A property with a
`private set` can be bound in its own component's template, as only the component can set it; anywhere
else that is the error `NWUI006`.

The property has to be declared in the same project. For one from a referenced project or package, bind
its signal: `@bind="item.DoneSignal"`.

- It works in C# files and in `@code` blocks of `.nwui` templates. In a template, `@Count` reads it.
- The property and every class around it must be `partial`, with `{ get; set; }` and no body.
  `static` properties and record classes work; structs do not. Other cases are build error
  `NWUI020` (C#) or `NWUI002` (templates).
- The initial value is `default` or a constant in the attribute: a number, string, `bool`, `char`
  or enum value. For anything else, such as a list, use a `Signal<T>` field. Setting the value in
  the constructor also works, but then [dev reloads](../CONTRIBUTING.md#live-reload-not-hot-reload)
  no longer keep it.
- Passing a lambda (`Text(() => Count)`) allocates one more closure per binding than passing the
  signal (`Text(CountSignal)`). In large lists, pass the signal.
- In-place changes to a mutable value are not seen, just as with `Signal<T>`: replace the value,
  or call `CountSignal.Touch()`.
- It needs C# 13 or later (the default with the .NET 10 and 11 SDKs). The attribute is not kept in
  the compiled app.

### Reactive classes

`[Reactive]` on a `partial` class makes every `partial` property of it reactive, as if each had
`[Reactive]`. A model of several levels is then reactive all the way down, and each binding
re-runs only for the property it reads:

```csharp
[Reactive]
public partial class Todo
{
    public partial string Title { get; set; }
    public partial bool Done { get; set; }
    public partial Address Home { get; set; }          // another [Reactive] class: tracked per property
    public partial SignalList<string> Tags { get; }    // created for you; adding and removing is seen
    [Reactive(5)] public partial int Priority { get; set; }
    [NotReactive] public partial string? Draft { get; set; }   // a plain field: not tracked
    [Computed] public partial int TagCount { get; }
    private int ComputeTagCount() => Tags.Count;

    public void Toggle() => Done = !Done;              // methods write through the setters
}
```

- Each property gets its `NameSignal`, as with `[Reactive]` on the property. A property with its own
  `[Reactive]` (for an initial value) or `[Computed]` keeps that; `[NotReactive]` keeps one plain.
  Properties that aren't `partial`, or that you implement yourself, are left alone.
- A property typed `SignalList<T>` or `SignalDictionary<TKey, TValue>` gets one created behind it
  (`{ get; }`, or `{ get; set; }` where assigning copies the items into the same collection, so the
  loops and readers that hold it stay subscribed).
  [SignalList](#update-a-long-list-row-by-row-with-signallist) and
  [SignalDictionary](#track-a-dictionary-per-key-with-signaldictionary) show what their readers
  re-run for. The same works for
  `[Reactive]` on a getter-only `SignalList<T>` or `SignalDictionary<TKey, TValue>` property of any
  class. The property can't be nullable (error `NWUI020`): it always has its collection, so empty it
  with `Clear()`.
- A collection that can change in place in another type (`List<T>`, `IList<T>`, `Dictionary<,>`, an
  array, a `HashSet<T>` …) is warning `NWUI021`: replacing it is seen, but adding, removing or
  setting items is not. Declare it as `SignalList<T>` or `SignalDictionary<TKey, TValue>`. Read-only
  types (`IReadOnlyList<T>`, `IEnumerable<T>` …) are plain signals, replaced whole.
- Classes only. A record compares by value, and the signals behind its properties would make two
  equal records unequal; a struct's copies would share its signals. Both are error `NWUI020`, as is
  a class (or a class around it) that isn't `partial`, or a property shape that can't be
  implemented (mark it `[NotReactive]` to keep it plain).
- To send a model as JSON, use a `JsonSerializerContext`: it writes the properties you declared.
  `JsonSerializer` with reflection writes the generated ones too
  (`{"Title":"t","TitleSignal":{"Value":"t"}}`).
- In C# files and in a `.nwui` file's `@code` block, at any depth. In `@code`, collection types are
  recognized by name (`SignalList<T>`, `List<T>` …), so an app type with one of those names is
  taken for it. Only what is marked is implemented there too: a `partial` property of the
  component without `[Reactive]` stays yours to implement.

For a type you can't make `partial` (a DTO from a package, or a contracts project shared with the
server), [edit models](reactive-models.md) generate a reactive, editable copy with change tracking.

`samples/Board` puts these together: lanes and cards are `[Reactive]` classes in a template's
`@code`, their cards a `SignalList<Card>`, the counts `[Computed]`, and the editor works on an edit
model of the card. The site's examples page shows a smaller version (Reactive models).

## Derive a value with Computed

```csharp
var doubled = new Computed<int>(() => count.Value * 2);
Text(doubled)
```

A `Computed` caches a value derived from other signals. It recomputes only when it is read and one
of its dependencies actually changed, at most once per change.

How it works: a change only marks the `Computed` (and everything below it) stale. Reading it
recomputes it. As a result:

- In a diamond (`a → b, c → d`), `d` recomputes once.
- A `Computed` nobody reads is not recomputed.
- A `Computed` whose value didn't change stops propagation. An effect behind it is queued and then
  skipped without running.

### Cache a property with [Computed]

`[Computed]` gives a property the same cache. Declare it `partial` with no body, and put the
formula in a method named `Compute` plus the property's name. A generator writes the property:

```csharp
public sealed partial class Board : Component
{
    [Computed] public partial int DoneCount { get; }

    private int ComputeDoneCount() => Cards.Count(c => c.Done);
}
```

Every binding that reads `DoneCount` shares one computation per change. A read that finds the
cache allocates nothing.

- The type must be a `partial` class. In a struct or a record, a copy would share the original's
  cache, and an interface can't hold it. These cases are build error `NWUI024`, as are a property
  with a body or a setter, a `static` property and a missing `Compute` method.
- The generated part keeps the property's modifiers, so it can be `virtual`, `override`, `sealed`
  or `new`.
- A plain expression property (`public int DoneCount => …`) is already reactive, recomputed on each
  read. Use `[Computed]` for a value that is costly or read in many places.
- It works in C# files and in a `.nwui` file's `@code` block, in the same form, on the component
  or on a class declared in the block at any depth. In `@code` the `ComputeX()` method must be in
  the same declaration as the property (the template compiler looks for it there); other shapes
  are build error `NWUI024` there too.

In a component, the cache belongs to the component and is disposed with it. So a `[Computed]` that
reads an app store or a context value doesn't keep the component alive after it is removed. Read
before the component is built or after it is removed, the formula is worked out on each read.

In another class, nothing disposes the cache. It stays subscribed to what the formula reads, so a
longer-lived signal it reads (an app store) keeps the object alive as long as the signal lives. In
that case, put the property on a component, or keep a `Computed<T>` that an owner disposes.

## Run code when something changes

A template shows reactive values and updates by itself. Sometimes a change must also *do* something:
save a setting, start a timer, move something on a map. There are two ways to say so:

| | `Effect` | `Watch` |
|---|---|---|
| In words | "do this now, and again whenever anything it uses changes" | "when this value changes, do that" |
| Follows | every reactive value the code reads | only the value you name |
| Runs at the start | yes | no, only after a change |
| Gets the old value | no | yes |
| In a template's `@code` | `[Effect]` on a method | `[Watch(nameof(Member))]` on a method |

Often you need neither:

- To show a value, write it in the template: `@Count`. It updates by itself.
- To work a value out from others, use a property or a [`Computed`](#derive-a-value-with-computed).
  Don't set one signal from an effect that reads another.
- To do something when the user clicks or types, do it in the event handler.

### Run it now and after each change with Effect

Think of a spreadsheet: a cell with `=A1+B1` is worked out again when `A1` changes, and nobody has to
say so. An effect is that for code that does something:

```razor
<p>@Count</p>

@code {
    [Reactive] public partial int Count { get; set; }

    [Effect]
    private void LogCount() => Console.WriteLine("Count is " + Count);
}
```

1. The method runs once when the component is built, right after `OnInit`.
2. While it runs, the library notes every reactive value it reads: here `Count`.
3. When one of them changes, it runs again, and notes again what it reads.
4. When the component goes, it stops.

It also runs when the page is [rendered on the server](ssr.md) or prerendered, once and
without a browser. Put what only a browser can do in [`OnMount`](#lifecycle).

The method takes no parameters and returns nothing. Several changes in one [batch](#batching) run it
once. Its first run is before the elements exist; for code that needs them, use
[`OnMount`](#lifecycle).

In C# code, or to follow something for a shorter time, create the effect yourself. It belongs to the
component or branch being built, and stops with it:

```csharp
new Effect(() => Console.WriteLine("count is " + count.Value.ToString()));
```

Inside an effect, `OnCleanup(() => …)` undoes what the run did: it runs before the next run and when
the effect stops.

```csharp
new Effect(() =>
{
    var socket = Connect(Room.Value);      // connects again when Room changes
    OnCleanup(() => socket.Dispose());     // after closing the old connection
});
```

To read a signal without subscribing to it, use `Peek()` instead of `Value`. The effect then
doesn't re-run when that value changes:

```csharp
new Effect(() => Console.WriteLine("count is " + count.Value.ToString() + ", step " + step.Peek().ToString()));
```

`Signal<T>`, `Computed<T>`, `Field<T>` and any `IReadOnlySignal<T>` have `Peek()`. A `Computed` that
is out of date is brought up to date first.

Handlers of an [`EventChannel<T>`](#events) also run untracked.

### Run it when one value changes with Watch

`Watch` follows one value and calls your code with the new and the old one:

```razor
@code {
    [Reactive("")] public partial string Search { get; set; }

    [Watch(nameof(Search))]
    private void OnSearch(string now, string before) => Log("searched for " + now + " after " + before);
}
```

- It isn't called for the value the component starts with, only when the value differs from the last
  one. Several changes in one [batch](#batching) are one call, and none when the value ends up as it was.
- The method takes the new and the old value, only the new one, or nothing.
- What the method reads isn't followed. It runs as an event handler does: it can write signals, and an
  exception goes to the nearest [error boundary](error-handling.md). `OnCleanup` doesn't work in it;
  use an effect for something that has to be undone.
- `nameof(Room.Selected)` follows `Selected` of `Room`. Repeat the attribute to follow more values.

- An exception from reading the value goes to the error boundary too, and the watch goes on with the next
  change.

In C# code, call `Watch` while building: it then stops with the component or branch. One created in an
event handler or in an effect belongs to nothing and goes on after the component is gone, so keep what
it returns, an `IDisposable`, and dispose it:

```csharp
Watch(count, (now, before) => Log(before, now));                    // a signal
Watch(() => Cart.Total > 100, over => { if (over) Celebrate(); });  // anything worked out from signals
```

A `SignalList` stays the same list when items are added, so watch something that differs:
`Watch(() => Items.Count, …)`. An effect that reads the list runs for each change of it.

`[Effect]` and `[Watch]` work in the `@code` of a template. In a C# file they are build error
`NWUI025`, as are a method that returns a value or takes other parameters, a function inside a method,
and `[Watch]` of a plain field, whose changes nothing can see: call `new Effect(…)` or `Watch(…)` in
`OnInit` or `Build` there. An attribute of your own called `Effect` or `Watch` keeps its meaning.

### Avoid update cycles

An effect that writes a signal it reads, directly or through other effects, re-runs until the
values stop changing. One that never settles is a cycle. Once an effect has run more than 1,000
times in one update, and the effects that queued it lead back to it, it is disposed and the rest of
the update finishes.

The error is an `InvalidOperationException` whose message starts with "Reactive update cycle
detected". It goes to the nearest `ErrorBoundary` around that effect, then to `App.OnError`. With
neither, the update rethrows it once the DOM is up to date. The page keeps working: lists and
bindings that only followed the cycle still update afterwards.

To break the loop, read a value you also write with `Peek()`.

## Highlight the selected row with Selector

A `Selector` answers "is this the selected row?" for many rows, and re-runs only the rows whose
answer changed:

```csharp
var selected = new Signal<int>(-1);
var isSelected = new Selector<int>(selected);

Each(rows, r => r.Id, row =>
    Tr(Class(() => isSelected.Is(row.Id) ? "danger" : ""), …))
```

`isSelected.Is(key)` subscribes to that key only. Changing the selection re-runs two rows instead
of all of them (like Solid's `createSelector`).

- The source can be a signal or a `Computed`.
- Several writes in one [batch](#batching) re-run only the rows of the key before and the key
  after, and none if the value ends up where it started.
- In a template `@foreach` whose row asks about its own `@key` (`isSelected.Is(row.Id)` with
  `@key="row.Id"`), the selector keeps nothing per row: when the selection moves, the list re-runs
  the rows with the old and the new key. This needs the selector's default comparer, since the list
  finds rows by their keys' own `Equals`.

## Update a long list row by row with SignalList

`SignalList<T>` is a list whose changes are reactive. A keyed `@foreach` over it updates only the
row that changed, so adding a row to a list of 10,000 costs one row:

```razor
@foreach (var todo in Todos) {
    <li @key="todo.Id">@todo.Title</li>
}

@code {
    SignalList<Todo> Todos { get; } = new();
    void Add(Todo todo) => Todos.Add(todo);
}
```

- Reading the list (`Count`, the indexer, enumerating) tracks it. Every change re-runs its readers.
- In C#, `Each(() => list, key, render)` does the same as the `@foreach`.
- `Add`, `Insert`, `RemoveAt`, `Move` and setting an index each go to their own row: an insert
  builds one row, a removal disposes one, and a move moves one. No other key is compared.
- `Sort`, `ReplaceAll`, `Clear`, and more changes in one update than the list has items are compared
  once by key instead, as a plain list is. An item changed in place in such an update needs `Touch(index)`,
  also when it was removed and inserted again.
- Many inserts, removals or moves far from the end of a long list in one update are compared once too, as
  each would shift the rows after it. An update that also inserts an item it removed, or has a `Touch(index)`, is
  applied one by one as before, so those rows show what changed in them.
- An item you change in place is not seen, unless it is reactive itself. Call `Touch(index)`, as
  `Signal.Touch()` does for a signal: that row binds or renders again.
- Keep the type `SignalList<T>` up to the `@foreach` or `Each`, also in a component's parameter. Typed as
  `IReadOnlyList<T>` (a parameter, or `condition ? signalList : other`), it shows its first items and then
  doesn't update.

Lists over anything else work as before, and an app that never uses `SignalList` doesn't include it.

## Track a dictionary per key with SignalDictionary

`SignalDictionary<TKey, TValue>` is a dictionary that tracks per key: `settings["theme"]` re-runs
only when `"theme"` is set or removed.

- `Count` and `Keys` re-run when a key is added or removed, not when a value changes.
- `Values` and enumerating re-run on every change.
- String keys compare ordinally unless you pass a comparer.
- A key's tracking is dropped when nothing reads it.
- When a value is an object you changed in place, `Touch(key)` re-runs that key's readers, as
  `Signal.Touch()` does for a signal.

### Render a SignalDictionary in a list

A `@foreach` takes a list, so loop over the keys and read each value in the row:

```razor
@foreach (var key in Settings.Keys.ToList()) {
    <li @key="key">@key: @Settings[key]</li>
}
```

A value change updates that row only, since the loop reads `Keys`, which a value change leaves
alone. Adding or removing a key updates the list. `ReplaceAll` does both in one update.

- A removed key's row is dropped before its binding would read the missing key. If a key can be
  changed and removed in the same update, read it with `TryGetValue` in the row, since its binding
  is then already queued.
- The same goes for a key read under a check of another key. `@if (S.ContainsKey("user")) { @S["name"] }`
  can throw when a `ReplaceAll` or `Clear` removes both keys, since the indexer can read `"name"`
  before the `@if` hides its block. Read it with `TryGetValue` in the block:
  `@if (S.ContainsKey("user")) { @(S.TryGetValue("name", out var name) ? name : "") }`. Or
  read it in the condition, whose variables the block can use:
  `@if (S.TryGetValue("name", out var name)) { @name }`.
- The rows follow the dictionary's order, which .NET doesn't define once a key has been removed.
  `ReplaceAll` doesn't take the order of the entries it's given either: keys already there stay in
  place and new ones are added, so replacing `c, a` with `a, b, c` gives `c, a, b`. For a fixed
  order, sort the keys: `@foreach (var key in Settings.Keys.Order().ToList())`.

## Batching

Group several writes so that effects and the DOM update run once:

```csharp
Scheduler.Batch(() =>
{
    first.Value = "Ada";
    last.Value = "Lovelace";
});
```

Event handlers already run in a batch. You need `Scheduler.Batch` elsewhere: timers you start
yourself, JS callbacks.

After the outermost batch, the scheduler runs the queued effects and the renderer sends **one**
binary op batch to the browser. `Scheduler.Flush()` forces this outside a batch.

## Scopes and ownership

A `Scope` owns reactive things. Every effect, computed and component is registered with the
current scope, and disposing the scope disposes everything it owns. Components, `When` branches,
`Each` rows and routed pages each get their own scope, so hiding a branch or removing a row tears
down its effects and DOM listeners.

You only need `Scope` directly when you create reactive things outside a component, for example
in tests:

```csharp
var scope = new Scope();
var node = scope.Run(() => BuildSomething());
…
scope.Dispose();
```

## Context and stores

A store is a plain class with signals. Provide it once and use it anywhere below:

```csharp
public sealed class AppState
{
    public static readonly Context<AppState> Context = new("AppState");
    public Signal<int> Count { get; } = new(0);
}

// in the root component, while building:
Provide(AppState.Context, new AppState());

// in any descendant (also inside When/Each branches and routed pages), while building:
var count = Use(AppState.Context).Count;
```

Pages are rebuilt on navigation. Keep state that should survive in a store
(see `samples/Counter/AppState.cs`), or [keep the page](routing.md#keep-a-page-while-another-is-shown).

For services looked up by type (API clients, stores shared app-wide), `Services` and `Inject<T>()`
are the shorter form of the same mechanism. See [Services and DI](services.md).

### Provide and read a context

- Contexts are keyed by the `Context<T>` instance, so there is no reflection.
- `Provide(ctx, value, () => subtree)` provides a value to one subtree only.
- `Use` throws if nothing was provided and the context has no default
  (`new Context<Theme>("Theme", Theme.Light)`). `TryUse(ctx, out var value)` returns whether a
  value was provided instead (like `TryInject`): `if (TryUse(FormGroup.Context, out var group)) …`.
- `Provide(ctx, signal)` provides a value that can change. `Use` returns its current value, so a
  reactive lambda that calls `Use` follows it. Only the provider can change it (pass the signal as
  an `IReadOnlySignal<T>`).

### Where Use works

`Use` looks up the value from the scope the code was created in. It works:

- while building;
- in reactive lambdas and effects created while building;
- in event handlers;
- in `OnMount`.

It doesn't work:

- inside a `Computed`, which belongs to no scope;
- after an `await`. Read the context first and keep it in a local;
- in an `OnCleanup` callback, which sees no handler's context (another component may be the one
  removing it);
- from a scope that has been disposed.

A callback prop (`OnPick = x => Use(Ctx)`) runs in the scope of the handler that invokes it. So
`Use` resolves from the component that raises the event, not from where the lambda was written. To
read the writer's context, call `Use` while building and capture the value in a local.

## Events

A signal holds state: subscribers see the latest value, and writing an equal value may notify no
one. For things that *happen* (a message arrived, a toast should show, a form was saved), use an
`EventChannel<T>`. Each `Publish` reaches every subscriber, also when the value equals the
previous one.

Register one channel per message type as a service, then publish and subscribe:

```csharp
// Program.cs
builder.Services.Add(new EventChannel<ChatMessage>());

// publish from anywhere, for example a SignalR callback in a service:
channel.Publish(message);

// subscribe in any component while building; it unsubscribes when the component is removed:
Inject<EventChannel<ChatMessage>>().Subscribe(m => toast.Value = m.Text);
```

Keep data that components render in signals (a store), and use a channel only for the event
itself. A service that receives server messages often does both: it updates the store and then
publishes.

For events from the server or from other browsers, [NwUi.Realtime](realtime.md) feeds the same
`EventChannel<T>`: the server publishes an `IRealtimeEvent` type and components subscribe to it as
above.

### Several events with the same message type

Services are looked up by type, so there is one `EventChannel<ChatMessage>` per scope. When two
events carry the same type (a message received and a message sent), give each event its own
message type, or group the channels in a class and register that:

```csharp
public sealed class ChatEvents
{
    public EventChannel<ChatMessage> Received { get; } = new();
    public EventChannel<ChatMessage> Sent { get; } = new();
}

Inject<ChatEvents>().Received.Subscribe(m => toast.Value = m.Text);
```

### How handlers run

- `Publish` is synchronous and fire-and-forget. Handlers run right away, in subscription order, in
  one batch, so all their signal writes reach the browser as one update.
- Handlers run untracked. Publishing from an effect does not make the effect depend on what the
  handlers read.
- A handler that throws goes to the [error boundary](error-handling.md) of the component that
  subscribed (then `App.OnError`). The other handlers still run.
- A handler runs in the scope it subscribed in (the component, or the scope of the effect or event
  handler that subscribed). `Use` and `Inject` resolve from the subscriber, never from the
  publisher. A subscription made outside any scope, in a service, sees no context.
- A handler that unsubscribes during a `Publish` is skipped; one that subscribes gets the next
  message. A `Publish` inside a handler runs its handlers right away.

### When a subscription ends

| Where you call `Subscribe` | The subscription ends |
|---|---|
| While building | With the component, `When` branch or `Each` row |
| Inside an `Effect` | Before the effect's next run |
| In an event handler | When that handler's component (or `Each` row) goes, even if the handler hid the `When` branch its element is in |
| In `OnMount` | With what called `OnMount` |
| Elsewhere, such as in a service | When you dispose the `IDisposable` that `Subscribe` returns |

## Lifecycle

Run code after the DOM is up to date with `OnMount`, and clean up with `OnCleanup`:

```csharp
protected override Node Build()
{
    var input = Input();
    OnMount(input.Focus);                    // after the browser has applied this update's DOM
    var timer = StartTimer();
    OnCleanup(() => timer.Dispose());        // when the component or branch is torn down
    return Div(input);
}
```

- `OnMount` runs once, in its own batch, after the host applied the DOM ops. It is skipped if its
  scope was disposed first.
- `OnCleanup` runs when the owning scope is disposed (or, inside an `Effect`, before each re-run).
- In a [kept page](routing.md#keep-a-page-while-another-is-shown) or [kept
  tab](components.md#keep-tabs-and-wizard-steps), `OnActivated` runs each time it is shown and
  `OnDeactivated` each time it is put aside. `OnMount` and `OnCleanup` still run once.
  Anywhere else `OnActivated` runs once, as `OnMount` does, and `OnDeactivated` never.

### Run work once per update with AfterFlush

`Scheduler.AfterFlush(action)` runs `action` once the update now under way has reached the DOM. Use
it for work done once however many events of that update asked for it: set a flag, queue one run,
and clear the flag in it.

- Each action runs in its own batch, after every effect of the update and every
  `Scheduler.Flushed` handler.
- It runs in the scope it was asked for in: `Use` and `Inject` look from there, and an exception
  goes to the nearest [error boundary](error-handling.md).
- Unlike `OnMount`, it still runs if that scope has gone by then, in the nearest one left.
- Called outside an update, it flushes: effects still waiting run first, and an error nothing else
  took is thrown from the call.
- A server render skips it, as it does `OnMount`.

### Timers

`SetInterval(tick, milliseconds)` runs `tick` repeatedly, and stops by itself when the component
or branch is torn down (like Solid's `setInterval` plus `onCleanup`):

```csharp
public sealed class CountingComponent : Component
{
    protected override Node Build()
    {
        var count = new Signal<int>(0);
        SetInterval(() => count.Value++, 1000);
        return Div(Text(() => $"Count value is {count.Value}"));
    }
}
```

- Call it while building (in templates, in `OnInit`) or inside an `Effect`. Inside an effect, the
  timer stops before the next run.
- The first tick comes after one interval, not immediately.
- Each tick is one batched update. An exception goes to the nearest
  [error boundary](error-handling.md).
- It returns an `IDisposable`. Dispose it to stop the timer early.

`After(milliseconds, action)` runs `action` once, later, as one batched update. An exception goes
to the nearest error boundary. It returns an `IDisposable`; dispose it to cancel, for example to
restart a hover delay:

```csharp
IDisposable? delay = null;
var trigger = Button("Help",
    On("pointerenter", e =>
    {
        if (e.PointerType == "touch") return;
        delay?.Dispose();
        delay = After(700, () => open.Value = true);
    }),
    On("pointerleave", _ => { delay?.Dispose(); open.Value = false; }));
```

When `After` is cancelled depends on where you start it:

- While building or inside an `Effect`: when the component or branch is torn down, or before the
  effect runs again.
- From an event handler or another timer callback: it is skipped if that handler's component (or
  `Each` row) has been removed by the time it is due. A handler that hides its own `When` branch
  still gets its timer, which then runs in the component.
- From `OnMount`: it is skipped if what called `OnMount` is gone.
- Outside a component: unlike `SetInterval`, it works there too, and belongs to nothing.

In each case you can dispose it yourself to cancel it earlier.

Both run on the browser's `setTimeout` (through `Task.Delay`). In [`TestRenderer`](testing.md)
they run on a fake clock that `AdvanceTime(ms)` moves.
