# Reactivity

State lives in signals. Reading a signal inside a reactive context subscribes to it; writing it
re-runs exactly the code that read it. There is no virtual DOM and no component re-render.

```csharp
using NetWasm.UI.Reactive;
```

## Signal

```csharp
var count = new Signal<int>(0);

count.Value++;                      // read + write
var now = count.Peek();             // read without subscribing
count.Update(c => c * 2);
items.Touch();                      // notify after mutating a list in place
var name = new Signal<string>("", StringComparer.OrdinalIgnoreCase);   // custom equality
```

A write that does not change the value (by the comparer, `EqualityComparer<T>.Default` if none
is given) notifies nobody.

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

- Works in C# files and in `@code` blocks of `.nwui` templates. In a template, `@Count` reads it.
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
- C# 13 or later (the default with the .NET 10 and 11 SDKs). The attribute is not kept in the compiled app.

## Reactive models

`[Reactive]` on a `partial` class makes every `partial` property of it reactive, as if each had
`[Reactive]`. Mark one `[NotReactive]` to leave it plain. Methods need nothing: they write
through the setters.

```csharp
[Reactive]
public partial class Todo
{
    public Todo(string title) => Title = title;

    public partial string Title { get; set; }
    public partial bool Done { get; set; }
    [NotReactive] public partial string? Draft { get; set; }

    public void Toggle() => Done = !Done;              // a signal write
    public bool Ready => Done && Title.Length > 0;     // tracked through Done and Title
}

[Reactive]
public partial class TodoList
{
    public partial string Name { get; set; }
    public partial IList<Todo> Items { get; set; }     // a SignalList<Todo> behind it
    public partial IDictionary<string, string> Tags { get; } // a SignalDictionary behind it
}
```

Reactivity goes as deep as the path you read is reactive: `list.Items[3].Title` tracks the list
and that one title. Nothing walks the object graph, so depth and cycles cost nothing.

- Collection properties declared as `IList<T>`, `ICollection<T>`, `IReadOnlyList<T>`,
  `IReadOnlyCollection<T>`, `IDictionary<TKey, TValue>`, `IReadOnlyDictionary<TKey, TValue>`,
  `SignalList<T>` or `SignalDictionary<TKey, TValue>` get a reactive collection, created once.
  Assigning one copies the assigned items in (a `List<T>` from a fetch, say); later changes to the
  assigned collection itself are not seen.
- A concrete `List<T>`, `Dictionary<,>` or array is warning `NWUI021`: replacing it is seen, but
  in-place changes are not. Declare the interface instead.
- Not on structs (error `NWUI020`): copies would share their signals. A struct held in a reactive
  property works; replace it whole (`cart.Total = cart.Total with { Amount = 5 }`).
- On a single property, `[Reactive]` on a getter-only collection (`{ get; }`) also gets a reactive
  collection. A settable one keeps its `Signal<T>`, as before.
- A `[Reactive]` record gets a generated copy constructor, so a `with` copy has its own signals and
  collections, holding the original's values. Without it, writing the copy would change the
  original. A record that declares its own copy constructor is an error.
- All of this works in a `.nwui` `@code` block too, with `[Reactive]` classes or records declared in
  the block. The component's own properties need no attribute there: a `partial` property with no
  body is reactive, as in a `[Reactive]` class (`[NotReactive]` keeps one plain, and
  `[Reactive("Ada")]` still gives an initial value). Collection types are recognized by name
  (`IList<T>`, `List<T>`, ...), so qualify an app type of the same name, and a record can't have a
  base list (declare it in a C# file).

  ```razor
  <input @bind="Draft" />  <p>@DoneCount done</p>

  @code {
      public partial string Draft { get; set; }
      public partial IList<Card> Cards { get; }
      [Computed] public int DoneCount => Cards.Count(c => c.Done);
  }
  ```
- `@foreach` and `Each` loop over an `IList<T>` property as well. Projects on C# 12 or earlier get
  CS0121 on loops over a `List<T>` or array; partial properties need C# 13 anyway.

### SignalList

`SignalList<T>` is a list whose changes are reactive. A keyed `@foreach` over it applies each
change to its one row: adding a row to 10,000 builds one row and asks one key, instead of
comparing every key.

```csharp
var todos = new SignalList<Todo>();
todos.Add(new Todo("Milk"));
todos.Move(0, 3);
todos.RemoveAll(t => t.Done);       // one pass, one update
todos[2] = new Todo("Eggs");        // that row is rebuilt
plainRow.Title = "x";               // a plain (non-reactive) item edited in place...
todos.Changed(index);               // ...re-renders that row
```

Reading `Count`, the indexer or enumerating tracks the list. `Peek()` reads without tracking.
`ReplaceAll`, `Sort` and `Clear` diff the whole list once, as a new list would.

### SignalDictionary

`SignalDictionary<TKey, TValue>` tracks per key: `settings["theme"]` re-runs only when
`"theme"` is set or removed. `Count`, `Keys` and enumerating track every change. String keys
compare ordinally unless you pass a comparer. A key's tracking is dropped when nothing reads it.

A `@foreach` takes a list, so loop over the keys and read each value in the row: a value change
updates that row, and adding or removing a key updates the list. A removed key's row is dropped
before its binding would read the missing key. If a key can be changed and removed in the same
update, read it with `TryGetValue` in the row, since its binding is then already queued.
The rows follow the dictionary's order, which .NET doesn't define once a key has been removed;
for a fixed order, sort the keys: `@foreach (var key in Settings.Keys.Order().ToList())`.

```razor
@foreach (var key in Settings.Keys.ToList()) {
    <li @key="key">@key: @Settings[key]</li>
}
```

### Reactive views of types you don't own

For a DTO you can't make `partial` (from a package, or a contracts project shared with the
server), `[ReactiveView]` generates a reactive copy:

```csharp
[ReactiveView(typeof(OrderDto))] public partial class OrderView;
[ReactiveView(typeof(LineDto))] public partial class LineView;   // OrderView.Lines becomes SignalList<LineView>

var order = OrderView.From(await api.GetOrderAsync(id));
order.Lines[0].Qty++;                        // fine-grained, like [Reactive]
order.Apply(await api.GetOrderAsync(id));    // a refresh writes only what differs
if (order.IsDirty) await api.SaveAsync(order.ToDto());
order.AcceptChanges();                       // or RevertChanges()
```

`ChangedMembers` lists what differs from the accepted values (for a PATCH body). With
[model binding](forms.md#binding-any-value-with-modelt) on, `@bind="order.Status"` binds a view member like any property.
Each value member also has its signal as `NameSignal`, as a `[Reactive]` property does, which
`@bind` takes without model binding (`@bind="order.StatusSignal"`). `ToDto()` needs
a public constructor whose parameters are the source's properties, plus public setters for the
rest; otherwise warning `NWUI023` and only `From` and `Apply` are generated. Copying is bounded in
depth, so a cyclic object graph throws instead of recursing forever.

## Computed

```csharp
var doubled = new Computed<int>(() => count.Value * 2);
Text(doubled)
```

A `Computed` caches a derived value. It is push-pull: a change only marks it (and everything
below it) stale, and it recomputes when it is read, at most once per change and only if one of
its dependencies actually changed. So in a diamond (`a → b, c → d`) `d` recomputes once, a
`Computed` nobody reads is not recomputed, and one whose value didn't change stops propagation.
An effect behind such a `Computed` is queued and then skipped without running.

### `[Computed]` properties

`[Computed]` puts a `Computed` behind a property. In a `.nwui` `@code` block, including a class
declared there, write the property as usual:

```csharp
[Computed] public int DoneCount => Cards.Count(c => c.Done);
```

In a C# file a generator can't change the code you wrote, so the property is `partial` and the
formula is a method named `Compute` plus its name:

```csharp
[Computed] public partial int DoneCount { get; }
private int ComputeDoneCount() => Cards.Count(c => c.Done);
```

The cache is made on the first read and lives as long as the object, and it can't be `static`.
It can't be in a struct, or in a record without `[Reactive]`: a copy of either would share the
original's cache and show the original's value. A `[Reactive]` record's `with` copy gets its own.
If the formula throws, the read throws, and the next read tries again.
Other shapes are build error `NWUI024` (C#) or `NWUI002` (templates). A plain expression property
(`public int DoneCount => …`) is reactive too, recomputed on every read; use `[Computed]` when the
value is costly or read in many places.

## Effect

```csharp
new Effect(() => Console.WriteLine("count is " + count.Value.ToString()));
```

An effect runs immediately and again after any signal it read changes. Element helpers such as
`Text(() => …)`, `Class(() => …)`, `When` and `Each` create their own effects, so app code rarely
needs `Effect` except for side effects (storage, timers, logging).

Inside an effect, `OnCleanup(() => …)` runs before the next run and when the effect is disposed.

To read a signal inside an effect without subscribing to it, use `Peek()` instead of `Value`
(`Signal<T>`, `Computed<T>`, `Field<T>` and any `IReadOnlySignal<T>` have it). The effect then doesn't
re-run when that value changes. A `Computed` that is out of date is brought up to date first:

```csharp
new Effect(() => Console.WriteLine("count is " + count.Value.ToString() + ", step " + step.Peek().ToString()));
```

Handlers of an `EventChannel<T>` also run untracked when it publishes.

An effect that writes a signal it reads, directly or through other effects, re-runs until the
values stop changing. One that never settles is a cycle: once an effect has run more than 1,000
times in one update, and the effects that queued it lead back to it, it is disposed and the rest of
the update finishes. The error, an `InvalidOperationException` whose message starts with "Reactive update cycle
detected", goes to the nearest `ErrorBoundary` around that effect, then to `App.OnError`; with
neither, the update rethrows it once the DOM is up to date. The page keeps working: lists and
bindings that only followed the cycle still update afterwards. Read a value you also write with
`Peek()` to break the loop.

## Selector

For "is this the selected row?" across many rows:

```csharp
var selected = new Signal<int>(-1);
var isSelected = new Selector<int>(selected);

Each(rows, r => r.Id, row =>
    Tr(Class(() => isSelected.Is(row.Id) ? "danger" : ""), …))
```

`isSelected.Is(key)` subscribes to that key only, so changing the selection re-runs two rows
instead of all of them (Solid's `createSelector`). The source can be a signal or a `Computed`.
Several writes in one batch re-run only the rows of the key before and the key after it, and none
if the value ends up where it started.

In a template `@foreach` whose row asks about its own `@key` (`isSelected.Is(row.Id)` with
`@key="row.Id"`), the selector keeps nothing per row: when the selection moves, the list re-runs the
rows with the old and the new key. This needs the selector's default comparer, since the list finds
rows by their keys' own `Equals`.

## Batching

Event handlers and timer callbacks already run in a batch. Code after an `await` in a handler,
JS callbacks (`[JSExport]` methods) and socket or library callbacks do not: each write there is its
own update, so readers can see the first of two writes without the second, and the page renders
twice. Group such writes so that effects and the DOM update run once:

```csharp
Scheduler.Batch(() =>
{
    first.Value = "Ada";
    last.Value = "Lovelace";
});
```

After the outermost batch, the scheduler runs queued effects and the renderer sends **one**
binary op batch to the browser. `Scheduler.Flush()` forces this outside a batch.

## Scopes and ownership

Every effect, computed and component is registered with the current `Scope`. Disposing a scope
disposes everything it owns. Components, `When` branches, `Each` rows and routed pages each get
their own scope, so hiding a branch or removing a row tears down its effects and DOM listeners.

```csharp
var scope = new Scope();
var node = scope.Run(() => BuildSomething());
…
scope.Dispose();
```

You only need `Scope` directly when you create reactive things outside a component, for example
in tests.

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

- Contexts are keyed by the `Context<T>` instance, so there is no reflection.
- `Provide(ctx, value, () => subtree)` provides a value to one subtree only.
- `Use` throws if nothing was provided and the context has no default
  (`new Context<Theme>("Theme", Theme.Light)`). `TryUse(ctx, out var value)` returns whether a
  value was provided instead (like `TryInject`): `if (TryUse(FormGroup.Context, out var group)) …`.
- `Use` works while building, in reactive lambdas and effects created there, in event handlers and
  in `OnMount`: each looks from the scope it was created in. It doesn't work inside a `Computed`
  (which belongs to no scope) or after an `await`; read the context first and keep it in a local.
  An `OnCleanup` callback sees no handler's context either (another component may be the one
  removing it), and nothing resolves from a scope that has been disposed.
- A callback prop (`OnPick = x => Use(Ctx)`) runs in the scope of the handler that invokes it, so `Use`
  resolves from the component that raises the event, not from where the lambda was written. To read
  the writer's context, call `Use` while building and capture the value in a local.
- `Provide(ctx, signal)` provides a value that can change: `Use` returns its current value, so a
  reactive lambda that calls `Use` follows it. Only the provider can change it (pass the signal as
  an `IReadOnlySignal<T>`).
- Pages are rebuilt on navigation. Keep state that should survive in a store
  (see `samples/Counter/AppState.cs`).
- For services looked up by type (API clients, stores shared app-wide), `Services` and
  `Inject<T>()` are the shorter form of the same mechanism. See [Services and DI](services.md).

## Events

A `Signal` holds state: subscribers see the latest value, and writing an equal value may notify no
one. For things that *happen* (a message arrived, a toast should show, a form was saved) use an
`EventChannel<T>`. Each `Publish` reaches every subscriber, also when the value equals the previous one.

Register one channel per message type as a service:

```csharp
var services = new Services()
    .Add(new EventChannel<ChatMessage>());

// publish from anywhere, for example a SignalR callback in a service:
channel.Publish(message);

// subscribe in any component while building; it unsubscribes when the component is removed:
Inject<EventChannel<ChatMessage>>().Subscribe(m => toast.Value = m.Text);
```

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

- `Publish` is synchronous and fire-and-forget: handlers run right away, in subscription order, in
  one batch, so all their signal writes reach the browser as one update.
- Handlers run untracked. Publishing from an effect does not make the effect depend on what the
  handlers read.
- A handler that throws goes to the error boundary of the component that subscribed (then
  `App.OnError`). The other handlers still run.
- A handler runs in the scope it subscribed in (the component, or the scope of the effect or event
  handler that subscribed): `Use` and `Inject` resolve from the subscriber, never from the publisher.
  A subscription made outside any scope, in a service, sees no context.
- Called while building, the subscription ends with the component, `When` branch or `Each` row;
  inside an `Effect`, before its next run; in an event handler, when that handler's component (or
  `Each` row) goes, even if the handler hid the `When` branch its element is in; in `OnMount`, with
  what called it.
  Elsewhere, such as in a service, dispose the `IDisposable` that `Subscribe` returns.
- A handler that unsubscribes during a `Publish` is skipped; one that subscribes gets the next
  message. A `Publish` inside a handler runs its handlers right away.

Keep data that components render in signals (a store), and use a channel only for the event
itself. A service that receives server messages often does both: it updates the store and then
publishes.

## Lifecycle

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

- `OnMount` runs once, in its own batch, after the host applied the DOM ops. It is skipped if
  its scope was disposed first.
- `OnCleanup` runs when the owning scope is disposed (or, inside an `Effect`, before each re-run).

### Timers

`SetInterval(tick, milliseconds)` runs `tick` repeatedly and stops by itself when the component
or branch is torn down. It is the counterpart of Solid's `setInterval` plus `onCleanup`:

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

- Call it while building (in templates, in `OnInit`) or inside an `Effect`. Inside an effect the
  timer stops before the next run.
- Each tick is one batched update. An exception goes to the nearest
  [error boundary](error-handling.md).
- It returns an `IDisposable`. Dispose it to stop the timer early.
- The first tick comes after one interval, not immediately.

`After(milliseconds, action)` runs `action` once, later, as one batched update (an exception goes
to the nearest error boundary). It returns an `IDisposable`; dispose it to cancel, for example to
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

- Started while building or inside an `Effect`, it is cancelled when the component or branch is
  torn down, or before the effect runs again.
- Started from an event handler or another timer callback, it is skipped if that handler's
  component (or `Each` row) has been removed by the time it is due. A handler that hides its own
  `When` branch still gets its timer, which then runs in the component. Started from `OnMount`, it
  is skipped if what called `OnMount` is gone. Dispose it yourself to cancel it earlier.
- Unlike `SetInterval`, it also works outside a component (it then belongs to nothing).
- Both run on the browser's `setTimeout` (through `Task.Delay`). In
  [`TestRenderer`](testing.md) they run on a fake clock that `AdvanceTime(ms)` moves.
