# Changelog

All notable changes to NetWasm.UI. The project follows [Semantic Versioning](https://semver.org);
in 0.x, minor releases may contain breaking changes, and they are listed here with what to do.
See [Compatibility and versioning](docs/compatibility.md).

## [Unreleased]

### Changed

- New apps from the `netwasm-ui` and `netwasm-ui-hosted` templates publish versioned files in Release, so a deployment
  reaches visitors without clearing a cache. Existing apps don't change. To turn it off, remove
  `NetWasmUIVersionedFiles` from the project file. See [Versioned files](docs/deployment.md#versioned-files).

### Fixed

- After turning off `NetWasmUIPrerender` or `NetWasmUIPreload`, a publish to the same folder left the old content or
  preload links in the pages, until `index.html` itself changed. The next publish now removes them, and the compressed
  copies of such a page.

## [0.26.0] - 2027-01-01

### Added

- Versioned files: `NetWasmUIVersionedFiles=true` publishes the files a page loads into `v/<version>/`, so after a
  deployment a normal reload gets the whole new app and hosts can let browsers keep that folder for a year.
  `MapNetWasmUI` sends the headers. Off by default. See
  [Versioned files](docs/deployment.md#versioned-files).
- `AppVersion` tells an open page that another version is online (`Watch`, `UpdateAvailable`, `UpdateRequired`,
  `CheckAsync`, `Reload`, `ReloadOr`, `TryAutoReload`), and `TestRenderer.DeployNewVersion` tests that. An app that passes its own modules
  to `open()` and uses it needs the new `nwui.version` (docs/embedding.md).
- `<VersionNotice />` shows a message with a reload button once another version is online, or the content you give it.
- `AppVersion.Name` is the running version's name, to show on a page: a hash, or your own.
  `NetWasmUIVersionName` takes `2.4.1`, or `2.4.*` to have it count up as for .NET assemblies.
- `NetWasmUIPreviousPublish` keeps the last versions online beside the new one (14 days and 10 versions by default), and
  the `NetWasmUIRollback` target puts one of them back.
- `NetWasmUIPublishFiles`, a target that publishes changed stylesheets, scripts and images as a new version with the app of
  the last publish, without compiling. Build steps that make such a file go in `NetWasmUIPublishFilesDependsOn`. See [Publish only changed files](docs/deployment.md#publish-only-changed-files).
- Templates: `src="~/images/logo.svg"` is a file's address from the app's root, also for an app served under a path, and in the
  version's folder if the project lists it as `NetWasmUIVersionedFile`. `Html.Asset` does the same in C#. An app that passes
  its own modules to `open()` and uses one needs the new `nwui.assets` (docs/embedding.md). See
  [Images and other files in templates](docs/deployment.md#images-and-other-files-in-templates).

## [0.25.0] - 2026-12-31

### Added

- Templates: the warning `NWUI007` for a lower-case tag that is no HTML, SVG or MathML element, when the template can
  use a component of that name: `<stepper>` with a `Stepper` component showed an unknown element without a word (#118).
  A tag with a hyphen, or one that matches no component, gets no warning. A project that sets
  `TreatWarningsAsErrors` stops building at such a tag; write the component's name as it is.
- Templates: a component's `On…` property takes code to run, without `_ =>`:
  `<CommandItem OnSelect="@Go(station)" />`. It works for a library's components too. `@bind:after="Save(item)"`
  does the same. A call that returns a handler is still a handler.
- Templates: code to run on an event can use the event as `e`, without `e =>`: `@onkeydown="OnKey(e, post)"`.
  A loop variable or member of your own called `e` keeps its meaning. See "Code as a handler" in docs/templates.md.
- Templates take more of C#: `@foreach (var (key, value) in pairs)`, an index through `?` or `!`
  (`@items?[0].Name`, which used to print the rest as text), and the variables of a condition in its
  block, `@if (Selected is { } item) { <b>@item.Name</b> }`. That block is built again when another
  item matches. A `@prop` default can be `[1, 2]`, a lambda or `new() { … }`, with the type of the
  prop: `new()` used to give an empty prop. `@item?.Name` no longer gives a nullability warning; it
  shows nothing for null, as before. A template that uses none of these compiles to the same code.
- Edit models, in the new `NwUi.Reactive.Models` package (preview): `[EditModel(typeof(OrderDto))]
  public partial class OrderEdit;` generates a reactive, editable copy of a type you don't own, with
  `From`, `Apply` (writes only what differs, so a refresh re-renders only what changed), `ToDto()`
  and change tracking: `IsDirty`, `ChangedMembers`, `AcceptChanges()` and `RevertChanges()`.
  Nested types with an edit model of their own, lists and dictionaries are copied deeply. Errors
  are `NWUI022`; a source `ToDto()` can't build is warning `NWUI023`. See
  [Edit models](docs/reactive-models.md).
- `[MirrorsProperties]`: with model binding on, `@bind` binds a property another source generator
  adds (`@bind="order.Status"` on an edit model), which the template generator can't see. Put on an
  attribute class whose first argument is a type, it says that classes carrying the attribute get a
  settable property for each public property of that type; a bound member chain is typed from it.
  Apps that don't use such an attribute don't change.
- `@bind` takes a `[Reactive]` property by its own name, without model binding too: `@bind="Draft"`,
  `@bind="item.Done"` in a loop, and `@bind-Value="Draft"` on a component whose `Value` is a
  `Signal<T>`. The template binds the signal behind the property, which used to need its generated
  name (`@bind="DraftSignal"`). That name still works, and a property from a referenced project or
  package still needs it. Other templates compile to the same code.
  `@bind="Selected?.Name"` works too: the input is empty while `Selected` is null, and follows it when
  it changes. A property with a `private set` binds in its own component's template; elsewhere the
  new error `NWUI006` says why it can't be bound.
- `samples/Board`: reactive models in one page. Lanes and cards are `[Reactive]` classes in
  `@code`, with `SignalList` and `SignalDictionary` properties and `[Computed]` counts, and the
  editor works on an `[EditModel]` of the card; the page shows its own source. The project site's
  examples page has a smaller version (Reactive models), and E2E tests cover both the board and
  the editor. A `models` benchmark (`benchmarks/Shared/ModelCases.cs`; WasmBench `models` mode,
  `ModelsBench` with `ModelsDriver` in a browser) times one edit in a keyed list of 1,000 and
  10,000 rows by a new list, a `SignalList<T>` and `[Reactive]` items; see
  [Benchmarks](docs/benchmarks.md#the-c-side-alone-under-wasmtime).
- Kept pages (#109): `Route("/inbox", Inbox).KeepAlive()` keeps the page when another one is shown, out
  of the document, with its state, elements and scroll position. Its effects wait meanwhile and run at
  most once on return, unless the route has `.RunWhileHidden()`. `OnActivated` and `OnDeactivated` tell
  a page that it is shown or put aside; `RefreshIf` and `Router.RemoveKeptPages` have it built again;
  `Routes.KeepAtMost` limits the pages of one `Routes`, and `RouteOutlet.ShouldKeep` and
  `MaxKeptPages` are for custom outlets. An app that supplies its own browser modules needs the new
  `nwui.keep` (docs/embedding.md). See "Keep a page while another is shown" in docs/routing.md, and
  `samples/KeptPages`.
- `KeepAlive(() => tab.Value, name => …)` keeps content outside the router, such as tabs or the steps
  of a wizard, by the same rules as kept pages; in templates, `<KeepAlive key="@tab.Value"
  context="name">`. A tag without `key` is still a component of that name. See "Keep tabs and wizard
  steps" in docs/components.md.
- `Html.OnFormReset(control, handler)` (#227) tells a control that keeps its value in a signal that its
  form was reset, after the browser reset its own inputs. It has its own module, `nwui.formreset`,
  bundled only into apps that use it; an app that supplies its own browser modules needs it then
  (docs/embedding.md). `TestRenderer.ResetForm(form)` resets a form in a test. See "Follow a form
  reset" in docs/forms.md.
- `UserTime`: the user's time zone, which .NET in the browser doesn't know (`DateTime.Now` is UTC
  there). `UserTime.Now` and `UserTime.Today`, and `UserTime.From` and `FromUtc` to convert a time,
  with the offset that applies at that time (#365). Server renders and prerendered pages get UTC. In
  tests, `TestRenderer.RenderIn(timeZone, component)` and `TestRenderer.TimeZone` set the zone. Apps
  that don't use it download nothing for it. An app that supplies its own browser modules and uses it
  needs the new `nwui.time` (docs/embedding.md). See "Show times in the user's time zone" in
  docs/js-interop.md.
- `DomEvent.TargetMatches(selector, within)` and `TargetAttribute(name, selector)` (#227) tell what an
  event hit, by CSS selector: a drag that must not start on a button inside its card, or one listener
  that reads the clicked row's `data-row`. `DomEvent.CapsLock` tells whether Caps Lock is on, for a
  hint at a password field. All are read during the handler, so nothing more is sent with events. The
  queries and `CapsLock` have a module each, `nwui.target` and `nwui.capslock`, bundled only into apps
  that use them; an app that supplies its own browser modules needs them then (docs/embedding.md). See
  "Ask what was hit" in docs/components.md.
- `TestRenderer.Find` and `FindAll` take selector lists: `r.FindAll("button, a")`.
- `NwUi.ServerFunctions.Redis` (preview): `services.AddRedisIdempotencyStore()` keeps idempotency keys
  and responses in Redis, so a retried command runs once also when the retry reaches another server
  instance. See "Redis" in docs/server-functions.md.
- `NwUi.Realtime.Redis` (preview): `o.UseRedis()` carries realtime events, and pushed query
  invalidations, between server nodes over Redis pub/sub. See "Redis" in docs/realtime.md.
- Realtime: a backplane can report that it lost messages (`missed` in `IRealtimeBus.SubscribeAsync`).
  The node then closes its connections, so the apps reconnect, get `RealtimeReconnected` and reload.
  They used to keep showing old data.
- Realtime: `o.UseBus<TBus>()` and `o.UseBus(sp => ...)` register a backplane that the container
  disposes, and `RealtimeMessage.ToBytes()` and `RealtimeMessage.TryParse()` turn a message into
  versioned bytes and back, so your own bus over a message broker no longer needs a format of its own. See "Several
  server nodes" in docs/realtime.md.
- Workers: a `[WorkerContract]` can send your own classes, records and structs, `decimal`, dates and
  times, `Guid`, enums, lists and dictionaries without a `JsonContext`, which used to be error `NWUI101`.
  Generated code sends them as bytes, so the app and the worker no longer need System.Text.Json's
  serializer for them: `samples/Workers` and `samples/Tsp` are less than half their size. A contract
  with a `JsonContext` still sends JSON. A stream item or progress value that the app can't read now
  fails the call with a `WorkerException` and cancels the worker; an `await foreach` used to end early
  or wait forever. See "Send your own types" in docs/workers.md.
- `NwUi.AspNetCore`: `dotnet publish` compresses the client files with Brotli at its smallest size, and
  `MapNetWasmUI` sends those files to browsers that accept them. A .NET 10 server that compressed per
  request at the default level sent 214 KB of JavaScript and Wasm for `samples/Counter`, and now sends
  142 KB without that work. Nothing to change in apps; `NetWasmUICompressClient=false` in the server's
  project turns it off. See "Compression" under "ASP.NET Core with an API on the same origin" in
  docs/deployment.md.
- Benchmarks: a `scaling` set (`benchmarks/Shared/ScalingCases.cs`; WasmBench `scaling` mode, `ScalingBench` with
  `ScalingDriver` in a browser) times sorting, filtering and bulk edits of a list, many subscribers, long menus,
  typing, navigation and hydration, each at sizes ten apart, and SsrBench has a `form` page. See
  [Benchmarks](docs/benchmarks.md#the-c-side-alone-under-wasmtime).
- Keys by name: `Keys.Enter`, `Keys.Space`, `Keys.ArrowDown` and the others are constants for
  `e.Key`. `e.Is("k")` compares a key, a character in either case; `e.Is(Keys.Enter,
  EventModifiers.Ctrl)` wants exactly those modifiers; `e.CtrlOrMeta` is Ctrl, or Cmd on a Mac. In
  templates, `@onkeydown:keys="Enter Space"` runs the handler for those keys only, and
  `:preventDefault` with it leaves every other key alone. See "Keys and shortcuts" in
  docs/components.md. An app with a type of its own called `Keys` in another namespace may have to
  say which one it means, and an extension method of its own `Is(this DomEvent, string)` is no
  longer called: the new method replaces it without a warning. An app that passes its own `nwui.dom`
  and uses `:keys` also passes the new module `nwui.keys`; see docs/embedding.md.
- `Watch(() => value, (now, before) => …)` calls code when one value changes, with the new and the old
  value, and not for the one it starts with. In a template, `[Watch(nameof(Selected))]` on a method does
  the same, and `[Effect]` on a method runs it when the component is built and again whenever a reactive
  value it read changes, so `OnInit` no longer has to create the effect. See "Run code when something
  changes" in docs/reactivity.md, which also explains when to use neither. A method `Watch` of your own
  that takes the same arguments and comes from `using static` is now ambiguous (CS0121): call it by its
  class name.

### Changed

- Prerendering at publish runs in UTC instead of the build machine's time zone, also for the app's
  own JavaScript modules.
- `Template` grows and trims its hole arrays with `Array.Resize` instead of the untyped `Array.Copy`, which
  brought the base library's widening array copy into the Wasm module. No behavior or API change.
- The template generator writes each template's holes next to its HTML, so an app whose templates are all
  `.nwui` files no longer carries or runs the scanner that looked for them. Rebuild to get it; templates
  written in C# (`new Template(html)`) work as before.
- `dom.mjs` declares its opcodes as constants instead of an `OP` object. The minifier inlines constants but kept
  every opcode name, so `netwasm.page.mjs` is about 900 bytes smaller (about 260 with Brotli). No behavior or API
  change.
- **Breaking (preview): Server Functions.**
  - Rebuild projects that declare contracts: the generated code calls a new `ServerOperation<T>`
    constructor, with `init` properties instead of a row of flags. Hand-written code that created
    operations changes the same way.
  - `MemoryServerIdempotencyStore` is renamed `InMemoryServerIdempotencyStore`.
  - `IServerIdempotencyStore.TryBeginAsync` returns a `ServerIdempotencyClaim`
    (`Claimed(token)` or `Existing(entry)`) instead of an entry or `null`, and `CompleteAsync` and
    `ReleaseAsync` take the token. A store ignores a token that isn't the key's current one, so a
    command that outlives its claim can't end the claim of its retry. See "The idempotency store" in
    docs/server-functions.md.
  - `ServerCallContext.Items` is an `IDictionary<string, object?>`; it had `object` keys.
  - Members that only generated code calls are hidden from IntelliSense and may change in any release.
- **Breaking (preview): Realtime.**
  - `IRealtimeBus.Subscribe(handler)` is `SubscribeAsync(handler, missed, cancellationToken)` and
    returns an `IAsyncDisposable`. The subscription is made when the app starts, not at the first connection. A
    bus that fails then is logged, and tried again when a browser app connects.
  - `RealtimeMessage` has no public constructor, `Signature`, `ExcludeConnection` or `Payload`: use
    `ToBytes()` and `TryParse()`.
  - The transport interfaces (`IRealtimeTransport`, `IRealtimeServerTransport`, `UseTransport`,
    `RealtimeHub` and what belongs to them) are experimental: using them is error `NWUIEXP001` until
    you suppress it. Apps on the default transport don't use them. A custom server transport also
    implements the new `RealtimeConnection.Close()`.
- Packages that use each other's internals (such as `NwUi.Browser` and `NwUi`) now require exactly
  the same version, instead of that version or later. Mixed versions are reported by restore
  (`NU1608` or `NU1107`) instead of failing at run time. See "Upgrade all packages together" in
  docs/compatibility.md.
- Server rendering: rows from templates take less memory and time. A clone shares the template's attributes until it
  changes them, and most tag and attribute names that repeat on a long page are read once.
- Server rendering: a render batch with a text length that doesn't fit in it throws a clear error.
- `EventChannel<T>`: subscribing and unsubscribing cost the same however many subscribers there are. Each used to
  copy the whole list of subscribers, so 10,000 rows that each subscribe allocated about 200 MB, and as much again
  when they went.
- Primitives: closing a `Command` or `Menu` with thousands of items no longer takes time that grows with the square of
  their number, and closing a long `Select` takes less.
- Primitives: closing a `Select` with thousands of options no longer takes memory that grows with the square of their
  number.
- Primitives: building a `Select` with thousands of options no longer takes memory that grows with the square of their
  number. Opening a long `Select`, `Combobox` or `MultiCombobox`, or selecting another option in it, no longer looks
  through the list once for each option.
- `SignalList<T>`: an update with many inserts or removals far from the end of a long list, such as a `RemoveAll` of
  half of 10,000 items, is shown with one comparison of the whole list instead of row by row, which moved the rest of
  the list for each change. An update that also inserts an item it removed, or has a `Touch(index)`, is still applied row
  by row, so those rows show what changed in them.
- Realtime: a connection that closes is taken out of its own groups only. The server used to look through every group on
  the node, so many connections closing at once took time that grew with the square of their number. A connection that
  joins a group while it closes, or while other code takes it out of that group, no longer keeps getting its events.
- Keyed lists (`@foreach` with `@key`, `Each`): new rows go into the page first to last, where they used to go in last to
  first. Chrome then spends about 1.7 ms less on inserting 10,000 table rows. The page is the same.

### Fixed

- An effect that read a `Computed` whose formula threw never ran again. It now runs when a value the
  formula read changes, as after an exception in the effect's own code. A `Computed` that reads another
  one can also catch its exception on every update, not only the first time.
- Templates: an attribute named `$`, as in `<p $>`, is an error (`NWUI001`). NetWasm.UI marks the elements it fills in
  with it, so values and handlers after it could end up on the wrong element, without a word.
- Templates: an event's value that ends in a line break or a comment, as when `@onclick="…"` is written over
  several lines, is still a handler. `MakeHandler(post)`, whose handler was dropped without a word, runs it again,
  and a lambda no longer gives CS0201.
- Hydration: checkboxes, radio buttons, sliders and color inputs without a `value` attribute, and
  number inputs with an invalid one, no longer get `input` and `change` events when the app starts,
  unless the user changed them. Handlers that don't read the event, such as
  `@onchange="() => done.Value = !done.Value"`, changed the state of an untouched page. Since 0.21.0.
- Templates: a generic component from a referenced project or package (`<DataTable Items="@rows" />`)
  works, with type arguments given as attributes or inferred. It used to be compiled without them,
  which gave CS0305 (#364).
- Templates: an expression for a `Prop<T>` property of a component from a referenced project or
  package (`<Tab Disabled="@(!ready.Value)">`) is passed as a getter, as for the project's own
  components, so the component updates when the expression's value changes. It used to get the
  value once (#372). The same goes for a `Prop<T>` property that one of the project's own components
  inherits from a base class (#375). The expression now runs each time the component reads the
  property, so `Store="@(new Store())"` makes an object per read: create it once, outside the tag.
- Templates: a library component's `Prop<T>` property also gets a getter when the tag has the component's
  full name, or a global alias, and another component has the same short name. It used to get the value
  once.
- Templates: a library component's plain property (`<Kit.Bar Max="@N()" />` for an `int Max`) no longer
  fails to compile when one of the project's own components has the same short name and a `Prop<T>` of
  that name. An `@using` alias now always means the component it names, so a `Prop<T>` of one of the
  project's own components gets a getter through an alias too.
- Server Functions: an idempotent command that ran longer than its key was kept could delete or
  overwrite the claim of its own retry, so a third try ran the command again.
- Startup preloading no longer adds links for runtime modules the page doesn't load at startup: the
  SHA-256 fallback, which only runs outside secure contexts (about 1 KB Brotli in every app), and
  the modules for Web Workers. Publish again to update `index.html`.
- `Dialog`, `AlertDialog` and `CommandDialog` stay open when the app reopens them right after closing
  them. The browser sends the `close` event of the first close a moment later, and it used to close
  the reopened dialog. Counter: no size change.

## [0.24.0] - 2026-12-27

### Added

- Templates: an `@on…` value can be code to run. `@onclick="Flip(post)"` means
  `@onclick="() => Flip(post)"`; so do assignments, `count.Value++`, `await` and several statements
  (`Save(); Close()`). On a declared event the code ignores the event's arguments. A call that
  returns a handler (`@onclick="MakeHandler(post)"`) still runs at build, for that handler. Other
  templates compile to the same code as before. See
  [Code as a handler](docs/templates.md#code-as-a-handler).
- Route tables that change (#109): `Routes(() => user.Value.IsAdmin ? [home, admin] : [home])` and
  `children: () => …` take a function that is read like any reactive value. When a signal it reads
  changes, the path is matched again; a page whose `Route` is still in the table keeps its state.
  `PathFor`, `HasRoute` and `nav.ToMatch` follow the function. See "Change the routes while the app
  runs" in docs/routing.md.
- `AddWorker<T>()` and `AddWorkerPool<T>()` on the builder's services (#233):
  `builder.Services.AddWorker<ISolver>()` after `NetWasmApp.CreateBuilder()` registers the worker
  as an app singleton, which `app.Stop()` disposes, terminating its workers. The overloads on
  `Services` don't change. `samples/Workers` and `samples/Tsp` now use the builder. Apps that
  don't use workers don't change: Counter's `.wasm` (Oz) is byte-identical.
- `NetWasmUIUseSystemUtf8`: an app that ships `Encoding.UTF8` anyway (often through `HttpClient`,
  `System.Text.Json` or `StreamReader`) can set `<NetWasmUIUseSystemUtf8>true</NetWasmUIUseSystemUtf8>`, and
  NetWasm.UI then reads and writes UTF-8 with `Encoding.UTF8` instead of its own encoder: the module has one
  encoder, not two. In the Fetch sample, which sets it, that is 514 B less Brotli. The NetWasm compiler folds the
  switch, so an app that doesn't set it is unchanged (Counter is byte-for-byte the same). An app that doesn't
  otherwise use `Encoding.UTF8` should leave it off: turning it on adds `Encoding.UTF8` (about 7 KB Brotli in
  Counter). See "Keeping the Wasm small" in docs/deployment.md.
- `@code` blocks of `.nwui` files take what C# files take: `[Reactive]` classes declared in the
  block at any depth (with `[NotReactive]`, `SignalList<T>` and `SignalDictionary<TKey, TValue>`
  properties and warning `NWUI021`), `[Reactive]` properties of any class in the block, a
  getter-only `[Reactive] SignalList<T>` on the component, and `[Computed]` properties, with their
  `ComputeX()` formula in the same declaration (until now `[Computed]` in `@code` was error
  `NWUI024`, on the component and on types nested in the block). Only what is marked: a `partial` property without
  `[Reactive]` stays the component's to implement, so a code-behind file that implements one
  still compiles. The errors are `NWUI002` and `NWUI024`, now reported under those ids (`NWUI024`
  in a template was reported as `NWUI001`). Templates that use none of it generate the same code.
- `[Reactive]` classes: `[Reactive]` on a `partial` class makes every `partial` property of it
  reactive, so a model is reactive all the way down and each binding re-runs only for what it
  reads. `[NotReactive]` keeps a property plain; `[Reactive(value)]` and `[Computed]` on a property
  keep their meaning. A property typed `SignalList<T>` or `SignalDictionary<TKey, TValue>` gets one
  created behind it, and assigning one copies its items in; `[Reactive]` on a getter-only one of any
  class does the same. Another collection that changes in place (`List<T>`, `IList<T>`, an array …)
  is warning `NWUI021`. Records and structs are error `NWUI020`: records would lose their value
  equality, and struct copies would share their signals. So is a nullable `SignalList<T>?` property,
  which always has its list. Properties named with a C# keyword (`@class`) work, also with
  `[Reactive]` on the property. See
  "Reactive classes" in docs/reactivity.md. Apps that don't use it don't change: the attributes
  aren't kept, and the generated code is only for the classes that have it.
- `SignalList<T>`: a list whose changes are reactive. A keyed `@foreach` over it, or
  `Html.Each(() => list, key, render)`, applies each change to its own row (an insert builds one
  row, a removal disposes one, a move moves one) instead of comparing every key; `Touch(index)`
  renders a row again after an in-place edit. A change in which a row throws makes the next one
  a full diff. See "Update a long list row by row with SignalList" in docs/reactivity.md. Apps that
  don't use it don't include it: the replay is built only by the new `Func<SignalList<T>>` overloads
  of `Each` and `Rows`.
- More of the live event (#227): a handler can read position, scroll, wheel, touch and key data of the
  event it handles. `DomEvent.TargetScroll` (a `ScrollPosition`, read when asked;
  `ListenerFlags.ScrollPosition` sends one with every event), `Offset`, `Page`, `WheelDelta`, `Touches`
  and `ChangedTouches` (`TouchPoint`), `Code` (the physical key, next to `Key`) and `IsTrusted`. Like
  the drag and clipboard members they work during the handler only, and can be set with `init` on an
  event built in code. The browser side is a module of its own, `nwui.eventdata`, bundled only into
  apps that read one of them. In `TestRenderer`, `Scroll` and `ScrollWindow` set what
  `TargetScroll` reads.
- Pointer capture, for sliders, split panes and drag handles that follow one pointer (#342):
  `DomEvent.PointerId`, `Element.SetPointerCapture(pointerId)`, `ReleasePointerCapture(pointerId)`
  and `HasPointerCapture(pointerId)`. `PointerId` is read from the live event, so no listener's payload grows, and its browser module,
  `nwui.pointer`, is bundled only into apps that read it; `HasPointerCapture` has its own too,
  `nwui.capture`. An app that passes its own host to `open()` declares them like the others; see [Embedding](docs/embedding.md). In tests,
  `TestRenderer.PointerCapture(pointerId)` gives the element that has the pointer, and
  `new DomEvent("pointerdown") { PointerId = 1 }` builds an event with one. See "Follow one pointer" in
  docs/components.md.
- The selection and caret of text fields, for masked inputs and for chips that Backspace removes only
  at the start of the field (#343): `Element.GetSelectionRange()`, which gives a `SelectionRange` (with its
  direction) or null, and `Element.SetSelectionRange(start, end)` or `(range)`. The read's browser
  module, `nwui.selection`, is bundled only into apps that read a selection; an app that passes its own
  host to `open()` declares it. In tests, `TestRenderer.Select(element, start, end)` selects as the user
  would, and `TestElement.Selection` gives the selection. See "Read and move the caret" in
  docs/components.md.
- The selection of the page's own text, for quote buttons and `contenteditable` editors (#343):
  `Html.SelectedText()`, `Element.GetTextSelection()` and `Element.SetTextSelection(start, end)` or
  `(range)`, in a browser module of their own, `nwui.textselection`. In tests,
  `TestRenderer.SelectText(element, start, end)` and `TestElement.TextSelection`. See "Read and select
  text on the page" in docs/components.md.

### Security

- NetWasm.Sdk 0.18.1 (was 0.17.0) fixes nine vulnerabilities in the NetWasm compiler and runtime, six of them rated
  High. The code they are in is compiled into your app, so **rebuild
  and publish your apps again** with the new SDK; updating the NwUi packages is not enough. See NetWasm's
  [security advisories](https://github.com/zion-sati/NetWasm/security/advisories).

### Changed

- The repository, the `netwasm-ui` and `netwasm-ui-hosted` templates (all variants) and samples/Hosted build with
  NetWasm.Sdk 0.18.1 (was 0.17.0). The Counter sample's Wasm (Release, `Oz`) shrinks from 321,361 to 305,003 bytes raw
  (86,926 to 84,260 Brotli); the SDK's runtime JavaScript grows by about 150 B Brotli. In Chrome, the reactive
  benchmarks run 7 to 15 % faster, and the table benchmarks and startup measured the same within the noise. The size
  budget is lowered to match.
  **Upgrading:** set `"NetWasm.Sdk": "0.18.1"` under `msbuild-sdks` in your `global.json`, and change
  `<NetWasmTypeNames>false</NetWasmTypeNames>` to `ExceptionTypeNamesOnly`, its new name: `false` still builds, with
  warning `NWSDK118`. See [Compatibility](docs/compatibility.md).
- The `netwasm-ui-lib` template, and the test project the docs show, use `xunit.runner.visualstudio` 3.1.5 instead of
  3.1.1. With 3.1.1, `dotnet test` could rarely fail after every test had passed, with a `NullReferenceException` in
  `PortableSymbolReader.Dispose`. In a project you already have, raise the version in its `.csproj`.
- The docs and samples start apps with the builder (`NetWasmApp.CreateBuilder()`,
  `builder.Services.AddSingleton`, `builder.AddRouting()`, `app.Mount<App>()`) instead of
  `BrowserApp.Start`, which still works. A new guide, [Set up an app](docs/setup.md), shows each
  setup: client only, an ASP.NET Core server, a wasi:http server, and adding a client to an
  existing ASP.NET Core app (also under a sub-path such as `/app/`). Getting started is now four
  short steps. Every guide had a clarity pass: task headings, the example first, details after.
- The project website moved to [netui.dev](https://netui.dev). It is generated to static HTML with
  `ServerRenderer` at build time and hosted on Azure Static Web Apps: every guide in `docs/` is a
  page with a sidebar and table of contents, the home page and live examples are hydrated islands,
  and Ctrl K searches all guides. It also serves `sitemap.xml`, `llms.txt` and `llms-full.txt`.
  The old GitHub Pages address redirects there. See site/README.md.
- Reading UTF-8 (event values, URLs) is faster for text of two-byte letters: Latin accents, Cyrillic,
  Greek, Hebrew and Arabic. Such a letter is read with one check of each byte before the general
  decoder. Per call, in headless Chromium at Oz: Russian 207 → 152 ns for 100 bytes and 19.0 → 12.5 µs
  for 10,000; Swedish 132 → 127 ns and 8.8 → 8.0 µs. ASCII and Japanese stay within the noise (about
  ±4%). Counter's `.wasm` grows by 93 B; with Brotli it measured 204 B smaller on one main and 78 B
  larger on another, which is the compression's own variation. See "What `Utf8` costs in speed" in
  docs/architecture.md.
- Templates: `&#0;` and a numeric character reference past the last Unicode code point (`&#x110000;`) are now a
  template error, NWUI001, at the reference. `&#0;` put a NUL character in the page, and the others were shown as
  written; browsers show U+FFFD for both. If a template stops compiling, write the code point of the character you
  meant, or the character itself. A reference can now have any number of leading zeros (`&#x0001F600;`), and one with a
  sign or a space (`&#+65;`) is kept as written, as browsers do. `&#128;` to `&#159;` are now the Windows-1252
  characters browsers show for them, such as an en dash for `&#150;`; they were invisible control characters.
- Docs: "Copy and paste text" in docs/components.md shows how to use the clipboard with the `NetWasm.Browser`
  package (#345).

### Fixed

- Keyed lists (`Each`, `@foreach`): when an `IDisposable` that a row gave to `Scope.Register` throws, and a row throws as
  it is drawn in the same change, the disposable's error now goes to `App.OnError` too. It was lost.
- `NetWasmApplication.Stop` throws the error of a singleton's `Dispose`, or of an `OnCleanup` registered in `OnStart`,
  when no `App.OnError` is set. It returned as if all went well, and the next app in the same Wasm instance threw that
  error as it was mounted. The same happened after an app whose start failed.
- `Lazy`: when an `IDisposable` that the fallback gave to `Scope.Register` throws, and the piece also fails to load or to
  build, the disposable's error is no longer lost. It goes to the console, as it does when the piece loads.
- Scopes and effects dispose everything they own when a cleanup throws. When its error was rethrown (by an `App.OnError`
  that throws) or an `IDisposable` given to `Scope.Register` threw, the scope of the component or branch stopped there: the
  effects and listeners it had not disposed yet stayed alive for good, and an effect whose own cleanup threw skipped its
  other cleanups and kept running. A scope and an effect now dispose everything, still last created first, and then throw
  the first error. An effect that runs again also runs all its cleanups and then itself before it throws; it used to skip
  that run. A template row whose event handler added something that throws as the row goes stops too, and an effect that
  one of its own cleanups disposes no longer runs once more. The scheduler's cycle guard now also stops an effect whose
  cleanup throws as it is stopped, and reports the cycle; the effect used to stay alive, with only the cleanup's error
  reported.
- Keyed lists (`Each`, `@foreach`): a row that throws while the list changes is skipped, and the rest of the list
  shows its new state. The list tries the row again at its next change. Before, one bad row kept every new row of the
  change off the page and left the order as it was, each time the list changed. The error is reported as before: to the
  nearest `ErrorBoundary`, which still replaces the whole list, or else to `App.OnError`, which now gets the error of
  every row that throws. A template row that throws for its new item leaves the page too, where it used to stay with
  parts of both items. A row that throws as the list is first shown still fails what is being built around the list.
- Keyed lists: a row whose render unmounts the app ends the change there. The list used to go on with the change, and
  the rows built in it were never cleaned up.
- Keyed lists: when a cleanup of a template row's binding unmounts the app while the list is emptied, the row is no longer
  cleaned up twice. Two rows of an app mounted after that could get the same nodes.
- Content whose cleanup throws (when `App.OnError` rethrows the error) is still replaced. `When`/`Show`, a dynamic
  component, an `ErrorBoundary`, a route, `Suspense`, `Lazy` and slot fallback content stopped at the error: the new
  content was never shown, and the next change could fail with `KeyNotFoundException` on the nodes already released. The
  new content is now put in place before the error is thrown. A `When` branch or route that failed to build is
  disposed at the next change instead of with its parent. `App.Unmount` goes on to the other
  roots and `NetWasmApplication.Stop` runs every `OnStop` callback and lets another app start, also when one throws. A
  start that fails throws its own error, and a `Suspense` no longer waits for a disposed `Resource` whose cancellation
  throws.
- `NetWasmApplication.Stop` throws the first error when the cleanup of a root throws and then an `OnStop` callback does too;
  it threw the callback's. Counter (Oz): the same raw size.
- Content that is replaced no longer adds up in memory. Each change of a `When`/`Show`, a dynamic component, a route or an
  `ErrorBoundary` left the emptied scope of the old content registered with the scope around it until that one went, which
  for content at the top of an app is never. A scope now drops the scopes inside it that are gone before it makes room for
  more.
- Router: the route names kept for `PathFor` and `HasRoute` no longer lose an outlet that a
  custom outlet's `GetRoutes` shows while its table is read, and no longer fail with a
  `NullReferenceException` when that read hides or moves an outlet already counted: the names are
  made again. Apps that don't ask for route names don't change. From the review of #225.
- Docs: routing.md says that a link written with two slashes, such as `Link("//cdn.example.com/x")`,
  goes to a path on this site since 0.23.0, where it used to go to another host; for another site, use a
  plain `<a>` with an absolute `https://` URL. From the review of #231.
- Docs: headless-libraries.md says which tab is the tab stop of `Tabs` after a keyed `@foreach`
  moves the tabs while the selected one is disabled. From the review of #185.
- `createDomHost().dispose()` also removes the host's `popstate` listener from the window, and disposes what a custom
  `history` returned from `onPopState`, once, whether `app.close()` or `dispose()` comes first. For an app that wasn't
  closed with `app.close()`, the listener stayed for the life of the page, called the old app on every back or forward
  step, and kept its memory.
  Counter (Oz, Brotli): `netwasm.page.mjs` +38 B (+133 B raw), `Counter.wasm` unchanged.
- Templates: `<Lazy piece="…">` makes a component named `Lazy` only where that plain name means the component: in the
  component's own namespace or one inside it, or with an alias (`@using Lazy = Kit.Lazy`, also a `global using`).
  Everywhere else it is the built-in lazy view. Which one it was used to depend on whether some template of the app
  used `@bind-`, and a `Lazy` in another namespace of the project, or in a library, could break the build of an app
  that uses the built-in tag. From the review of #190.
- `[Computed]` on a property of a class, struct or record nested in a `.nwui` file's `@code` block is now
  build error `NWUI024`, as on the component's own properties; before, it compiled and never cached. The
  message names the nested type to move to the component's C# file.
- `app.Mount<App>()` failed to compile (CS0246) when `App` was written in a `.nwui` file: the
  generated interceptor named the component without its namespace. It now resolves the name as
  the call does.
- `NetWasmApp.CreateBuilder()` failed on pages that create their own DOM host (`createDomHost`)
  and pass it to `open()`: the host had no `baseUri`.
- `Router.BeforeUnload` with several apps on one page: each `createDomHost()` now has its own `beforeunload` listener.
  They shared one, so an app that turned its warning off also turned it off for the others. `dispose()` removes it too:
  an app that was not stopped first kept asking until the page was closed.
  Counter (Oz, Brotli): `netwasm.page.mjs` -14 B (+42 B raw), `Counter.wasm` unchanged.
- Templates: a row of a template `@foreach` whose bindings throw as it is first shown no longer leaks. A row with only
  bindings and template listeners kept its cloned nodes and its event slot each time, and a signal it had read before
  the error ran it again later.
- An error that escapes an update, because `App.OnError` rethrows it, no longer keeps the update from the page. The
  page was not updated until a later update. The rest of the update's effects now run, the page gets the changes, the
  update's `OnMount` callbacks run, and then the first error is thrown. A `Scheduler.Flushed` handler that throws
  no longer keeps the other handlers from running.
  When a handler calls `Scheduler.Flush()` itself, such an error now comes out when the event is done, as one does
  without `App.OnError`, and no longer from that call.
- Templates: a `<select>` with `@bind` or a bound `value` shows the option that matches from the start, also without
  `NetWasmUIModelBinding`. It came up blank unless the option's text was the same as its value, because the select got
  its value before its options had theirs. It also shows the bound option again when options arrive later. That takes the
  `nwui.binding` browser module, which an app with `@bind` on a select now bundles; other apps don't. See
  [Bind other controls to a field](docs/forms.md#bind-other-controls-to-a-field).
- A `<select>` bound with `@bind` or `BindSelect` whose value is empty, and that has no empty option, shows its first
  enabled option, as HTML does, and writes it to the signal, model or field. It was blank. A value that isn't empty and
  matches no option is still kept, with the select blank. To start with nothing chosen, add an option with an empty
  value.
  Oz, Brotli: Counter +5 B (raw size unchanged). The Interop sample with one bound select, which had no other binding,
  grows by 915 B (2,752 B raw) with this and the fix above, most of it the browser module.
- `NwUi.AspNetCore`: `NetWasmUIClientDir`, the folder the client is built into, can be written without a slash at the
  end. The build then left the client out of the publish output and still succeeded. A relative path is now relative to
  the server project; the client used to be published relative to its own project. Every build empties the folder, so the
  build now stops with an error if the folder contains a project, the server's output or files that aren't a published
  client. The property is now in [Publishing and size](docs/deployment.md#aspnet-core-with-an-api-on-the-same-origin).
- Hydration: a `<select>` whose value matches none of its options keeps that value. The server's HTML can't mark an
  option as selected then, so the browser shows the first one, and hydration took that for the user's choice: it sent
  `input` and `change` events, which wrote the option to the bound signal and ran the app's own handlers.

## [0.23.0] - 2026-12-23

### Added

- `SignalDictionary<TKey, TValue>`: a dictionary whose readers re-run per key. A reader of
  `settings["theme"]` re-runs only when that key is set or removed; `Count` and `Keys` re-run when a
  key is added or removed, `Values` and enumerating on every change, and `Touch(key)` re-runs a
  key's readers after an in-place edit. Writes in
  one batch re-run each reader once. A `@foreach` over its keys updates only the rows whose key
  was added, removed or changed. See "SignalDictionary" in docs/reactivity.md. Apps that don't
  use it don't change: it's a new class, so trimming drops it.
- `[Computed]` properties: `[Computed] public partial int DoneCount { get; }` with its formula in
  `ComputeDoneCount()` caches the value in a `Computed<T>`, worked out once per change and shared
  by every reader. In a component the cache is disposed with the component, so one that reads a
  longer-lived signal doesn't keep the component alive. A read that finds the cache allocates
  nothing. A struct, a record, an interface, a property with a body or setter, a static one, a
  missing formula method and `[Computed]` in a `.nwui` file's `@code` (not supported yet) are build
  error `NWUI024`. See
  "[Computed] properties" in docs/reactivity.md. Apps that don't use it don't change: the attribute
  isn't kept, and the cache helper is trimmed.
- The live event (#227): a handler can act on the event it handles while the browser is still
  dispatching it. `DomEvent.PreventDefault()` cancels the default action from the handler, for
  decisions that depend on what the event holds (accept a drop only of your own type, take a
  paste only when you used it); `ListenerFlags` stay the way to make a fixed decision. New members
  read drag and clipboard data when asked: `DataTransferTypes`, `DataTransferText`,
  `ReadDataTransferText(max)`, `ClipboardTypes`, `ClipboardText` and `ReadClipboardText(max)`.
  They are valid during the handler only: afterwards (an `await`, a kept copy) they return `false`
  or empty values, and a Debug build throws. An event queued while a batch is being applied gets
  `false` too, in every build. Each member can be set with `init` on an event built in code, for
  tests. The payload, the ops and the generated code don't change; the browser side is a new
  module, `nwui.events`, bundled only into apps that call a member. Each dispatch is numbered so
  that a kept copy can't act on a later event, which makes `DomEvent` 4 bytes larger.

- Per-key `preventDefault` (#78): `ListenerFlags.PreventDefaultKeys` with a key list prevents the
  default action only for the keys a handler handles, so arrow keys, Home and End don't scroll the
  page while Tab, typing and shortcuts keep working:
  `On("keydown", OnKey, ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown Home End")`. The list
  holds `KeyboardEvent.key` values (`Space` for the space bar); a plain key matches with Ctrl, Alt
  and Meta up, with or without Shift, and `Alt+ArrowDown` or `Shift+Tab` match those modifiers; a
  single character matches in either case, so `Ctrl+K` is Ctrl+K with or without Shift.
  Repeats are prevented, and nothing is prevented while an input method composes text. New
  overloads: `Html.On`, the `Listener` constructors and `Template.Listen` take the list after the
  flags, and `OnDocument` and `OnWindow` after `within`. Existing calls compile unchanged and mean
  what they did. In templates, `@onkeydown:preventKeys="ArrowUp ArrowDown"`; an
  unknown modifier, or a separator other than a space, tab or line break, is `NWUI003` (in C#, an `ArgumentException`). The list is checked in the browser, as the browser decides before
  C# runs; it is sent only with the flag, so other listeners, their ops and the generated code of
  templates without the modifier don't change. The primitives use it: `Tab` and `AccordionTrigger`
  prevent their arrow keys, Home and End only; `MenuTrigger` and `SelectTrigger` prevent
  ArrowDown and ArrowUp; `ComboboxInput` and `MultiComboboxInput` prevent ArrowDown and ArrowUp,
  also with Alt; `CommandInput` prevents ArrowUp, ArrowDown, Home, End, PageUp, PageDown and Enter.
  Counter (Oz, Brotli): `Counter.wasm` +25 B (+243 B raw), `netwasm.page.mjs` +252 B (+592 B raw),
  for reading and checking the key list in `dom.mjs`.

- Navigation guards. `Router.BeforeNavigate(nav => …)` runs before every navigation, and
  `Router.BeforeLeave(…)`, called while building a page, runs only when a navigation would dispose
  that page. A guard can allow, refuse or `nav.Redirect(path)`; it can answer later
  (`ValueTask<bool>`), and a newer navigation cancels `nav.CancellationToken`. `nav.ToMatch`
  lists the target's routes with their `Meta` before any page is built. A refused back or forward
  step is undone with `history.go`, so the history stays intact. After 20 redirects in a row the
  navigation is dropped and reported to `App.OnError`. `Router.NavigateAsync`
  tells whether a navigation happened. Without guards, navigation runs the same code as before.
- `Router.BeforeUnload(() => isDirty)` turns on the browser's own "leave site?" prompt while it
  returns true. See "Navigation guards" and "Warning before the tab closes" in docs/routing.md (#109).
- Menu and Select typeahead work without `TextValue` (#83). An item whose content is only text
  uses that text; for other content, typeahead reads the item's rendered text once per opening
  (on a closed Select trigger, once per typed search), at the first key typed, without its `aria-hidden` parts (a `MenuItemIndicator`, an icon), so it
  follows text that changes between openings. A `SelectItem` whose content is only text also shows that text in `SelectValue`
  instead of its `Value`. `TextValue` stays the override for rich content.
  - `element.GetText()`: the element's text as a person reads it, read synchronously like
    `GetRect()`. Hosts answer it through the optional `IDomTextQueries`; an app that never calls
    it keeps none of it. `TestRenderer` supports it.
  - `Slot(string)`, `Slot.Text` and `[SlotText]`: a slot of plain text that a component can read
    while building and on the server. A template passes content that is only text
    (`<MenuItem>Save</MenuItem>`) this way only to slot properties marked `[SlotText]` (the Menu
    items' and `SelectItem`'s), so other templates compile as before.
- Reloading the current page, opt-in: `Router.Reload()` throws the shown page away and builds it
  again, keeping the layouts around it (`Reload(RouteLevel.All)` rebuilds from the outermost
  `Routes`). `Link(href, reload: true, …)`, `NavLink(…, reload: true, …)` and `<Link reload>` in
  templates reload when they point at the page shown, and `Route(…).ReloadOnSameLink()`
  makes any navigation to the current path reload. A reload is a navigation of kind `Reload`, so
  guards can ask first. It adds no history entry and scrolls to the top unless the path has a
  `#fragment`. A link to the current page still does nothing by default. See "Reloading the
  current page" in docs/routing.md (#109).
- `Html.DocumentOrder(nodeIds, order)`: the indices of nodes in the order they are in the DOM, for
  a component whose parts register as they are built (#91). Same rules as the other DOM reads;
  a host that cannot tell keeps the order given. Hosts answer it through the new optional
  `IDomOrderQueries.ComparePosition`, which `BrowserDomHost` and the test host implement.
- Lazy routes and views with NetWasm code splitting (#182; needs NetWasm.Sdk 0.17 and
  `<NetWasmCodeSplitting>true</NetWasmCodeSplitting>`). See [Lazy routes and views](docs/code-splitting.md).
  - `Html.LazyPage(piece, p => …)`: a route page whose code is the piece `<App>.<piece>.lazy.wasm`, fetched the first
    time the page is shown. It converts to the `Func<RouteParams, Node>` that `Route` takes.
  - `Html.Lazy(piece, () => …)`: the same for any view, a region of its parent like `Suspense`.
  - `.Fallback(…)` on both, shown while the piece loads. A failed load goes to the nearest `ErrorBoundary`, whose
    `Reset()` loads the piece again.
  - `Html.PreloadLazy(piece)`, and `Html.PreloadLazyOn(piece)` for a link: preloads on `pointerenter` and `focusin`.
  - `<Lazy piece="…">` in templates, with an optional `Fallback` slot. A `<Lazy>` tag is the built-in one only with
    a `piece` attribute and when the project has no component named `Lazy`, so a template that uses a `Lazy`
    component of its own compiles as before.

  All of it is new API: no existing method, parameter or type changes, and `Route`, `Routes` and `RouteOutlet` are
  untouched. Without code splitting, each lazy view builds its content at once. Apps that don't use these helpers
  compile to the same Wasm as before. Startup preloading (`NetWasm.UI.Preload.targets`) no longer adds links for `*.lazy.wasm`
  files, which would have downloaded every piece at startup.
- Focus and announcements after a navigation, opt-in (#238; WCAG 2.4.3 and 4.1.3): `RouterOptions`, passed to the
  new overloads `Router.Install(history, options, basePath)`, `BrowserApp.Start(root, routerOptions, …)` and
  `AddRouting(options, basePath)`. After a navigation to another path commits, `Focus = true` moves focus to `main`,
  or without one to the first heading (`h1`–`h6`) in document order; `FocusTarget` is a CSS selector tried first.
  The target gets `tabindex="-1"` only when it has none, and is focused with `preventScroll`. `Announce = true`
  writes the new `document.title` into a visually hidden `aria-live="polite"` region the router adds, cleared first
  so the same title is read again. Neither acts on the first page, a query-only change, a `#fragment` jump, the
  path already shown or a reload. Off by default; the existing overloads don't change, and `Install(history, null)`
  still means the base path. The code is created only when an option is on, the router's navigations don't check
  for it, and the browser code is a module of its own, `nwui.announce` (`announce.mjs`), bundled only into apps that
  turn an option on. Counter (no options, Oz): `Counter.wasm` the same size and code; only two callback export names
  differ, as they carry method numbers of `NetWasm.UI.Browser` that its new methods move. JavaScript unchanged. See
  [Focus and announcements](docs/routing.md#focus-and-announcements).

- `BrowserApp.Start(root, services, routerOptions, selector, basePath)`: app-wide services and router options
  together, which before needed the `NetWasmApp` builder. It shares the code of the two overloads it combines;
  `routerOptions` and `services` are checked for null before anything starts. Counter (Oz): the same raw size and
  code; only two callback export names differ, as they carry method numbers of `NetWasm.UI.Browser` that the new
  methods move (2 bytes of `Counter.wasm`, +45 B Brotli). JavaScript unchanged.

- A hook for packages to contribute to prerendered pages: while a route renders,
  `globalThis.nwuiPrerender` offers `parse`, `insert` and `options` (set with `NetWasmUIPrerenderOption`
  items), so a package can put content into nodes the app created. The core keeps the page well-formed
  and does not sanitize. See [Contributions from packages](docs/architecture.md#contributions-from-packages).

- Scroll position with events, on request (#263): a listener with `ListenerFlags.ScrollPosition` gets
  `DomEvent.Scroll`, a `ScrollPosition` with `Top`, `Left`, `ScrollHeight`, `ScrollWidth`,
  `ClientHeight`, `ClientWidth`, `Bottom` (`Top + ClientHeight`) and `Remaining` (what is left to
  scroll: about 0 at the end, where a fractional `Top` under zoom can leave 0.5 or -0.3, so test it
  with a small threshold such as `Remaining <= 1`), of the element it is on, or of the page for a document or window listener,
  so a scroll handler doesn't read them back from the DOM. It works with delegated, direct,
  template-row, document and window listeners, and with key lists. Listeners without the flag send
  nothing more, and the position is read from the event only when `Scroll` is asked for. The page
  side is `scroll.mjs`, a browser module bundled only into apps that read `Scroll`.
  Counter (Oz, Brotli): `Counter.wasm` +84 B (+99 B raw), `netwasm.page.mjs` +89 B (+177 B raw).

- Docs: C# IntelliSense in `.nwui` files with [SharpLsp](https://github.com/Nimblesite/SharpLsp)
  0.40.2 or later (`"sharplsp.templates.extensions": [".nwui"]`): hover, completion, go to
  definition, references, rename and errors while you type, in VS Code and other LSP editors. See
  [IntelliSense with SharpLsp](docs/templates.md#intellisense-with-sharplsp).

- Server Functions: results in JSON or MessagePack, from plain classes and records. The generator writes
  the codecs for each contract's result types, following System.Text.Json's defaults (camelCase,
  constructors, `init`/`required`, `[JsonPropertyName]`, `[JsonIgnore]`, `[JsonPropertyOrder]`), so the
  JSON is unchanged for existing clients. `AddServerClient<T>(o => o.UseMessagePack())` makes the
  browser ask for MessagePack; the server answers each request in the format it asks for, from the same
  endpoint, and `AddServerService<T, TImpl>(o => o.….UseMessagePack())` writes a server-rendered page's
  results in it. `UseJson(MyJsonContext.Default)` on both sides keeps a System.Text.Json context for
  types the codecs don't support. New build errors: `NWUI207` (unsupported result type) and `NWUI208`
  (options not a lambda at the call, or a conditional format). See "Result types" and "JSON or
  MessagePack" in docs/server-functions.md.
- Server Functions on NetWasm wasi:http servers (part of #191). The new package
  `NwUi.ServerFunctions.Server` (`net10.0` and `net10.0-netwasm`) holds the server side that does not
  depend on a host: guards, server filters and JSON/MessagePack negotiation. `NwUi.ServerFunctions.AspNetCore`
  builds on it. Its `ServerFunctionHost` serves contracts from a wasi:http component (`wasmtime serve`)
  or any host that speaks `HttpRequestMessage`:
  `new ServerFunctionHost().Add<IQuoteApi, QuoteStore>(o => o.AllowAnonymous())`, then
  `await host.TryHandleAsync(request)` in `Handle` (null for paths that are not routes; 405 with
  an `Allow` header listing the route's methods for other methods), and `host.AddTo(services, request)` for a server render that calls
  the same guarded service in the process. `Add` is rewritten at compile time like `AddServerService`.
  Without ASP.NET Core, callers are anonymous unless the app passes a `ClaimsPrincipal`;
  `RequireAuthorization("policy")` throws there. See "NetWasm wasi:http" in docs/server-functions.md.
- Server Functions: `options.Authorize(call => …)` authorizes with a callback that sees the call's
  user, operation and request headers, on both hosts. A denied call is `Unauthenticated` or `Forbidden`.
- Server filters: `IServerFunctionFilter.InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)`
  runs around calls after authorization and argument validation, on HTTP and in-process calls alike, for
  logging, metrics or exception mapping. Add one per contract with `options.AddFilter(filter)`, or for every
  contract with `services.AddServerFunctionFilter(filter)` (ASP.NET Core) or `host.AddFilter(filter)`.
  Global filters run outside per-contract ones. A filter can answer a call itself by setting
  `context.Result` without calling `next`. See "Server filters" in docs/server-functions.md.
- Server Functions: writes and complex arguments. See "Commands", "Arguments", "Invalidation" and
  "Optimistic concurrency (409 Conflict)" in docs/server-functions.md.
  - Commands: a contract method without an attribute is a `POST` command; `[Command]` sets
    `Method = ServerMethod.Put`/`Patch`/`Delete`, `Path`, `Idempotent` (on by default for `PUT` and
    `DELETE`) and `Invalidates`. Commands return `Task`/`ValueTask` (204) or a result. Their non-path
    arguments are the body, an object keyed by parameter name in JSON or a positional array in
    MessagePack; `DELETE` has no body. Contracts can return `ValueTask` and `ValueTask<T>`.
  - IDs are optional: `[Query]` and commands default to `{contract}.{method}` in kebab case
    (`INotesApi.ListAsync` is `notes-api.list`), and no longer need a version suffix. The signature
    includes the method, so `GET` and `DELETE` can share a path.
  - Arguments: plain classes and records as command bodies; in queries, `Guid`, enums, `DateTime`,
    `DateOnly`, `TimeOnly`, `TimeSpan`, `decimal` and objects flattened one level into the query string;
    `Guid` path segments. `[Range]`, `[Required]`, `[StringLength]`, `[MinLength]` and `[MaxLength]` on
    arguments and object properties are checked before the call on both paths; other validation
    attributes are a build error.
  - CSRF protection on both hosts: commands need the `NwUi-Contract` header (400) and a JSON or
    MessagePack body (415), and bodies are limited by `MaxRequestBodySize` (1 MiB by default, 413).
    Commands answer with `Cache-Control: no-store`.
  - `[Invalidates(nameof(ListAsync))]`, `[Invalidates(typeof(IOtherApi), nameof(IOtherApi.M))]`,
    `[Invalidates(typeof(IOtherApi))]` and `[Command(Invalidates = [...])]`: after a command succeeds,
    the client refetches the active shared queries of those operations, also of other contracts. Targets
    are checked at build time (`NWUI209`) and reach the client as operation IDs.
  - `ServerFunctionError.Conflict` (409) and `ServerConflictException`, for edits whose data changed in
    the meantime. The browser throws a `ServerConflictException` too.
  - `ServerOperation` describes each operation at run time: `Method`, `IsQuery`, `Idempotent`,
    `Invalidates`, `HasBody`.
- NwUi.Data: commands and invalidation. See "Commands" and "Invalidation" in docs/data.md.
  - `Command<TResult>` and `Command<TArgs, TResult>` (`Pending`, `Error`, `Result`, `RunAsync`,
    `Reset`), and generated `Api.XxxCommand()` helpers for commands.
  - `QueryClient.Invalidate(QueryKey)`, `Invalidate(string operation)` and `Invalidate(Func<QueryKey, bool>)`
    refetch the matching active queries, with or without Server Functions.
  - `QueryKey.With` for `Guid`, `decimal`, `DateTime` and `TimeSpan` (enums as `(long)value`), and
    `QueryKey.Operation`.
- `dotnet new netwasm-ui-hosted --fullstack --server netwasm` (with or without `--ssr`) creates the
  fullstack app with a wasi:http server: `WeatherStore` reads `weather.json` from an embedded resource
  and a `ServerFunctionHost` serves `IWeatherApi`. It was rejected before.
- Server Functions: retries and idempotency. See "Retries and idempotency" and "Client filters" in
  docs/server-functions.md.
  - Client filters: `IServerClientFilter.SendAsync(ServerRequestContext, next)` runs around each call
    in the browser and sees the operation, the idempotency key, headers (`SetHeader`), the try
    (`Attempt`) and the result or exception; it can answer without the server by setting `Result`.
    Add them per contract with `AddServerClient<T>(o => o.AddFilter(filter))`. A filter returns a `Task`;
    a contract without filters sends directly.
  - `ServerRetryFilter`, on by default: queries and idempotent commands are retried on `Unavailable`
    (network error, timeout, 502–504) and `InProgress`, twice, with exponential backoff and jitter
    (100–200 ms, then 200–400 ms). `Retry-After` in seconds replaces the backoff, up to
    `MaxRetryAfter` (10 s). Never on 4xx, `Conflict`, `ContractMismatch`, `Failed` or cancellation, and
    never for other commands. `UseRetries(filter)` changes it per contract, `UseRetries(null)` turns it
    off, and `[Query(Retries = n)]`/`[Command(Retries = n)]` per operation.
  - Idempotency keys: each call of an idempotent command sends a random `NwUi-Idempotency-Key`,
    reused across its retries. Both hosts run the command once per key (per user and operation),
    replay the stored response to repeats (`NwUi-Idempotent-Replay: true`), answer 409 `InProgress`
    with `Retry-After: 1` while the first still runs, and refuse a key reused with other arguments
    (400). `IServerIdempotencyStore` with `MemoryServerIdempotencyStore` as the default (10 minutes,
    10,000 keys, single instance); replace it through DI on ASP.NET Core or
    `ServerFunctionHost.IdempotencyStore` on wasi.
  - `ServerFunctionError.InProgress`, `ServerFunctionException.RetryAfter`, `ServerOperation.Retries`
    and `ServerOperation.IdempotencyKeyHeader`.
  - `NWUI210`: `Retries` below `-1`, or above `0` on a command that is not idempotent.
  - Cost: the Weather client grows by 9,811 bytes raw / 2,112 Brotli with JSON (1,492 Brotli with
    MessagePack, 1,377 with `NwUi.Data` queries). The retry filter (about 1,600 Brotli) is only linked
    when a contract has something to retry, and the idempotency key only with an idempotent command.
- Server Functions: streaming queries. A `[Query]` can return `IAsyncEnumerable<T>`, and the browser
  reads it with `await foreach` while the server is still producing items. See "Streaming" in
  docs/server-functions.md.
  - Items are framed: NDJSON (`application/x-ndjson`) with JSON, a value sequence with MessagePack.
    The stream ends with an end frame, so a cut connection is `InvalidResponse` rather than a short
    list; a failure after the first item arrives as an error frame and is thrown from `await foreach`
    as `ServerFunctionException`. Errors before the first item get a normal status.
  - ASP.NET Core and `ServerFunctionHost` (wasi:http) flush as items are produced; SSR enumerates the
    implementation directly, through the same authorization and filters.
  - Retried only before the first item (client filters see `Operation.IsStream` and `HasResult` set
    once it has arrived; the items after it are read outside the filters); breaking out of the loop
    or cancelling ends the request. NetWasm's browser `HttpClient` streams `fetch` bodies, so no
    JavaScript is added.
  - `ServerOperation.IsStream`, `ServerClient.StreamAsync<TItem>`, a `ServerOperation<TResult>`
    constructor overload with `bool stream`,
    `ServerServiceRegistration.AddStreamOperation`/`GuardStream` (used by generated code).
  - `NWUI211`: a command returns `IAsyncEnumerable<T>`, or a streaming query has `Transfer = true`.
    `NWUI209` now also reports `[Invalidates]` naming a streaming query.
  - Cost: none for an app without streaming queries (its client `.wasm` is byte-identical). One
    streaming query adds 67,967 bytes raw / 13,375 Brotli to the Weather client (SsrBench
    `--variant functions-stream`); only the frame reader of the app's format is linked.
- Caching for queries, opt-in on `[Query]` (part of the Server Functions and `NwUi.Data` previews).
  See "Caching" in docs/data.md and docs/server-functions.md.
  - Client cache in `NwUi.Data`: `[Query(StaleTime = 30, CacheTime = 300)]` (seconds), or
    `new QueryRequest<T>(key, fetch) { Cache = new QueryCache { StaleTime = …, CacheTime = … } }`.
    `CacheTime` keeps an entry for that long after its last reader leaves; a reader that comes back
    within `StaleTime` of the last load gets the value without a request, and later sees it while one
    shared load runs (stale-while-revalidate). Readers of a key share the shortest `StaleTime` and the
    longest `CacheTime`. Override one read with `Api.ListRequest(…) with { Cache = null }`.
    Invalidation marks kept entries stale (they load on the next read) and still loads active ones;
    `QueryClient.Clear()` drops kept entries too. Server renders ignore the cache.
  - HTTP caching: `[Query(HttpCache = HttpCacheMode.Private, MaxAge = 60)]` (or `Public`) sends
    `Cache-Control: private|public, max-age=N` and a strong `ETag` (a hash of the encoded body), and
    answers a matching `If-None-Match` with `304 Not Modified` on ASP.NET Core and `ServerFunctionHost`.
    Every Server Functions response sends `Vary: Accept`. Streams, commands and errors always send
    `no-store`. The browser's `fetch` revalidates with its own HTTP cache, so the client has none.
  - `NWUI212`: a negative time, `MaxAge` without `HttpCache`, a caching option on a stream, or
    `HttpCacheMode.Public` on a contract whose options don't call `AllowAnonymous()` or that requires
    authorization. Registration also throws for `Public` on a contract that is not anonymous.
  - New API: `QueryCache`, `QueryRequest<T>.Cache`, `QueryAttribute.StaleTime`/`CacheTime`/`HttpCache`/
    `MaxAge`, `HttpCacheMode`, and an `AddOperation` overload with `cache` and `maxAge` (generated code).
  - Cost: apps that set no caching option and don't use `NwUi.Data` are byte-identical. An app with
    `NwUi.Data` queries but no cache grows by 424 bytes raw / 127 Brotli (SsrBench `--variant queries`):
    null checks in the shared entry and the `Cache` slot on `QueryRequest<T>`. The cache itself (policy,
    clock and timers) is linked only into apps that create a `QueryCache`: the first query with
    `StaleTime`/`CacheTime` adds 4,724 bytes raw / 927 Brotli (`--variant queries-cache`). Entries
    without a cache allocate nothing more and schedule no timers.
- Realtime events, preview: new packages `NwUi.Realtime` (browser) and `NwUi.Realtime.AspNetCore`
  (server) push server events into the same `EventChannel<T>` components already use for local
  events. See docs/realtime.md and designs/0006-realtime.md.
  - Event types are plain DTOs marked with the empty `IRealtimeEvent` interface. The generator finds
    every marked type the client sees, emits its codecs and registers an `EventChannel<T>` for it.
    `builder.Services.AddRealtime(o => o.UseMessagePack().Receive<A>())` picks the format and
    optionally limits the set. Subscribe as for local events:
    `Inject<EventChannel<OrderUpdated>>().Subscribe(…)`.
  - One shared Server-Sent Events connection per app (`EventSource`, default path `/_nwui/live`),
    opened when the first channel gets a subscriber. Delivery is at most once; after a reconnect
    `EventChannel<RealtimeReconnected>` fires so the app can refetch. Unknown event types and
    signature mismatches are ignored.
  - Server: `AddRealtime(…)` and `MapRealtime()`, `IRealtimePublisher.PublishAsync(evt,
    Audience.All|User(id)|Group(name)|Partition(id))`, server-side groups (`IRealtimeGroups`),
    heartbeats and a pluggable `IRealtimeBus` backplane (in memory by default). Subscribing needs
    `RequireAuthorization(…)` or an explicit `AllowAnonymous()`.
  - Multi-tenant: `PartitionBy(ctx => …)` runs at subscribe time (null rejects the connection),
    and every audience stays in the sender's partition unless the server names another.
  - Browser-to-browser publish is opt-in per type with `AllowClientPublish<T>(audiences, policy)`
    and `RealtimeClient.PublishAsync`, under the command CSRF rule, a body limit and a
    `LimitPublish` hook. The sender's own connection is skipped unless `IncludeSelf`.
  - Transport-neutral: `IRealtimeTransport` (browser), `IRealtimeServerTransport` and `IRealtimeBus`
    (server); SSE is the default (`UseSse()`). ASP.NET Core only for now.
  - Diagnostics `NWUI213` (options not literal calls), `NWUI214` (duplicate `Receive<T>`), `NWUI215`
    (duplicate event ID), `NWUI216` (abstract or generic event type, invalid ID); unsupported members
    are `NWUI207`.
  - Cost: apps that don't reference the package get no realtime code. One subscribed event type
    adds 14,096 bytes raw / 3,178 Brotli of `.wasm` and 825 bytes of JavaScript to the Weather
    client (SsrBench `--variant realtime`). Each further subscribed type adds 2,793 bytes raw
    (the record included), and a type that is only registered about 1.4 KB; `Receive<T>()`
    drops the ones an app doesn't use.
- Push invalidation, preview: new packages `NwUi.ServerFunctions.Realtime` (shared project and
  browser) and `NwUi.ServerFunctions.Realtime.AspNetCore` (server). When a command with
  `[Invalidates]` succeeds, the server pushes the invalidated query IDs over the app's `NwUi.Realtime`
  connection, and the other browser apps invalidate them as if they had run the command: another
  user's open list loads again and renders the change. See "Push invalidation from the server" in
  docs/data.md and the new `samples/LiveOrders`.
  - Setup: `builder.Services.AddRealtime(); builder.AddServerInvalidation();` in the browser,
    `services.AddRealtime(…); services.AddServerInvalidation();` on the server. The contract doesn't
    change, and a `Receive<T>()` list doesn't have to name the invalidation event.
  - Only an operation ID (and optionally a query key) is sent, never data; each app refetches with
    its own authorization. Pushes stay in the caller's realtime partition (multi-tenant apps), and
    skip the calling app (it sends its connection ID in the `NwUi-Realtime-Connection` header).
  - Browser: pushes that arrive close together are applied once (100 ms plus 0–50 ms jitter);
    active queries refetch and keep their value meanwhile, kept ones are marked stale, operations
    the app doesn't read are ignored, and after a reconnect every query is invalidated.
  - `query.HoldRemoteChanges()` returns a `HeldQuery<T>` for edit forms: it keeps the value it
    loaded while the shared query (and every list) updates, and sets `Changed` / `ChangedValue`
    when the data changed elsewhere; `Accept()` takes the new value. The app's own commands are
    applied at once. Readers that don't hold pay nothing.
  - `[BroadcastInvalidations(InvalidationAudience.User|None)]` limits a command's push to the
    caller's own connections or turns it off (default `All`, the whole partition).
    `IServerInvalidator` pushes from jobs and webhooks, by operation or by key, with
    `InPartition(tenant)` outside a request.
  - Generated `…Queries.<Name>Key(args)` helpers build a query's key without the api, the same on
    the client and the server (`OrdersApiQueries.GetKey(42)`).
  - Diagnostic `NWUI217`: `[BroadcastInvalidations]` on a query, on a command without
    `[Invalidates]`, or with an unknown audience.
  - Cost: apps that don't reference the packages are unchanged (SsrBench `functions`, `queries`,
    `queries-cache` and `realtime` byte-identical). In the Weather client, push adds 12,407 bytes
    raw / 2,905 Brotli over a hand-written realtime event that refetches the query, and 29,844 /
    6,654 over `queries`; holding one reader adds 1,954 / 609 (SsrBench `--variant push`,
    `push-hold`). No breaking changes.

- Server Functions: the browser sends calls with NetWasm.Browser's `IFetchClient` (`Fetch.Default`),
  the browser's `fetch`, instead of `HttpClient`, so an app whose own code doesn't use `HttpClient`
  no longer has it in the Wasm. SsrBench Weather `functions`: 1,945,267 → 1,055,393 bytes raw
  (448,052 → 254,398 Brotli); every Weather variant loses about 199 KB Brotli, 37–44 % of its download
  ([benchmarks](docs/benchmarks.md#fetch-transport)). New: `new ServerClient(IFetchClient fetch, string baseUri[, filters])`,
  an `IFetchClient` registered in the app services is used by `AddServerClient`, and
  `services.UseServerHttpClient(http)` sends through an `HttpClient` you choose, with its handlers
  (it costs nothing in apps that don't call it). `NwUi.ServerFunctions` depends on `NetWasm.Browser`.
  The hosted template's `WeatherApi`, `samples/Hosted` and `samples/Fetch` use `IFetchClient` too.
  See [Transport](docs/server-functions.md#transport-fetch-in-the-browser).

- `Element.ScrollTo(left, top)` and `Element.ScrollBy(x, y)`, and `Html.ScrollWindowTo` and
  `Html.ScrollWindowBy` for the page (#264), take numbers and scroll at once whatever the CSS
  `scroll-behavior` says; `ScrollBy` is relative, so it keeps a scroll the user made in the
  meantime. On the server they do nothing. The page side is `scrollto.mjs`, a browser module
  bundled only into apps that scroll in code. In `NetWasm.UI.Testing`, `TestElement.ScrollTop` and
  `ScrollLeft` record the position, and `TestRenderer.Scroll` and `TestRenderer.ScrollWindow`
  scroll as a user would and fire `scroll`, with `DomEvent.Scroll` filled in for the listeners that
  ask for it (`ListenerFlags.ScrollPosition`) and null for the others, as in a browser. An element's
  scroll doesn't bubble but is captured, as in a browser: capture listeners on the window, the
  document and the element's ancestors run first, so a test that scrolls a container repositions an
  `AnchoredPanel`. Scrolling an element that is no longer in the document throws, as dispatching
  an event at it does. All take left
  before top, and so does the `ScrollPosition` constructor, now `(left, top, scrollWidth,
  scrollHeight, clientWidth, clientHeight)`.
  Counter (Oz, Brotli): `netwasm.page.mjs` +45 B (+148 B raw); `Counter.wasm` has the same code
  and size; two callback import names carry shifted method numbers (+44 B compressed).
- `Scheduler.AfterFlush(action)` is public (#265): inside an update the action runs once the update's
  changes have reached the host, and many requests in one update can share one run; outside an
  update it flushes and runs at once. It runs in the scope that asked for it, so `Use`, `Inject` and
  error boundaries work in it, and a server render skips it, as `OnMount`. See "Lifecycle" in
  docs/reactivity.md. Counter (Oz, Brotli): unchanged.

### Changed

- `KeyedList` finds duplicate keys with the `Dictionary<object, int>` it already uses instead of a
  `HashSet<object>`, so the module no longer carries a set used only there. No behavior or API change.
- Keyed lists (`For`, `Each`) keep each row's entry in a slot array with a free list, mapped from its key by the
  `Dictionary<object, int>` the diff already uses, instead of a `Dictionary<object, Entry>` and a `List<Entry>`
  kept for them alone. A moved row moves an int, and an item rendered again reuses its slot. No API change.
- A keyed list whose row throws while rendering, with no `ErrorBoundary` to catch it, now stays as the page
  shows it. The exception still reaches the caller. Rows that left before the throw stay gone. Rows built for
  the change but not yet on the page are cleaned up, and their keys are forgotten. A row rendered again for
  a new item that throws leaves the list, and the next change renders that item afresh. Before, the list
  could later remove a node that belonged to someone else (an id reused by a `Show` next to it), bring back
  a row that had left, or throw `NullReferenceException` or `KeyNotFoundException` on the next change.
- Upgrade note for apps that set `NetWasmUIAddDomModule=false` and pass their own host to `open()`:
  since resize observations carry the element's rect (#271), an app that uses `Html.OnResize`
  (also through `Accordion` or `AnchoredPanel`) imports `nwui.resize`, and the build stops with
  `NWSDK108` until the app declares `<NetWasmJavaScriptModule Include="nwui.resize"
  HostSupplied="true" />` and the page passes `resize.mjs` (`$(NetWasmUIResizeModulePath)`) to
  `open()`. See [Embedding](docs/embedding.md).
- Docs: [Embedding](docs/embedding.md) and the `NWSDK108` entry in
  [Troubleshooting](docs/troubleshooting.md) cover the `HostSupplied` declaration for `nwui.files`,
  `nwui.announce`, `nwui.events` (`DomEvent.PreventDefault()` and the drag and clipboard members) and
  `nwui.scroll` (`DomEvent.Scroll`), which an app that passes its own host must declare like `nwui.dom`. "SignalDictionary" in docs/reactivity.md says that `ReplaceAll`
  keeps the dictionary's order rather than the entries', and to read a key under a check of another
  key with `TryGetValue`. Follow-ups from the reviews of #284 and #287.
- **Breaking (Server Functions, preview):** in the browser, `AddServerClient` sends with `fetch` and no
  longer uses an `HttpClient` registered in the app services. Before:
  `builder.Services.Add(new HttpClient(new AuthHandler()) { BaseAddress = api });` was used by every
  server client. After: move the handler's work to a client filter
  (`AddServerClient<T>(o => o.AddFilter(new AuthFilter()))`, which sets the header with
  `context.SetHeader`), or keep the handler with `builder.Services.UseServerHttpClient(http);`, which
  brings `HttpClient` back into the Wasm. On .NET (server rendering, tests) a registered `HttpClient`
  is still used.
- **Breaking (Server Functions, preview):** browser calls have no 100-second `HttpClient.Timeout`;
  `fetch` waits until the browser or network gives up. Before: a call that hung failed as
  `Unavailable` after 100 s. After: pass a token with a deadline
  (`new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token`) where one matters.
- **Breaking (Server Functions, preview):** an `IFetchClient` registered in the app services is now
  used by `AddServerClient`, before the browser's own `fetch`. Apps that registered one for their own
  code send their server calls through it too.
- On .NET, the `HttpClient` transport reads responses as soon as the headers arrive
  (`ResponseHeadersRead`) for every call, not only streams. Results are unchanged.
- **Breaking (template, preview):** the hosted template's `WeatherApi` and `HttpWeatherApi` take
  `(IFetchClient fetch, string baseUri)` instead of an `HttpClient`, and `NwUiApp.Client` references
  `NetWasm.Browser`. Before: `new WeatherApi(new HttpClient { BaseAddress = new Uri(origin + "/") })`.
  After: `new WeatherApi(Fetch.Default, origin + "/")`. Existing apps are unaffected; to shrink one,
  make the same change and stop using `HttpClient`.

- `EventChannel<T>` is a thin typed facade over a new non-generic base class `EventChannel`,
  which holds the handlers and the publish loop. Subscribing to a further `EventChannel<T>`
  (with a lambda) costs 1,060 bytes raw instead of 5,121.
  - `HasSubscribers` moved to the base class. Source code that uses it compiles unchanged, but
    assemblies built against an earlier version must be rebuilt.
  - `Publish` of a value-type event boxes it once.
- `Services` (`Inject`, `Add`, `AddLazy`) stores entries as objects keyed by the service's
  `Type`, so each injected service type costs about 1.3 KB less `.wasm`. No API change.
  SsrBench Weather: `functions` −4,297 bytes raw, `queries` −6,148.

- **Breaking (Server Functions, preview):** every query without `HttpCache` answers with
  `Cache-Control: no-store`. Before, queries of anonymous contracts sent no `Cache-Control`, so
  browsers and proxies could cache them by their own rules. To let them keep a result, opt in:
  before `[Query] Task<Price[]> PricesAsync(…)` (no header); after
  `[Query(HttpCache = HttpCacheMode.Public, MaxAge = 60)] Task<Price[]> PricesAsync(…)`
  (`public, max-age=60` and an `ETag`). Responses also carry `Vary: Accept`.
- **Breaking (Server Functions, preview):** queries and `PUT`/`DELETE` (and `Idempotent = true`)
  commands are retried. Before: an `Unavailable` failure reached the caller at once. After: it reaches
  the caller only after two retries. Keep the old behavior with `AddServerClient<T>(o => o.UseRetries(null))`
  or `Retries = 0`. `new ServerClient(http, baseUri)` retries too; pass `[]` as filters to send
  directly. A command marked `Put`/`Delete` that is not safe to run twice should be a `Post`.
- **Breaking (Server Functions, preview):** `ServerClient.OnCommandSucceeded(Action<ServerOperation>)`
  is replaced by client filters; `NwUi.Data`'s invalidation is a generated filter. Before:
  `client.OnCommandSucceeded(op => …)`. After: a filter that runs `await next(context);` and then its
  code when `!context.Operation.IsQuery`. `ServerClient.Register(services, create, initialize)` is
  replaced by `Register(services, create)` and `Register(services, create, filters, filter)`, and the
  `ServerOperation<TResult>` constructor takes a trailing `retries`; both are used by generated code,
  so rebuild projects that use the generator.
- Server Functions: the options lambda of `AddServerClient` may call `AddFilter(…)` and
  `UseRetries(…)` with any argument that doesn't use the options (`NWUI208` allowed only format calls
  before).

- **Breaking (Server Functions, preview):** a contract inherits `IServerContract` instead of having
  `[ServerContract(typeof(ApiJson))]`, and its results need no JSON context. Replace
  `[ServerContract(typeof(ApiJson))] public interface IWeatherApi` with
  `public interface IWeatherApi : IServerContract`, and delete the context if nothing else uses it (or
  keep it with `UseJson(ApiJson.Default)` on the client and the server). `ServerOperation<T>` no longer
  has `Result`, `Serialize` or `Deserialize`: transfer with the `NwUi.Data` query helpers, or a resource
  serializer of your own. A result type the generated codecs don't support (`char`, polymorphic types,
  converters) is now `NWUI207`; `NWUI205` is retired. Transfer state is versioned by format too
  (`json:` or `mp:`), so pages rendered before the upgrade are fetched once in the browser.
- **Breaking (Server Functions, preview):** `ServerServiceOptions`, `ServerServiceRegistration`,
  `ServerRequest` and the other types the generated server code uses moved from
  `NwUi.ServerFunctions.AspNetCore` to `NwUi.ServerFunctions.Server`, in the same namespace. Apps that
  reference `NwUi.ServerFunctions.AspNetCore` get the new package with it and only need to rebuild, so
  the generator rewrites `AddServerService` against the new members. Code that called those members
  directly (they are meant for generated code) changes:
  - `ServerRequest.Context` (the `HttpContext`) is gone: a guard or filter reads the caller from
    `ServerCallContext` (`User`, `GetRequestHeader(name)`, `Services`, `CancellationToken`).
  - `ServerServiceRegistration.MapGet(endpoints, operation, invoke)` and `AddCodecs(...)` are replaced by
    `AddOperation(operation, json, messagePack, invoke)`, which serves the operation on every host.
  - `AuthorizeAsync(services, operation)` and `Fail(services, operation, exception)` take the call's
    `ServerCallContext` instead of an `IServiceProvider` and the operation.
  - `ServerServices.Register(..., map)` takes `createGuard` (a guard factory) instead of a mapping callback.
- **Breaking (NwUi.Data, preview):** `QueryRequest<T>` takes only the key and the fetch; the source and
  the transfer are `init` properties, so a reader can change one with `with`. Before:
  `new QueryRequest<Quote[]>(key, fetch, source, transfer)`. After:
  `new QueryRequest<Quote[]>(key, fetch) { Source = source, Transfer = transfer }`. Generated helpers
  are unchanged for callers.
- **Breaking (NwUi.Data, preview):** `QueryKey.Create(operation)` keeps the operation apart from the
  arguments (`QueryKey.Operation`), so invalidation can find every key of an operation. Keys and their
  transfer encoding are unchanged; code that parsed `ToString()` to find the operation reads
  `Operation` instead.
- **Breaking (Server Functions, preview):** a contract method without `[Query]` or `[Command]` is a
  `POST` command instead of the build error `NWUI201`. Contracts that compiled before are unchanged.
  `[Query]` no longer requires an ID: `[Query("weather.forecast.v1")]` keeps its URL, and `[Query]`
  uses the default ID. Generated proxies call `ServerClient.SendAsync(operation, codec, path,
  argumentsCodec, arguments, idempotencyKey, ct)` with a codec for every operation; rebuild projects that use the
  generator.
- samples/Ssr: the quotes page adds a quote with a command, `IQuoteApi.AddAsync`, which invalidates
  the list.
- samples/Ssr: `IQuoteSource` is a Server Functions contract, `IQuoteApi`, served by `AddServerService`
  on ASP.NET Core and by `ServerFunctionHost` in Ssr.Wasi. `/api/quotes` answers JSON (or MessagePack)
  instead of text.

- NetWasm.UI writes and reads UTF-8 (op strings, event payloads, URL percent-encoding) with a small encoder of its
  own instead of `Encoding.UTF8`, which brought the base library's whole encoder and decoder into the Wasm module.
  The bytes are the same, lone surrogates and invalid input included (U+FFFD, as `Encoding.UTF8` and the browser
  give). No API change. Long event values (a `textarea`'s `input`) decode 16 ASCII bytes at a time, as
  `Encoding.UTF8` does; reading a value is a few ns to 0.1 µs slower than with `Encoding.UTF8` for a short value,
  about 4 µs for 10,000 bytes of Japanese and 11 µs for Russian (see Render protocol in docs/architecture.md). The
  .NET server build still writes op strings with `Encoding.UTF8`, which is faster there for long non-ASCII text and
  costs no download. An app that uses `Encoding.UTF8` itself now brings the base library's encoder on its own and
  grows slightly: +2,035 B raw and +762 B Brotli for the Fetch sample.

- Typeahead (Menu, Listbox, Select) and the built-in filter of `Command` ignore case in every script,
  as `StringComparison.OrdinalIgnoreCase` does: `é` finds `Élan`, `д` finds `Дом`, `ω` finds `Ωμέγα`,
  and a letter outside the BMP matches its other case. Before, only ASCII letters ignored case. There is
  still no culture: an accent is a different letter, so `e` doesn't find `é`. The casing data is the
  same the router already uses for paths.
- History entries the router adds carry `{ nwuiPos: n }` as their `history.state` instead of
  `null`, so a back or forward step a guard refuses can be undone exactly. Once the router listens
  for back and forward, it also adds `nwuiPos` to an entry that has none when it first sees it (the
  first entry, a plain `<a href="#section">` link's, or one an app pushed itself), keeping any other
  fields of that state (#109).
- Keyed lists: a `string` item is compared by value, as a value type is. A keyed `@foreach` row,
  a template row or an `Each` row whose key gets an equal string that is another object (a
  constant put back, a string built again, string keys fetched again) is kept, with its focus,
  typed text and component state; it used to be disposed and built again. Other classes, records
  included, are still compared by reference even when they override `Equals`: an `Equals` by Id,
  or a record with a mutable member, would call a newer object with changed data equal and keep
  showing the old one. See "Rows of an `@foreach`" in docs/templates.md. Counter (Oz):
  `Counter.wasm` +113 B raw, for the string check in the keyed list's item comparison (+29 B
  Brotli against main at the time of writing; the Brotli delta moves with main); the JavaScript
  doesn't change.

- `Html.OnResize` handlers get the element's new rect with each observation (#262): `dom.mjs` sends its
  `getBoundingClientRect()`, so a handler no longer makes a synchronous `GetRect` call for each one
  (a host that sends no rect is still asked). `dom.mjs` also keeps observations per element, so an
  observation or a removal touches only that element's handlers, and an element with several
  handlers is observed once. The rect is read by `resize.mjs`, a browser module bundled only into
  apps that observe sizes, and travels in the event record every event has, so dispatching events is
  unchanged. Hydration moves an element's observations to the server's or the prerendered node.
  Counter (Oz, Brotli): `Counter.wasm` unchanged, `netwasm.page.mjs` +46 B (+188 B raw).

### Fixed

- Bindings inside an `@if`, a list row, a `<Dynamic>` or a routed page no longer run before the `@if`, list or route
  that is about to remove them. Setting a value to null could run `@user.Value!.Name` inside `@if (user.Value != null)`
  first and throw a `NullReferenceException`, depending on the order the effects had last run in, or on the order of
  the writes in a batch (#299). While such a branch or list waits to update, the effects inside it now wait for it;
  other effects keep their order. Counter grows by about 0.9 KB (0.2–0.4 KB Brotli).
- Templates: `Title="@null"` or `"@default"` on a `Prop<T>` prop no longer fails with `CS0121` (the getter
  `() => null` fit both of `Prop`'s getter constructors). It is now passed as a fixed value; `@null` for
  a `Prop<int>` is a C# error at the attribute.
- Templates: the error for an unclosed `<Link>` no longer suggests `<link>`, the HTML element for stylesheets.
- Docs: seven XML doc links (`<see cref>`) that named a method with more than one overload now name the overload they
  mean, so the solution builds without CS0419 warnings: `Router.Install` (twice), `AddRouting`,
  `AddServerClient<T>` (three times) and `Lifecycle.Invoke`. Docs only; the code doesn't change.
- Server rendering: placing a row in a list no longer searches the rows already there. A keyed list's first render,
  rows added to a list that already has rows, and a replaced row cost time in proportion to the rows placed, not to
  the square of the list's length: adding 10,000 rows to a list of 10,000 took 124–135 ms and now takes about 6.5 ms,
  and a list page of 10,000 rows renders 20–50% more often per second. The HTML is the same. `HtmlNode` keeps sibling
  links, as the DOM does; a reference node that isn't a child now throws `InvalidOperationException`.
- Primitives: Tabs and Accordion leave the arrow keys, Home and End to the browser while Ctrl, Alt or Meta is held.
  Alt+ArrowLeft (Cmd+ArrowLeft on a Mac), which goes back in the history, also moved to another tab, or moved the
  focus in an Accordion with `Vertical="false"`, and Ctrl+Home moved both while the page scrolled.
- Primitives: the Accordion's keys follow the order its items are shown, also after a keyed `@foreach` moves them or an
  `@if` adds one between others, as in Tabs and the other primitives (#91). They followed the order the items were built in.
- Server rendering: a page gets its route's title, as a prerendered page does. It kept the shell's `<title>`, so
  search engines and link previews saw the same title on every page. The title is the one set after the page's data
  loaded, written as escaped text, with the shell's own title in `<meta name="nwui-title">` for the app to restore.
  `ServerRenderer.InjectIntoPage` and `MapNetWasmUI` write the same bytes. A page without a title, or a shell without
  `<title>`, is unchanged.
- Server rendering: an error that reaches no `ErrorBoundary` or `App.OnError` (an async `@bind:after` that fails after
  its handler returned, say) goes to the app's `ILogger` under `MapNetWasmUI`, with its stack trace and the requested
  path (without its query string), beside the cleanup errors. It went to standard error with its type and message only. Without `MapNetWasmUI`'s
  logger, standard error on .NET now gets the whole exception after the same first line. The browser and WASI build
  is unchanged, and a request allocates nothing for this.
- Server rendering: a cleanup error under `MapNetWasmUI` is logged with the requested path without its query string,
  as an error that reached no handler is. It logged the path given to the render, query string included, so a token
  in the URL reached the logs, and a path that `configure` rewrote was logged in place of the one requested. The
  render still gets the query string.
- Cutting a long keyed list of `<li>` rows down to a few of its keys no longer takes about 40 s in
  WebKit: 10,000 rows down to 3. WebKit renumbers every list item after a removed `<li>`, whatever
  removes it, so removing many rows from the front was quadratic there; clearing or replacing such a list
  cost the same. A keyed list (`Each`/`For`, `@foreach` with `@key`) now detaches all the rows that leave
  before it disposes any, and in WebKit the browser host does those removals last first. Other engines
  remove front to back, as before (Firefox pays the other way, for every row before a removed one). Rows
  that stay keep their element, focus and state, and rows are disposed in list order, but a row's cleanup
  now runs when all the leaving rows are out, not only its own. Rows removed ahead of rows that stay still
  cost WebKit one step per `<li>` that stays after them. Rows that animate out (`AnimateExit`) are removed
  as before, so a long list of them is still slow in WebKit. When other code took the
  first row of a replaced or cleared list off the page, or moved the list's end marker before it or into another
  element, the host now removes nothing. It used to throw, or remove content outside the list. Counter (Oz, Brotli), with the next
  entry's fix: about 390 B less (5 KB raw): `netwasm.page.mjs` +110 B, `Counter.wasm` -500 B, as the module now holds the
  list's update code once, not twice.
- Keyed lists: a row cleanup that throws (when `App.OnError` rethrows it) no longer breaks the list. The other rows
  that left weren't disposed, rows with a new item kept showing the old one, and the list kept rows that were no longer
  on the page, so its next change could fail. The list now finishes the change, then throws the first error. When
  a row's render throws, the rows built before it are all cleaned up, and an error from that cleanup no longer hides
  the render's: an `ErrorBoundary` shows the render's error, and it is the one thrown when nothing handles either.
  A row cleanup that unmounts the app ends the change there.
- Server rendering: finding the mount element in the page skips scripts, styles, textareas, titles and comments, as
  the browser's parser does. An inline script that named the mount (`'<div id="app"></div>'`) before the real one got
  the render written into the script's string, and a `</div>` inside a script, style or comment in the mount ended it
  early. The lookup stays linear however many scripts and comments the page holds.
- Server rendering: the mount lookup reads `<!-->` and `<!--->` as empty comments, as the parser does, instead of
  comments that run to the next `-->`, and a `<` in a quoted attribute value inside the mount (`title="<script>"`)
  starts no script, comment or end tag. A quoted `>` in a script's or style's own start tag doesn't start its
  text either. It stays linear.
- Lazy routes and views: `PreloadLazyOn` tries once per element, so a piece that keeps failing isn't fetched again on
  every hover; opening the page still loads it and reports the error. `Lazy`, `LazyPage`, `PreloadLazy` and
  `PreloadLazyOn` throw `ArgumentException` for a piece name no build could split. docs/code-splitting.md says what to do
  when a piece fails its integrity check after a new deployment, and samples/LazyRouting reloads the page then.
- Keyed lists keep focus when they move a row. A reorder that moved the row holding the focused
  element (a tab, a button, an input) blurred it to `<body>`, so a keyboard user lost their place.
  Rows already on the page now move with `Element.moveBefore` where the browser has it, which keeps
  focus, CSS animations and iframes. Elsewhere, or when `moveBefore` refuses the move, the row that
  holds focus stays in the page and the rows between it and its new place move around it, so no
  blur or focus event fires and the caret, the selection and an IME composition are kept.
  Counter (Oz, Brotli): `netwasm.page.mjs` +268 B (+928 B raw), `Counter.wasm` unchanged.
- A reactive cycle is stopped per effect: once an effect runs more than 1,000 times in one update and
  the effects that queued it lead back to it, it is disposed, and an `InvalidOperationException`
  ("Reactive update cycle detected: ...") goes to its `ErrorBoundary` or `App.OnError`, like an exception
  from its run (with neither, the update rethrows it once the DOM is up to date). Effects that only follow
  the cycle, such as a keyed list, keep running. The guard used to count every effect's runs together up to 100,000, so a
  cycle next to a 10,000-row keyed list froze the page for about 6 s; the exception escaped the event
  handler's boundary, the DOM ops of that update were not sent, and the effect stayed subscribed, so the
  next write froze the page again (in Wasm, a second uncaught throw ended the program). Now that cycle
  stops after about 1,000 list walks. An effect that needs more than 1,000 runs to settle in one update
  is now taken for a cycle. The Counter sample's .wasm at Oz grows by 915 B raw (117 B
  Brotli).
- Templates: a numeric character reference to a UTF-16 surrogate (`&#xD800;` to `&#xDFFF;`,
  such as one half of `&#xD83D;&#xDE00;`) is now a template error, NWUI001, at the reference.
  It crashed the source generator. Write the character's own code point (`&#x1F600;`) or the
  character itself. Other references compile as before.
- Router: a navigation guard that throws during a back or forward step (synchronously, or an async
  guard that faults or cancels itself) puts the URL back on the page still shown, as a refusal
  does. The URL used to stay on the step's target while the app kept the old page. The exception
  still reaches the caller or `App.OnError` as before.
- Router: an app path that starts with two slashes, as `https://site//example.com/x` gives, stays a
  path on this site. `Router.Href` puts `/.` in front of it (the browser drops it, so the address
  bar is unchanged), so links, `Navigate` and the URL a refused back step puts back no longer point
  at the host `example.com` or make the history throw a `SecurityError`. If putting the URL back
  fails anyway, the error goes to `App.OnError` and no longer replaces a guard's own exception.
- Primitives: the keys follow the order items are shown in Tabs, Menu, Select, Combobox,
  MultiCombobox and Command, also after a keyed `@foreach` moves them, an `@if` adds one between
  others, or one leaves (#91). They followed the order the items were built in. Opening a Select
  or a combobox starts on the first enabled option shown.
- Primitives: the option a Combobox, MultiCombobox or Command highlights while typing is the first enabled one shown.
  It was the first one built, so when a keyed `@foreach` kept some rows and built others, Enter picked an option further
  down the list. Rows filtered in the app no longer have to be keyed by the query; rows keyed that way work as before.
  Keep keying results from a server by the result they came with: when they only change order, the highlight doesn't follow.

## [0.22.0] - 2026-12-18

### Added

- `dotnet new netwasm-ui-hosted --fullstack [--ssr]` (preview, #199, completes #191): the hosted
  Weather app built on the Fullstack Preview parts. See [Start from the template](docs/ssr.md#start-from-the-template)
  and [design 0001](designs/0001-fullstack-architecture.md).
  - Shared holds the page (with `--ssr`), DTO, `[ServerContract]` interface and JSON context;
    Server holds a cancellable `WeatherStore` (reads a packaged `weather.json` once and caches it,
    returning fresh copies per call) registered with
    `AddServerService` and `MapServerFunctions`; Client starts with `NetWasmApp.CreateBuilder()`,
    `AddServerClient<IWeatherApi>()` and `AddQueries()`. The page reads `Api.GetForecastQuery()`.
    The client proxy, hand-mapped endpoint and keyed serialization of `--ssr` are gone (the client
    `WeatherApi.cs` and 16 lines of the shared one).
  - `--fullstack` alone renders in the browser: the page lives in Client, the server serves
    `index.html` with `MapNetWasmUI()`, and the query calls the API. `--fullstack --ssr` renders on
    the server (`AddNetWasmUI`, `MapNetWasmUI<AppRoot>()`) and hydrates. `--fullstack --server netwasm`
    is rejected with a message and creates nothing. Other template choices are unchanged.
  - The client `.wasm` is 39,079 bytes smaller raw (6,653 Brotli) than the `--ssr` Weather app, with
    the same 24 requests until the first click. A render makes no loopback request and hydration
    makes no API request.
  - `SsrBench weather --variant fullstack --checks 1` publishes the generated app from a local feed
    and checks it in Chromium at `/` and under a path base: the forecast without JS, the same
    root, rows and button after a delayed Wasm start, request counts for SSR, hydration, Refresh,
    a client visit and history, partial render, queue fallback and concurrent users. CI runs it on
    the packed packages. `--throughput 1` adds requests per second and server allocations per
    request at 1, 8 and 64 concurrent requests. See [Fullstack template](docs/benchmarks.md#fullstack-template).
  - `tests/PackageConsumers/CartApp`: a cart and product app compiled against the packages in CI.
    It checks that a client singleton is shared by mounted roots and pages, that the server
    creates one scoped cart per request, and that `BrowserApp.Start` startup still builds.

- Shared queries (preview, #198, part of #191): reads that several components share, loaded once
  per server render and transferred to hydration. See [Shared queries](docs/data.md) and
  [design 0005](designs/0005-queries-and-hydration.md).
  - `NwUi.Data`: `Query.Create(request)` returns a `Query<T>` (`Value`, `Latest`, `State`,
    `Loading`, `Error`, `Refetch()`) that shares one load per `QueryKey` among its readers and
    disposes with the calling component. A result is transferred only with a `QueryTransfer<T>`
    (a version and a codec); the browser takes it during hydration instead of loading again, and a
    value with another version loads again and reports through `QueryClient.OnDiagnostic`.
    `builder.AddQueries()` registers the browser app's client; server renders need no
    registration (one client per render).
  - When a Server Functions contract project references `NwUi.Data`, the generator adds
    `{Contract}Queries` helpers: `Api.GetForecastQuery()` keys the read with the operation's ID and
    arguments and transfers it under the operation's signature when the operation allows it.
  - NwUi: `HydrationData` (record and take transferred values), `LoadTracker` (count a library's
    loads as pending loads of the render and of `Suspense`) and `Scheduler.Untracked(…)` for data
    libraries; `TestRenderer.Hydrate(root, state)` (NwUi.Testing) builds a root from a server
    render's state.
  - `SsrBench weather --variant queries` and `WasmBench queries`: `NwUi.Data` adds 4,739 bytes
    Brotli of `.wasm` to the Server Functions Weather client (the measured variant is 11,311 smaller,
    because it no longer uses the template's own JSON helpers); reading `Value` allocates nothing.
    See [Shared queries variant](docs/benchmarks.md#shared-queries-variant).

- Server Functions (preview, #197, part of #191): typed reads that server renders call directly and
  the browser calls over HTTP, generated from a shared interface. See
  [Server Functions](docs/server-functions.md) and [design 0004](designs/0004-server-functions.md).
  - `NwUi.ServerFunctions`: `[ServerContract(typeof(JsonContext))]` and `[Query("id.v1", Path = …,
    Transfer = …)]` on an interface; the source generator writes `…Operations` metadata (ID,
    route, arguments, JSON codec, transfer policy) and, at `AddServerClient<T>()` on
    `NetWasmAppServices`, a typed HTTP proxy. Unsupported contracts are build errors
    `NWUI201`–`NWUI206`.
  - `NwUi.ServerFunctions.AspNetCore`: `AddServerService<T, TImpl>(options => …)` registers the
    implementation behind a guard that authorizes (`AllowAnonymous()` or `RequireAuthorization(…)`,
    required) and validates the arguments (`[Range]`, `[Required]`, `[StringLength]`,
    `[MinLength]`, `[MaxLength]`) on both the in-process and the HTTP path;
    `MapServerFunctions()` maps only registered contracts. Failures are `ServerFunctionException`s
    with a `ServerFunctionError`, internal exception details are not sent, and an
    `NwUi-Contract` header turns a stale client into `ContractMismatch`.
  - `NetWasmAppServices.BaseUri` (NwUi): the builder's base URI, for extensions that register
    services.
  - `SsrBench weather --variant functions` (and `--publish-only 1`, run in CI) migrates the hosted
    `--ssr` template's Weather API: +5,152 bytes Brotli of `.wasm` against the hand-written client.
    See [Server Functions variant](docs/benchmarks.md#server-functions-variant).

- Concurrent server rendering on ASP.NET Core (#196, part of #191). `MapNetWasmUI` renders requests
  in parallel, each on its own runtime state (#194), behind one FIFO `ConcurrencyLimiter` per app;
  a render that awaits data no longer blocks the others. See
  [Concurrent renders](docs/ssr.md#concurrent-renders) and [design 0002](designs/0002-concurrent-ssr.md).
  - `builder.Services.AddNetWasmUI(options => …)` (NwUi.AspNetCore) configures
    `NetWasmUIOptions`: `PermitLimit` (default 64 renders at a time), `QueueLimit` (256 waiting
    requests) and `QueueTimeout` (1 s); invalid values throw at startup. A request that finds the
    queue full or is not admitted in time gets the client shell, as before.
  - `app.MapNetWasmUI<TRoot>()` builds the root from the request's services (scoped services
    included). The existing `MapNetWasmUI(root, …)` overload uses the same limiter.
  - A render keeps its permit until every load it started has finished, even after its page was
    sent on `ServerRenderOptions.Timeout`, so `PermitLimit` also caps concurrent data access and the
    request's scoped services outlive the loads. An aborted request gives back its permit or queue
    slot.
  - Meter `NetWasm.UI.AspNetCore`: `nwui.ssr.active`, `nwui.ssr.queued`, `nwui.ssr.renders` (tag
    `outcome`: full, partial, rejected, aborted, failed) and `nwui.ssr.queue.duration`.
  - `SsrBench run --permits N --queue-limit N`; `verify` checks that B renders in full while A awaits
    its data, and the shell and FIFO order of a saturated limiter.

  On the SsrBench endpoint at 64 concurrent requests, full renders per second   go from 177 to 8,505
    (`io`), 89 to 4,820 (`nested`), 521 to 1,479 (`list`) and 49 to 3,529 (`mixed`, which no longer
    falls back to the shell); p95 latency for `io` drops from 394 to 10 ms (new baseline
    `benchmarks/SsrBench/baselines/ssr-7c34395.json`). Direct `RenderAsync` is unchanged. The browser and NetWasm server builds are unchanged: the Counter sample's Wasm is
  byte-identical. See [Server rendering](docs/benchmarks.md#server-rendering).
- An application builder with app-wide service lifetimes (#195, part of #191). See
  [One app, several roots](docs/services.md#one-app-several-roots-netwasmappcreatebuilder) and
  [design 0003](designs/0003-application-builder.md).
  - `NetWasmApp.CreateBuilder()` (NwUi.Browser) returns a `NetWasmAppBuilder` (NwUi) with
    `Services`, `BaseUri` (resolved once from the DOM host's `basePath` or `<base href>`),
    `OnStart`, `OnStop` and `Build()`. Extensions such as server clients and queries build on this
    public surface.
  - `NetWasmAppServices`: `AddSingleton<T>()` and `AddSingleton<TService, TImpl>()`, rewritten by
    the source generator with constructor injection like `AddLazy`, `AddSingleton<T>(factory)`,
    `Add<T>(instance)` and `AddServiceProvider`. A singleton is created once per app, shared by
    every root and page, and disposed by `Stop()`; instances you add are never disposed.
  - `NetWasmApplication.Mount<TRoot>(selector)` mounts a root in a child scope of the app scope and
    adopts prerendered markup when the element has the hydration marker. `Stop()` unmounts every
    root, runs the stop callbacks and disposes the singletons; a new app can start afterwards.
  - `builder.AddRouting(basePath)` installs the browser router when the app starts and removes it
    and its `popstate` listener on `Stop()`. Without it nothing references browser history.
  - `NetWasmApp.Run<TRoot>(selector)` mounts one root with no services or routing.
  - `samples/AppBuilder`: two roots sharing a singleton, prerendered and hydrated.

  `BrowserApp.Start` is unchanged. Counter (`Oz`) with `NetWasmApp.Run` is 3,080 bytes Brotli
  smaller than with `BrowserApp.Start`; legacy startup changes by −15 bytes Brotli in the Wasm and
  +50 in `netwasm.page.mjs`. See [Client size](docs/benchmarks.md#client-size).
- `benchmarks/SsrBench`: the server-rendering baseline for the fullstack work (#193, part of #191).
  It times `ServerRenderer.RenderAsync` and a real `MapNetWasmUI` endpoint separately at 1, 8 and
  64 concurrent requests (a synchronous page, a 1,000-row template list, I/O that suspends, a child
  load started by its parent and mixed fast/slow requests, each request with its own user and
  barriers), classifies every response as full, partial, fallback, aborted or error, and compares
  two runs against a noise threshold (`SsrBench compare`). `SsrBench weather` measures the hosted
  `--ssr` template end to end: bytes, requests and the first working click. `SsrBench verify` and
  new unit tests check today's one-render-at-a-time gate in CI; timings stay off shared runners.
  See [Server rendering](docs/benchmarks.md#server-rendering).
- Per-render runtime state on .NET (#194, part of #191). Each `ServerRenderer` render (and so each
  ASP.NET Core request) gets its own renderer, scheduler, effects, router, ids, transfer state and
  error handler, bound only while its code runs; static templates are shared. The rendering gate
  stays (concurrent renders are #196). A `Signal` belongs to the render that creates or first uses
  it, and using it from another render throws before anything is read, compared or written. New
  `RenderLocal<T>`: one value per app in the browser and per render on a server, for a library's UI
  environment state; NwUi.Primitives keeps the dismiss-layer stack in one. The browser and NetWasm
  server builds keep plain static fields: no per-signal work, and the Counter sample's Wasm is
  byte-identical (348,958 raw, 93,973 Brotli). A finished render's state is cleared and reused by
  the next, so a render allocates no more than before. See [State ownership](docs/ssr.md#state-ownership).

  If a server render used a signal kept in a static field or a singleton, the second render now
  throws `InvalidOperationException` (before, it showed the first user's state to the second).
  Move the signal into a scoped store you `Inject`; see the same section. `UseId` and form ids on a
  .NET server now start at 1 in every render, as in the hydrating client; before, they continued
  from the previous render.
- Hooks for packages that extend `.nwui` templates (#175). See
  [Hooks for packages](docs/templates.md#hooks-for-packages) and [Libraries](docs/libraries.md).
  - `NetWasmUITemplateBlocks`: `;`-separated tags of top-level blocks a package owns (`<docs>`,
    `<style>`), in any case. A listed block beside the root element is left out of the component
    and its content is raw text.
  - `NwUiElementAttributes` metadata on a `.nwui` item: attributes, written as in HTML, that go
    on every element of the template and on the `<a>` of `<Link>` and `<NavLink>`. A name given
    twice, or one written on the element as well (both ignoring case), is `NWUI003`; neither is
    chosen silently.
  - `NwUiPrepareTemplates` and `NwUiPrepareTemplatesDependsOn`: targets that set the two above
    during the build, before the compiler reads them.
  - `NwUiPrepareAssets` and `NwUiPrepareAssetsDependsOn`: targets that add `NwUiAsset` items, such
    as a file a package generates; `BeforeTargets="NwUiPrepareAssets"` works too.
  - `AssetPath` on `NwUiAsset`: the path the asset is served and packed at, instead of its path
    below the project. A rooted path, a `..` segment, or two assets at one path (ignoring case) is
    a build error.
  - `NetWasmUIHooksVersion` (`1`), for a package to check that its `NwUi` has these hooks.

  A library with assets that packs its own `build/<PackageId>.targets` now has it packed as
  `<PackageId>.package.targets`, imported from the generated `build/` and `buildTransitive/`
  `<PackageId>.targets`. Its own `build/<PackageId>.props` gets a generated
  `buildTransitive/<PackageId>.props` that imports it, so apps that use the library through
  another package get its props and targets as well as its assets. Without these hooks in use,
  templates compile to the same code as before; no runtime or size change.
- Files (#84, part 3): `BrowserFile` (name, size, type, date and the path inside a dropped folder;
  `Release()` lets the browser drop it early), `DomEvent.Files`, `CarriesFiles` and `FilesCut`, and
  `Binding.BindFile` for an `<input type="file">` bound to a `Model<BrowserFile?>` or, with
  `multiple`, a `Model<IReadOnlyList<BrowserFile>>`. With `NetWasmUIModelBinding` on, `@bind` on a
  file input uses it; bound to a string, it binds the input's value as before. NwUi.Primitives adds
  `DropZone` (a drop area with a browse button, `AllowPaste`, `MaxFiles`, `OnTooMany`),
  `FileEvents.OnDropFiles` and `OnPasteFiles` (dropped folders are walked), and
  `FileValidators.MaxFileSize`, `Accept` and `MaxFiles`; `Validators.Each` applies a validator to
  each item of a list, and `ListenerFlags.PreventDefaultFiles` is new. The browser side is a new
  module, `files.mjs` (`nwui.files`, `$(NetWasmUIFilesModulePath)`), bundled only into apps that
  read files; pages that supply their own modules must pass it once the app reads files. A file read
  in a handler is held by the browser until the handler's scope is disposed; a `DropZone` releases
  at once the files it doesn't pass on. Counter (Oz, Brotli): `Counter.wasm` +189 B (+190 B raw) and
  `netwasm.page.mjs` +234 B, for `dom.mjs` asking whether file support is loaded and laying out
  input data; events without input data are encoded as before. See [Forms](docs/forms.md).
- With `NetWasmUIModelBinding` on, a literal value on a component property takes the property's
  type, as in Blazor: `Step="2"`, `Disabled="true"`, `Placement="Bottom"` (an enum member; `"Bold,
  Italic"` for flags), also for `T?` and `Prop<T>`. This works for components written in C# and as
  `.nwui` templates. Numbers are read in the invariant culture; a value that doesn't convert (`"two"`
  for an `int`, `"256"` for a `byte`) is a build error on the template line. Without the property,
  a literal value is a string, as before. See [Templates](docs/templates.md) (#100).
- Templates: `@bind-` names match the component's property in any case, as HTML attribute names
  do: `<Dialog @bind-open="isOpen" />` sets `Open`. The generator looks the name up among the
  properties of the project's components (templates and C# classes, inherited properties
  included) and of the public components of referenced libraries that use NetWasm.UI. A name
  written exactly, one for an unknown component, and one that two properties match are kept as
  written. Templates and libraries are read for them only while some template uses `@bind-`,
  and libraries again only when the project's references change; the project's C# components
  are read a class at a time, as their events are, so an edit elsewhere doesn't rebuild the set.
- `RouteOutlet`, a public abstract class with the page lifecycle behind `Routes`: `GetRoutes`,
  `Match`, `BuildPage`, `InsertPage` and `RemovePage` can be overridden, and `ShownRoute`,
  `ShownParams`, `Page` and `Outer` tell what an outlet shows and where it's nested. `Routes`
  now derives from it; it is still a sealed `Fragment`. An outlet, `Routes` included, is shown in
  one place at a time: showing the same one in a second place while the first is still there
  throws, and once the first place is gone it can be shown again and builds its page afresh. See
  "Custom outlets" in docs/routing.md (#109).
- Route titles and metadata: `Route(pattern, render, title:, meta:)` (also on `Html.Route`). The
  innermost shown route with a title sets `document.title`, and prerendered pages get it in their
  `<title>`. `Html.PageTitle(...)` sets it from inside a page, from the route's parameters or
  loaded data, reactively, over route titles.
  `IHistory.SetTitle(string?)` (does nothing by default) lets a custom history receive titles.
  `Router.Match` is a signal with the shown routes, outermost first, each with its `Route` and
  `Params`. Several `Routes` side by side (a main area and a sidebar) are all counted.
  With no shown title, the document's own `<title>` comes back. A custom JavaScript history for
  `createDomHost` may take titles over with an optional `setTitle(title)` (null: none).
  See "Titles and meta" in docs/routing.md (#109).
- samples/Routing: a small prerendered app for the router's browser tests.
- `Router.Query`, a signal with the parsed query (`RouteQuery`), modelled on ASP.NET Core's
  `IQueryCollection`: keys ignore case, a key given more than once keeps every value
  (`QueryValues`, like `StringValues`), and `+` is a space. It is built the first time it's read
  and changes only when the query does. `Router.Navigate(path, query:)` adds name and value
  pairs to the path, encoded; pairs with a null value are skipped. See "Query" in
  docs/routing.md (#109).
- Routes can declare their nested routes: `Route(pattern, render, children: [...])` (also on
  `Html.Route`). A route with children is a prefix, so `/settings` works like `/settings/*`, and
  its page renders the children with `Routes()`. The whole table is then known before any page is
  built. See "Declaring children with their parent" in docs/routing.md (#109).
- Route names: `Route(pattern, render, name:)` (also on `Html.Route`), `Router.PathFor(name,
  ("id", "42"))` builds the route's app path with its values encoded and its parents' patterns,
  and `Router.HasRoute(name)` tells whether it's in a table now. `PathFor` throws for a value that
  is empty or a `.` or `..` segment, which browsers would resolve to another path. Names are
  looked up in the tables built now and the `children:` declared under them, so a route table
  shared by many server renders works in each. `PathFor` throws when a name leads to two paths
  (a route declared under two parents, or two routes with one name). A `Routes` shown after the
  names were looked up adds only its own table, so a list whose rows each show a `Routes` and call
  `PathFor` reads each table once. See "Route names" in docs/routing.md (#109).

- `Route.Children` lists the routes declared with `children:`, and `RouteOutlet.Attached()` can be
  overridden: it runs each time an outlet is shown, once `Outer` is known. Together they let a
  custom outlet render declared children as `Routes()` does. See "Custom outlets" in
  docs/routing.md.

### Changed

- App builder: an app started with `NetWasmApp.CreateBuilder()` and `AddRouting()` is 1.6 KB smaller
  raw (0.2 KB Brotli) in Counter, and `Run` and the bare builder shrink too; legacy `BrowserApp.Start`
  is byte-identical (#203). `app.Mount<TRoot>()` with a known root type is rewritten by the generator
  to `app.Mount(new TRoot(), selector)`, so it no longer pulls in `Activator.CreateInstance`. A start
  callback that throws no longer unmounts every root: the app mounted nothing, so it only runs the
  stop callbacks and disposes its singletons. `Stop()` now runs the stop callbacks and disposes the
  singletons even if unmounting throws. The remaining 3.5 KB raw (1 KB Brotli) over legacy startup is
  the builder's start and stop contract; see [design 0003](designs/0003-application-builder.md).
- Server Functions: a generated operation passes the JSON context's typed property
  (`ApiJson.Default.WeatherForecastArray`) to `ServerOperation<TResult>` instead of the context, and
  `Result` no longer looks the type up with `GetTypeInfo(Type)` (#207). The client `.wasm` is about
  1.3 KB smaller raw (up to 0.8 KB Brotli) in the Server Functions and fullstack Weather apps. The
  metadata is now read when the contract's operations class is first used, not on each operation's
  first call. The `ServerOperation<TResult>` constructor (called by generated code) takes a
  `JsonTypeInfo<TResult>` instead of a `JsonSerializerContext`.
- `MapNetWasmUI` keeps up to `NetWasmUIOptions.PermitLimit` cleared render states for reuse
  (was 8, capped at 256), so every admitted concurrent render reuses one instead of allocating it
  (#209). In `SsrBench` at 64 concurrent requests, allocations per render drop by 0.9 to 2.4 % to
  about the 1-request level (1.8 KB on the I/O page, 47 KB on the 1000-row list), and the list page
  has fewer gen 1 (−9 %) and gen 2 (−29 %) collections. An idle server keeps the states its busiest
  moment used: 0.2 MB more for small pages, 3.9 MB more after 64 concurrent 1000-row lists. Taking and
  giving back a state starts at a slot picked from the current processor instead of the first slot,
  so concurrent renders do not contend for the same cache lines: 3–4× faster under contention in the
  new `SsrBench pool` (about 1 µs a pair at 64 threads, against 4 µs), about 15 ns slower alone. Direct
  `RenderAsync`, the NetWasm server and the browser are unchanged.
- Pages that `MapNetWasmUI` renders are sent with `Cache-Control: private, no-cache` (was
  `no-cache`): they can carry per-user query results, so shared caches must not store them (#198).
- `MapNetWasmUI` no longer reads the client's `index.html` (or `shell.html`) from disk on every
  request (#214). It reads the page once, keeps it as UTF-8 parts split at `<base href>`, the mount
  element and `</body>`, and writes them and the render straight to the response (a rendered
  page chunked, without a pass to count its bytes; the shell with a `Content-Length`). With
  `ClientDevServer` running, each rebuild replaces the cached page, so edits to `index.html`
  still show up on reload. In SsrBench the `sync` page renders 5 to 17 times as many pages per
  second (177,470/s instead of 10,542 at 64 concurrent requests) and allocates 11.3 KB instead of
  59.2; the other pages allocate 74 % to 79 % less (`list` 11 % to 14 % less) and use 26 % to 78 %
  less CPU per page.
- **Behavior:** `MapNetWasmUI` no longer renders one request at a time (#196). Code that relied on
  that (a static cache filled during a render, a non-thread-safe singleton a component uses) must
  now be safe for concurrent requests, or set `NetWasmUIOptions.PermitLimit = 1` while you migrate.
  UI code a render starts outside its context (from `Task.Run`, a timer, or after an await with
  `ConfigureAwait(false)`) now throws `InvalidOperationException` instead of using shared state; do
  that work in a `Resource` fetcher and return its result. `ServerRenderer.RenderAsync` and the
  NetWasm server keep rendering one at a time.
- **Breaking for template authors:** the `dotnet new` replacement token in the `netwasm-ui` and
  `netwasm-ui-hosted` templates is now `NwUiApp` (was `NetWasmApp`), so the new `NetWasmApp` API
  survives project-name replacement (#195). Generated apps are unaffected. If you keep a custom
  template derived from these, rename `NetWasmApp` to `NwUiApp` in its `sourceName`, file and
  folder names and contents, except calls to the `NetWasmApp` API. The templates now start with
  `NetWasmApp.CreateBuilder()` and `AddRouting()` instead of `BrowserApp.Start`.
- `Routes()` and `Routes(notFound)`, with no routes passed, render the children declared on the
  route whose page they are in, and throw `InvalidOperationException` anywhere else. Before, they
  rendered an empty table (only the not-found page). A passed array is still always the table, even
  when it's empty, so `Routes(notFound, routesFromConfig.ToArray())` shows the not-found page for an
  empty list as before (#109).
- A change of the query alone keeps the page. Before, `/todos?page=2` → `/todos?page=3` disposed
  and rebuilt the page, against what docs/routing.md said, so a search box that kept its text in
  the URL lost its focus on every keystroke. `RouteParams.SameAs` no longer compares the query,
  and `RouteParams.Query` keeps the query the page was built with. A page that should follow the
  query reads `Router.Query` instead (#109).
- A template row with no setup content (an `@foreach` row of only `@expr` text, bound attributes and
  delegated `@on…` handlers) no longer gets a scope of its own: its list owns and disposes the row
  directly, and the row's event handlers get a scope on its first event, disposed with the row.
  Creating and removing such a row allocates 277 bytes instead of 341, and rendering 10,000 rows
  allocates about 8 % less in all. Context, error boundaries, cleanups, and the timers and channel
  subscriptions a row's handler starts work as before. A new allocation guard covers it.
- The repository builds with NetWasm.Sdk 0.17.0 (was 0.16.1). The Counter sample's Wasm (Release,
  `Oz`) shrinks from 384,746 to 348,443 bytes raw (105,329 to 94,071 Brotli): the SDK no longer
  keeps `AggregateException`'s full formatting. The SDK's runtime JavaScript grows by about 2.2 KB
  Brotli. The size budget is lowered to match.
- The `netwasm-ui` and `netwasm-ui-hosted` templates (all variants) and samples/Hosted pin
  NetWasm.Sdk 0.17.0 (was 0.16.1) in `global.json`, so new apps get the smaller Wasm above.
  **Upgrading:** set `"NetWasm.Sdk": "0.17.0"` under `msbuild-sdks` in your `global.json`; see
  [Compatibility](docs/compatibility.md).

### Fixed

- NetWasm servers under `wasmtime serve` no longer stop serving after about 250 requests (#212,
  part of #191). The wasi:http handlers of samples/Ssr/Ssr.Wasi and of `netwasm-ui-hosted
  --server netwasm` now dispose the request. An undisposed request kept its wasi:http task running
  after the response, so wasmtime neither reused nor freed the instance, and from about request 250
  on (1000 core instances) every request failed with a 500. Instances are now reused for later
  requests. Ssr.Wasi serves 1,444 pages/s at 1 connection and 37,202 at 64 (`/api/quotes`: 3,043
  and 53,270), all successful. Before, even with `--post-return-timeout 200ms` as a workaround, it
  served 524 and 1,083 with errors at 8 or more connections. The Wasm grows by 651 bytes raw (206
  Brotli). Dispose the request in your own `Handle` too; see
  [NetWasm servers under wasmtime serve](docs/ssr.md#netwasm-servers-under-wasmtime-serve).
  `tests/NetWasm.UI.WasiRender` and its E2E tests check that renders overlapping in one instance,
  late loads of a timed-out render, and requests on a reused instance each keep their own state.
- Server rendering: an exception from cleanup after a render (an `OnCleanup` callback, or the
  `Dispose` of a scoped service) is now reported instead of swallowed. `MapNetWasmUI` logs it
  (category `NetWasm.UI.ServerRendering`) after the response and counts it in the new
  `nwui.ssr.cleanup.errors` counter; the page is sent as rendered, and the render permit and pooled
  state are still released. `ServerRenderer.RenderAsync` writes it to stderr. When the render
  itself fails, its error is still the one thrown (#210).
- Server rendering: a scoped service whose `Dispose` throws no longer stops the unmount after a
  render, which skipped the cleanups and disposals of the components, services and roots after it
  and leaked subscriptions to singletons, timers and the like one render at a time. All cleanup
  errors are now reported, not just the first: one as itself, several as an `AggregateException`
  (an app that sets `App.OnError` gets each there). In the browser too, a service whose `Dispose`
  throws no longer stops its scope's disposal (the error goes to `App.OnError`, or is rethrown after
  the update), and `App.Unmount` unmounts every root when one throws. The Counter sample's Wasm is
  unchanged (byte-identical); an app that uses `App.Unmount` and lazy services grows by about 80
  bytes Brotli (#217).
- `MapNetWasmUI` under a path base (`app.UsePathBase("/weather-app")`): a page whose shell has
  `<base href="/">` is sent with `<base href="/weather-app/">`, so its scripts, the router and
  `AddServerClient` requests use the base. Before, the browser loaded them from the site root (#199).
- Hydration: text typed, boxes checked and options selected in server-rendered or prerendered
  controls before the app started now reach their bindings and handlers. The kept edits are sent as
  `input` (and `change`) events once the app has mounted; a field that still has focus gets its
  `change` when it loses focus. Before, the page showed the edit while the bound signal kept the
  server value (#199).
- Templates: with `NetWasmUIModelBinding` off, a signal, form field or model bound to a
  `Model<T>` property of a generic component tag whose type arguments are inferred from it
  (`<GEditor @bind-Value="Nick" />`) no longer fails with `CS0411`. It's passed through
  `TemplateRuntime.ModelOf`, as with model binding on since 0.21.0. Other bound properties are
  passed as before.
- Routing: a `?` inside the `#fragment` is no longer read as the query. `/docs#?a=1` gave
  `RouteParams.Query` `a=1`, so a change of the fragment alone could rebuild the page, and a prefix
  route passed `?a=1` on to its nested `Routes`. The query now ends at the first `#`.
- A document or window listener or a resize observation (`OnDocument`, `OnWindow`, `OnResize`) added
  from an event handler is now removed when that handler's component, or `@foreach` row, goes, even
  when the handler hides the `@if` branch its own element is in; one added from `OnMount` is removed
  with the component or branch that called it. One added in `OnMount` stayed after its component was
  gone, although the docs said it was removed with it, and one added from an event handler had to be
  disposed by hand. Disposing it sooner still removes it at once.
- A timer (`After`) or channel subscription (`EventChannel.Subscribe`) started from an event handler
  is now skipped or ended when that handler's component, or `@foreach` row, goes, as the docs said,
  rather than with the `@if` branch the handler's element is in: a handler that hid its own branch
  lost them at once. Once that branch is gone, they run in the component, for `Use`, `Inject` and
  error boundaries. One started from `OnMount` goes with the component or branch that called it. A
  debounced `@bind` write still waiting when its input goes away is still not made.
- VS Code extension: `@switch` (with its `case`/`default` labels), `@event` and `@attributes` are
  highlighted; they were shown as a plain `@expression` or as text.

## [0.21.0] - 2026-12-11

### Added

- Templates:
  - `@switch (x) { case …: … default: … }` with C# `case` patterns, `when` clauses and stacked
    labels; a case body is markup, text or a component, and `break;` is optional (#103). `@if`,
    `else`, `@foreach` and `@switch` blocks can be written on one line
    (`<p>@if (a) { <b>yes</b> } else { no }</p>`).
  - Fallback content for slots, `@render(Header) { <h3>Untitled</h3> }` and
    `@render(Cell, row) { … }`. The block shows whenever the slot renders nothing: not passed, or
    passed content that currently shows no element and no non-whitespace text (a false `@if`, an
    empty `@foreach`, content leaving through `animate-exit`). It's built only while shown, in a
    scope of its own, and effect reruns cost nothing once no fallback region is shown. See
    [Fallback content](docs/templates.md#fallback-content) (#108).
  - `<DynamicComponent Component="@(editing ? Editor : Viewer)" />` shows the component a factory
    returns, and builds a new one only when the factory changes. HTML attributes, `@on…` and
    `@attributes` on the tag go to the component. In C#: `Html.DynamicComponent(factory, …)`
    (#106).
  - A generic component tag without type arguments infers them from its attributes, as C# infers a
    generic method's: `<ItemSelect Items="@fruits" @bind-Selected="picked">` is an
    `ItemSelect<Fruit>`. A `Prop<T>` given a signal or a template's own `@prop` infers `T` as the
    value's type, as on a tag with explicit type arguments. The generated method sets the tag's
    other attributes, events and slots in the same object initializer, so `required` and
    `init`-only properties work as on an explicit tag, and C# errors on the generated call point at
    the tag. Tags with explicit type arguments generate the same code as before. See
    [Type inference](docs/templates.md#type-inference) (#107).
  - `@event Action<string> Pick;` declares an event. It emits a property `OnPick`, and a parent
    sets it with `@onpick="…"` (any case). A public `On…` property of type `Action`, `Action<…>`
    or `Func<…>` that the parent can set counts too, in a C# component or in `@code`. A name that
    is a DOM event in any case (`Click`, `Select`, `Change`) is never a component event: `@onclick`
    on a component tag stays a DOM listener, and `@event Action Click;` is an error (#105).
  - Warning `NWUI004` for `@onfoo` on a component of this project that declares no event `foo`
    when `foo` isn't a DOM event either. `<WarningsAsErrors>` makes it an error (#105).
  - `@prop required string Title;` emits a C# `required` property, so a tag that leaves it out
    fails with `CS9035`, reported at the tag in the `.nwui` file (#105).
  - `NWUI005` explains a capitalized tag that names no component, next to the C# error at the tag:
    `<Div>` says to write `<div>` (`<LinearGradient>`: `<linearGradient>`), `<Navlink>` suggests
    `<NavLink>`, and a misspelt `<Stpper>` suggests `<Stepper>`. It is reported only when the build
    already fails because C# found no type for the tag, and never when any type or alias of that
    name exists, so a missing `@using` is still reported by C# alone (#134).
- `Provide(context, IReadOnlySignal<T>)` provides a value that changes: `Use` returns the signal's
  current value, and reactive code that calls `Use` follows it (#106).
- `TryUse(context, out value)` returns false instead of throwing when nothing was provided (#106).
- `Computed<T>.Peek()` and `IReadOnlySignal<T>.Peek()` read the value without subscribing, as
  `Signal<T>.Peek()` does. A `Computed` that is out of date is brought up to date first. The
  interface member has a default implementation, so other implementations keep compiling (#81).
- Model binding (#84):
  - In code (part 1): `Model<T>` (a get/set pair, made implicitly from a `Signal<T>` or a
    `Field<T>`, with `Map` to convert and `Modify` to add modifiers), `ModelModifier<T>` (a value
    modifier such as trim or upper-case, written by the app, applied on the way into the model and
    optionally on the way out), `BindOptions` (`Event`, `Debounce`, `After`) and the `Binding`
    class with `Bind` (string, bool, numbers, `DateTime`), `BindRadio` (a fixed value or a
    `Func<T>`) and `BindIn` (a checkbox in a list). They are opt-in: they come into scope with
    `using static NetWasm.UI.Binding;`, and `Html.Bind*` is unchanged. A debounced write is
    written once, and a change to the model from elsewhere cancels a pending one. Apps that don't
    use them carry none of it (Counter's size is unchanged). See [Forms](docs/forms.md).
  - In templates and for every form control (part 2), opt-in with
    `<NetWasmUIModelBinding>true</NetWasmUIModelBinding>`. With it on, `@bind` binds any
    assignable value (a property, a field, a list item) and not only a signal or form field, takes
    `@bind:format`, `@bind:culture` and an async `@bind:after`, and picks a typed binder for the
    element: `BindSelect`, `BindMultiple` (a `<select multiple>`), `BindText` (contenteditable,
    which keeps line breaks), `BindFormatted`, `BindDate`, `BindTime`, `BindMonth`, `BindWeek`,
    typed radio buttons and checkboxes bound to a list, with enums, `DateOnly` and `TimeOnly`. The
    same binders are on `Binding` for code. `BindOptions.AfterAsync` runs after the write; when it
    fails and no `ErrorBoundary` or `App.OnError` handles it, the error is written to the console.
    `DomEvent.IsComposing` (IME composition) and `DomEvent.Values` (a `<select multiple>`'s
    selection) are new, and so is `Op.SetSelectedValues`. Without the property, templates generate
    the same code as before, and `Html.Bind*` and `TemplateRuntime.AttrStr` are unchanged.
    The browser side is a new module, `binding.mjs` (`nwui.binding`), bundled only into apps that
    use these binders or read `IsComposing`/`Values`. Pages that supply their own modules
    (`NetWasmUIAddDomModule=false`, or one host per instance as in
    [Embedding](docs/embedding.md)) must also pass `binding.mjs`
    (`$(NetWasmUIBindingModulePath)`) once the app binds. Counter (Oz, Brotli), which doesn't
    bind: `Counter.wasm` +2 B and `netwasm.page.mjs` +151 B, the hooks `dom.mjs` keeps for the
    module; no change in the bytes allocated per event. Server rendering (NwUi.Server) writes a
    bound select's selected options and a contenteditable element's lines, and hydration keeps a
    bound select's value or selection (or the user's, if they changed it first). See
    [Forms](docs/forms.md).
  - With `NetWasmUIModelBinding` on, an `id` written on an input bound to a form field
    (`<input id="email" @bind="Email" />`) becomes the field's id, so its label, error element and
    `aria-describedby` use it. It replaces an id set on the field in `OnInit`. Inside `@foreach`
    the field keeps the id it generates, so rows don't share one; an id written in a component's
    template must be unique on the page, so use such a component once or leave the id out. Two
    bound inputs that can be on the page together with the same written id are an error
    (NWUI002); inputs in different branches of one `@if`/`else` or cases of one `@switch` can share
    one. Without the property, the field's id is generated as before. See [Forms](docs/forms.md)
    (#101).
- Server-side rendering with hydration (preview), see [Server-side rendering](docs/ssr.md) (#135):
  - New package NwUi.Server: `ServerRenderer.RenderAsync` renders a root to HTML on the server,
    for `net10.0` (ASP.NET Core) and `net10.0-netwasm` (a wasi:http component). It waits for
    pending resource loads and returns the transferred state with the HTML.
  - NwUi.AspNetCore: `MapNetWasmUI(() => new AppRoot())` renders every page request into
    `index.html`.
  - Core: `Resource.Create(key, ...)` stores its value in `TransferState` on the server and reads it
    on the client instead of loading again. `OnMount` and timers do not run on the server.
  - NwUi.Browser: a `data-nwui-hydrate` mount target is hydrated. The client adopts the server's
    nodes and attaches its listeners instead of replacing the page. The hydration code is a separate
    script that only server-rendered pages (inline) and hydrated prerendered pages
    (`nwui.hydrate.js`) include, so other apps do not grow.
  - `ServerRenderOptions.Timeout` (default 2 s) and `QueueTimeout` (default 1 s): a request that
    waits longer than `QueueTimeout` for another render is not rendered (`Rendered` is false), and
    `InjectIntoPage` returns the plain client page.
  - Publish-time prerendering (`NetWasmUIPrerender`) can be hydrated too: with
    `<NetWasmUIHydrate>true</NetWasmUIHydrate>` the app adopts the prerendered nodes instead of
    replacing them, so focus and typed text survive startup. It writes `nwui.hydrate.js` (about
    1 KB Brotli) next to the pages. Off by default: prerendered apps load nothing more.
  - NwUi.Server: `NetWasmUIClientProject` in a NetWasm server publishes the client and embeds its
    files in the component, as resources named `client/<path>`.
  - samples/Ssr: one app served by ASP.NET Core and by a NetWasm wasi:http server
    (`wasmtime serve`), with E2E tests against both.
  - Template: `dotnet new netwasm-ui-hosted --ssr` renders every page on the server and hydrates
    it, with the pages in the Shared project. `--server netwasm` creates a NetWasm wasi:http server
    instead of ASP.NET Core, with or without `--ssr`.
- NwUi.Primitives:
  - Compound `Command` (`CommandInput`, `CommandList`, `CommandItem`, `CommandGroup`,
    `CommandSeparator`, `CommandEmpty`) and `CommandDialog`, a cmdk-style command menu (#96). The
    focus stays in the input and the highlighted item is its `aria-activedescendant`. The built-in
    filter is an ASCII case-insensitive contains on `Value` and `Keywords`; with
    `ShouldFilter="false"` the caller filters. The shortcut that opens `CommandDialog` is up to the
    app. See [Command](docs/headless-libraries.md#command).
  - `MultiCombobox` picks several values from a filterable list and shows them as chips
    (`MultiComboboxLabel`, `MultiComboboxChips`, `MultiComboboxChip`, `MultiComboboxChipRemove`,
    `MultiComboboxInput`, `MultiComboboxContent`, `MultiComboboxItem`, `MultiComboboxEmpty`,
    `MultiComboboxGroup`, `MultiComboboxGroupLabel`). `Values` (`Signal<IReadOnlyList<string>>`),
    `DefaultValues` and `OnValuesChange`; picking toggles an option, keeps the list open and
    empties the input; Backspace in an empty input removes the last value; the listbox has
    `aria-multiselectable="true"`; with `Name`, one hidden input per value. A component of its
    own, so `Combobox` pays nothing for it. Arrow keys between chips are not supported yet (#95).
    See [MultiCombobox](docs/headless-libraries.md#multicombobox).
  - `ComboboxGroup` and `ComboboxGroupLabel` show combobox options under a heading
    (`role="group"` labelled by its label). A group is hidden while none of its options are built,
    so a filter can leave the groups in place; the keys move across groups. A combobox without
    groups pays nothing for them (#94).
  - `FocusScope.ReturnFocus` (`Func<Element?>`) names the element to give focus back to when the
    scope goes away, typically the button that opened it. Safari does not focus a clicked button,
    so a scope opened by a click lost focus on close there. It wins over the element focused
    before; when it is not set or returns null, focus goes back to that element as before (#79).

### Changed

- The repository builds with NetWasm.Sdk 0.16.1 (#98). Its `NWSDK108` requires every module a
  reachable `[JSImport]` names to be supplied. An app that sets `NetWasmUIAddDomModule=false` and
  passes its own host to `open()` must now declare `<NetWasmJavaScriptModule Include="nwui.dom"
  HostSupplied="true" />` (and `nwui.binding` if it binds); see [Embedding](docs/embedding.md).
  The packages still need NetWasm.Sdk 0.16.0 until the next release; see
  [Compatibility](docs/compatibility.md). The Counter sample's Wasm grows by 14.5 KB raw (3.6 KB
  Brotli): the SDK's `AggregateException.ToString` now uses `StringBuilder.AppendFormat` and full
  number formatting, which any virtual `object.ToString()` call keeps. The size budget is raised
  to match.
- **Breaking:** a slot with a context (`<template slot="Row" context="item">`) must be a property
  whose type has a constructor taking `Func<T, Content[]>`, as `Slot<T>` does. The generated lambda
  now declares its `Content[]` return type, so a custom property type whose constructor takes, for
  example, `Func<T, IEnumerable<Content>>` no longer compiles (CS8934); make the property a
  `Slot<T>` or add a `Func<T, Content[]>` constructor. Slots without a context are unchanged
  (#114).
- Templates: `@on…` on an element matches a standard DOM event in any case: `@onClick` and
  `@onKeyDown` listen for `click` and `keydown` (before, `@onClick` listened for a `Click` event
  the browser never fires). Any other name is a custom event and keeps its case (`@onMyEvent`
  listens for `MyEvent`). The same event written in two cases on one element is a duplicate
  handler (#54). The DOM events matched this way now also include `beforematch`, `command`,
  `contextlost`, `contextrestored`, `cuechange`, `pointerrawupdate`, `scrollsnapchange`,
  `scrollsnapchanging`, `securitypolicyviolation`, `selectstart` and `slotchange`, so
  `@onCommand` listens for `command` (#105).
- Templates: a whitespace-only `@if`, `else` or `@foreach` body (`{ }`) renders nothing; it
  rendered a single space before (#103).
- C# errors about a component's type (most often `CS0246` for a tag that names no component, such
  as `<Div>`) are now reported at the tag in the `.nwui` file rather than in the generated
  `.nwui.g.cs`. A closing tag that differs only in case (`<p>x</P>`) now says that tag names are
  case-sensitive, and a closing tag for a void element (`</br>`, `</link>`) says it has none (#119).
- A template element with a static `class` or `style` and `@attributes` no longer writes that value
  again when the attributes add no class or style: it is already in the markup. With 1,000 such
  components that is 2,000 fewer `SetAttribute` ops (one per static `class` and `style`). When the
  attributes do add one, it is still written once, joined with the static value. Generated code
  calls the new `TemplateRuntime.Splat` for this; `Html.Splat` in code still always writes its
  `baseClass`/`baseStyle` (#128).
- `Use` and `Inject` work in effects, reactive lambdas, event handlers, `OnMount`, timers and
  `EventChannel` handlers, where they threw. They resolve from the scope the code belongs to: an
  `EventChannel` handler from where it subscribed, not from the publisher, and a callback prop from
  the component that invokes it. Inside a `Computed` and after an `await` they still throw (#106).
- `SetInterval` started in an effect, and `OnWindow`, `OnDocument` and `OnResize` added from an
  effect, `OnMount` or an event handler, run in that component's scope, so errors reach its error
  boundary instead of `App.OnError` (#106).
- An `EventChannel` subscription made in an event handler is removed once that handler's component
  is gone (at the next message), instead of staying in the channel (#106).
- An exception thrown by an effect's cleanup (`OnCleanup` inside an effect) now goes to the error
  boundary around where the effect was created, as exceptions from the effect's runs do, instead of
  always going to `App.OnError`. When that boundary is going away with the effect, the exception
  goes to the next boundary out. Cleanups registered while building still go to `App.OnError`
  (#150).
- Performance: `Computed.Value` and `Peek` are inlinable again: a cached read is about 3× faster.
  Slot fallback regions changed in one update are checked with one batched host call
  (`IDomContentQueries.HasContent(anchors, results)`) and one flush, instead of one of each per
  region. `@bind` on a form field allocates less, and event payloads leave out empty strings
  (#154).
- CI guards performance (#129): unit tests assert the exact render ops and one scheduler flush per
  update for typical views, and budget the managed bytes allocated per signal write, effect run and
  event dispatch; the size budget also covers the raw size of the Counter sample, with 1 %
  headroom. See [Performance guards](CONTRIBUTING.md#performance-guards).
- samples/Primitives shows `Portal` (a card placed in a clipped box that renders elsewhere), and an
  E2E test covers it again in the browser: the content renders under the target, its bindings and
  handlers work, and it is removed with its owner (#80).

### Fixed

- Templates: with `NetWasmUIModelBinding` on, `@bind-Value="P.Name"` on a generic component tag
  whose type arguments are inferred from it (`<GEditor @bind-Value="P.Name" />` where `Value` is a
  `Model<TValue>`) no longer fails with `CS0411`. A plain value, a signal or a form field is passed
  as a `Model<T>` and `TValue` is inferred from its type, as with the type argument written on the
  tag. Output with model binding off is unchanged (follow-up to #92).
- NwUi.Server: a `NetWasmUIClientProject` WASI server whose solution has a build dependency on the
  client (as the hosted template's `--server netwasm` solution does) no longer fails with
  `NWSDK021` on NetWasm.Sdk 0.16.1, which collects the client's JavaScript modules (`nwui.dom`,
  `nwui.binding` and those of the client's own library references) through that dependency. The
  server has no JavaScript host, so it now drops every module it collects from references; the
  client still bundles them.
- A `Selector` over a `Computed` no longer reads the computed while its change is still being
  passed on, so effects on the same computed that were told after the selector re-run as they
  should (they could keep a stale value, depending on the order they were created in). The
  selector now reads its source in the flush, before the next effect runs, or when `Is` or a
  `Computed` is read first. Several writes in one batch now re-run only the readers of the key
  before and the key after the batch, and none if the value ends up where it started.
  NwUi.Primitives: `Command` drops the effect and signal it used to work around this (#140).
- An `OnMount` cycle (a callback whose writes mount something whose callback undoes them, and so on)
  now throws `InvalidOperationException("OnMount cycle detected.")` instead of overflowing the stack.
  Callbacks queued by a callback's writes now run in the same loop, in the same order as before, not
  in a nested flush. As a result, an explicit `Scheduler.Flush()` inside an `OnMount` callback no
  longer runs the callbacks queued after it; they run once the callback returns. If `App.OnError`
  rethrows, the remaining callbacks still run and the first error is rethrown after them (#112).
- Nested slots compiled in exponential time: the C# compiler bound each generated slot lambda
  against both the `Content[]` and the `Content` constructor of `Slot` and `Slot<T>`, so a slot
  nested 20 deep took about 30 s to build. The generated code now picks the `Content[]`
  constructor itself, so compile time grows linearly with nesting. Generated code changes, but
  it calls the same constructors as before (#114).
- A template nested about 1,100 levels deep overflowed the stack and took the compiler down. The
  generator now limits nesting and reports `NWUI002` at the element or block that goes over, with
  "split it into components":
  - `@if`/`else`/`@foreach`/`@switch` blocks, components and `<template>` (slots included) may nest
    64 levels deep: `Blocks and components are nested more than 64 levels deep (counting @if,
    @foreach, @switch, components and <template>); split it into components.` Deeper nesting
    already failed in the C# compiler (CS8078, or a stack overflow from about 170 `@if` blocks).
  - Everything, plain HTML and SVG elements included, may nest 256 levels deep: `Markup is nested
    more than 256 levels deep; split it into components.` Pasted HTML and exported SVG with deeply
    nested `<div>` or `<g>` count only towards this limit.
  - On a build host whose compiler thread has too small a stack even for that, the error is
    `Markup is nested too deeply to compile on this build host; split it into components.` (#113)
- `@prop bool Dense;` without a default emitted `{ get; set; };`, which fails with `CS1597` (#105).
- Startup preloading now also preloads `<App>.wasm.type-symbols`. The runtime fetches it at
  startup, but it was missing from the hints, so its request started only after the module chain
  had loaded and the app waited one more round-trip for it. Served over HTTP/1.1, the Counter
  sample now renders 13–16% sooner on broadband and 4G; over HTTP/2 the Wasm download usually hid
  the extra request (#146).
- NwUi.Primitives: a `Select` or `Combobox` with `Name` goes back to the value it started with
  (`DefaultValue`, or the bound `Value` signal's value when it was built) when its form is reset,
  and reports the change through `OnValueChange`. The trigger, the combobox text and the submitted
  value follow it. Before, the hidden input was cleared but the shown value was not (#90). Values
  containing U+FDD0 are no longer accepted by the hidden input, which uses it as a reset marker.
  The value is restored on the next timer tick after the reset: script that reads or submits the
  form in the same task (`form.reset(); new FormData(form)`, `form.submit()`, `requestSubmit()`)
  sees the marker or is blocked by the `pattern`, so wait a tick (`setTimeout`) after a scripted
  reset. See [Select](docs/headless-libraries.md#select).
- NwUi.Primitives: Escape closes only the topmost overlay
  ([#89](https://github.com/matengo/NetWasm.UI/issues/89)). `Dialog`, `Popover`, `Menu`, `Select`,
  `Tooltip` and the `Combobox` list register with one internal stack of open layers while open, so
  a tooltip, select, menu or combobox list inside a dialog or popover closes on its own and the next
  Escape closes the dialog or popover. A `Tooltip` inside an open dialog, popover, menu or select is
  now a `popover="auto"` nested in it instead of `popover="manual"` (inside a popover, menu or
  select only while its content is inside that panel in the DOM, so a tooltip moved out with
  `Portal` stays `popover="manual"` and does not close it), and a tooltip closes on Escape
  only when it has a `TooltipContent`. A `Combobox` inside a `Popover` still closes the popover on
  the same Escape ([#78](https://github.com/matengo/NetWasm.UI/issues/78)).

## [0.20.0] - 2026-12-07

### Added

- `Html.BindRadio(Signal<string>, string)` and `BindRadio(Signal<string>, Func<string>)` bind a radio
  button: it is checked while the signal equals its value, and selecting it sets the signal.
- `Html.After(milliseconds, action)` runs an action once after a delay, as one batched update, and
  returns an `IDisposable` that cancels it. It is cancelled with the component or effect run that
  started it, and skipped if started from an event handler whose component is gone.
- `DomEvent.PointerType` (`"mouse"`, `"pen"` or `"touch"`) for `pointer…` events.
- `TestRenderer.AdvanceTime(milliseconds)` (NwUi.Testing): `After` and `SetInterval` run on a fake
  clock in tests.
- NwUi.Primitives: `RovingFocus.Move(key, from, count, vertical, rtl, isDisabled, loop)` skips
  disabled items (Home and End go to the first and last enabled one), swaps ArrowLeft and
  ArrowRight in a horizontal right-to-left group, and can stop at the ends instead of wrapping.
  It returns -1 when every item is disabled. The existing `Move(key, from, count, vertical)` is
  unchanged.
- NwUi.Primitives: `Typeahead` moves focus in a menu, listbox or select to the next item whose text
  starts with the typed characters, ignoring ASCII case. Repeating a letter cycles through the
  items that start with it, and the text starts over after `Timeout` (500 ms).
- NwUi.Primitives: `Tab.Disabled` (`Prop<bool>`) disables a tab: it renders `disabled` and
  `data-disabled`, ignores clicks, and the arrow keys, Home and End skip it. Without a
  `DefaultValue` the first enabled tab starts selected.
- NwUi.Primitives: `Tabs.Dir` (`Prop<string?>`, `"ltr"` or `"rtl"`) renders `dir` on the root, and
  with `"rtl"` ArrowLeft moves to the next tab and ArrowRight to the previous one.
- NwUi.Primitives: `Popover`, `PopoverTrigger`, `PopoverContent` and `PopoverClose`, a compound
  non-modal popover. The content is a native `popover="auto"` element in the top layer (light
  dismiss, Escape and nesting come from the browser), placed next to the trigger by C#: `Side`,
  `Align`, `SideOffset`, `AlignOffset` and `CollisionPadding`. With `AvoidCollisions` it flips to the
  other side and shifts to stay in the viewport. It follows scrolling and resizing, and is shown
  and placed in the same task, so it never flickers. It renders `data-state`, `data-side` and
  `data-align`, and the CSS variables `--nwui-anchor-width`, `--nwui-anchor-height`,
  `--nwui-available-width` and `--nwui-available-height`. Focus moves in when it opens (unless
  `AutoFocus` is false) and back to the trigger when it closes. A modal mode and right-to-left
  logical alignment are not in this version.
- NwUi.Primitives: compound `Menu`, a dropdown menu (#65): `MenuTrigger`, `MenuContent`, `MenuItem`,
  `MenuCheckboxItem`, `MenuRadioGroup`, `MenuRadioItem`, `MenuItemIndicator`, `MenuLabel`,
  `MenuGroup` and `MenuSeparator`. The content is placed like `PopoverContent` and has
  `role="menu"`; the trigger has `aria-haspopup="menu"`. Enter, Space and ArrowDown on the trigger
  open the menu on its first item, ArrowUp on its last. In the menu the arrow keys, Home and End
  move focus (wrapping, skipping disabled items), typing moves to an item by its `TextValue`, Enter
  or Space selects, and Escape, Tab or a click outside closes it and focus returns to the trigger.
  `OnSelect` gets a `MenuSelectEventArgs`; set `KeepOpen` to leave the menu open. Checkbox items
  have `Checked`, `DefaultChecked` and `OnCheckedChange`; a radio group has `Value`, `DefaultValue`
  and `OnValueChange`. Items render `data-highlighted`, `data-disabled` and, when checkable,
  `aria-checked` and `data-state`. Submenus and a context menu are not in this version.
- NwUi.Primitives: compound `Dialog` (`DialogTrigger`, `DialogContent`, `DialogTitle`,
  `DialogDescription`, `DialogClose`) and `AlertDialog` (`AlertDialogTrigger`,
  `AlertDialogContent`, `AlertDialogTitle`, `AlertDialogDescription`, `AlertDialogAction`,
  `AlertDialogCancel`) on a native `<dialog>` shown with `showModal()` (#62). `Open` or
  `DefaultOpen` holds the state, and `OnOpenChange` fires for the trigger, a close button, Escape
  and a backdrop click, not when the caller sets the signal. The content links the title and
  description with `aria-labelledby` and `aria-describedby`, closes on a backdrop click
  (`CloseOnBackdrop`), and returns focus to the trigger. An alert dialog has `role="alertdialog"`,
  ignores the backdrop and focuses its cancel button. Every part sets `data-state`; exit animations
  and scroll lock are CSS (see Primitives.Theme). Dialogs are modal only for now.
- NwUi.Primitives: compound `Accordion` (`AccordionItem`, `AccordionTrigger`, `AccordionContent`)
  (#64). One item open (`Value`, `DefaultValue`, `OnValueChange`, `Collapsible`) or any number
  (`Multiple`, `Values`, `DefaultValues`, `OnValuesChange`); disabled items and a disabled root;
  each trigger is a `button` in a heading (`HeadingLevel`) linked to its `role=region` content;
  arrow keys, Home and End move focus and skip disabled items (`Vertical`, `Dir`). The content
  measures its children and sets `--nwui-accordion-content-height` so CSS can animate the height;
  an item open on load does not animate in. The Primitives sample and theme show both modes.
- NwUi.Primitives: compound `Tooltip` (`TooltipProvider`, `TooltipTrigger`, `TooltipContent`) (#61).
  It opens after `DelayMs` (700 ms) when a mouse or pen rests on the trigger, never on touch, and at
  once on keyboard focus (not on the focus that follows a click). It closes when the pointer leaves
  the trigger unless it moves into the tooltip, on blur, on a click on the trigger and on Escape.
  The optional `TooltipProvider` shares `DelayMs` and `SkipDelayMs` (300 ms): right after one
  tooltip closed, the next opens without the delay, and only one is open at a time. The content
  has `role="tooltip"` and is a `popover="manual"` element in the top layer, placed like a popover
  (`Side` is `"top"` by default), and never takes focus. The trigger has `aria-describedby` while
  it is open. Both render `data-state` (`delayed-open`, `instant-open` or `closed`); the content
  also renders `data-side` and `data-align`. `Open`, `DefaultOpen` and `OnOpenChange` work as on
  `Popover`, and `Tooltip.DelayMs` overrides the provider's delay. Primitives.Theme styles it.
- NwUi.Primitives: compound `Select` (`SelectTrigger`, `SelectValue`, `SelectContent`, `SelectItem`,
  `SelectGroup`, `SelectLabel`, `SelectSeparator`), the WAI-ARIA select-only combobox (#63). The
  trigger is a `button` with `role="combobox"`; the list is a `role="listbox"` in the top layer,
  placed like `PopoverContent`, at least as wide as the trigger and no taller than the room on its
  side. `Value` or `DefaultValue` holds the value and `OnValueChange` fires for user picks; `Open`,
  `DefaultOpen` and `OnOpenChange` likewise. The options get real focus with a roving `tabindex`
  and scroll into view; arrow keys, Home, End, PageUp and PageDown skip disabled options and do not
  wrap; Enter, Space and Tab pick, Escape closes; typing moves in the open list and picks on the
  closed trigger. Typeahead and `SelectValue` use `SelectItem.TextValue`, or `Value` without it
  (reading the option's text is #83). Groups are labelled by their `SelectLabel`. With `Name`, a
  hidden input carries the value in a native form submit, and `Required` blocks an empty submit
  and focuses the trigger. Every part sets `data-state`; options also `data-highlighted` and
  `data-disabled`, and the trigger `data-placeholder`. Arrow keys cannot be cancelled per key yet
  (#78), so every key is cancelled while the list is open and Tab picks instead of moving on.
- NwUi.Primitives: compound `Combobox` (`ComboboxLabel`, `ComboboxInput`, `ComboboxContent`,
  `ComboboxItem`, `ComboboxEmpty`), the WAI-ARIA editable combobox with list autocomplete (#66).
  The caller filters: `Query` is the input's text, and the caller renders the matching items, right
  away or after fetching them. The focus stays in the input, which points at the highlighted option
  with `aria-activedescendant`; the list is a manual popover placed like `SelectContent`. Typing
  opens the list and highlights the first option; arrow keys, Home, End, PageUp and PageDown move,
  Enter picks, Escape closes and then clears. On blur an exactly matching text picks its option;
  otherwise `AllowCustomValue` keeps the text as the value, or the input goes back to the selected
  option's text. `ComboboxEmpty` shows while there are no options. With `Name`, a hidden input
  carries the value. The keys in the input are not cancelled (#78), so arrow keys can also move the
  caret and Enter in a form also submits it. Key the rows by the query too (`@key="(query, value)"`)
  to keep the keyboard order with the DOM order after filtering (#91). Select and Combobox share
  their listbox code.

### Changed

- samples/Primitives uses the `Dialog` and `AlertDialog` primitives instead of its own `Dialog`
  component, and Primitives.Theme fades dialogs in and out and locks page scroll while one is open.
- samples/Primitives shows the `Select` primitive (a grouped country list and a required select in
  a form), and its generic `Select<TItem>` is now `ItemSelect<TItem>`, a wrapper on the primitive.
  Primitives.Theme styles the select.
- samples/Primitives shows the `Combobox` primitive (a filtered language list and a framework
  search with delayed results and custom values in a form). Primitives.Theme styles it.

### Fixed

- `@foreach` and `Html.Each` built new rows from the last to the first, so components that register
  themselves in a list (the options of a `Select`, `Combobox` or `Menu`, `Tabs`) did so in reverse
  and the keyboard moved through them backwards. New rows are now built in list order; inserts and
  moves among existing rows can still differ from the DOM order (#91).
- `docs/reactivity.md` pointed at `Tracker.Untracked`, which is internal. It now shows `Peek()`.
- An unclosed `<Input>`, `<Br>` or other capitalized void element name, which is a component, was
  reported at the next closing tag. The error now points at the tag and says to write the HTML
  element in lower case.
- `@bind` on `<input type="radio">` set every button's `value` to the signal's value, so the group
  could not be read. It now calls `BindRadio` with the button's `value` attribute, which is required
  (`NWUI002` without it).
- `Html.Splat(attributes, baseClass, baseStyle)` dropped `baseClass` and `baseStyle` when the
  attributes had no `class` or `style`, so `Button(Splat(Attributes, baseClass: "btn"))` rendered
  no class unless the caller passed one. The base values are now always applied (#68).
- `NavLink` and a `class` set by the caller overwrote each other: `NavLink("/todos", "active",
  Class("nav-item"), …)` had no `active` class on the active route, and after navigating it lost
  `nav-item`. The active class is now joined after the caller's classes (`class="nav-item active"`),
  for static and reactive classes, several classes, `@attributes`, and `<NavLink class="…">` in
  templates (#69). A splat whose reactive `class` or `style` parts are all empty now removes the
  attribute instead of setting it to `""`.

## [0.19.0] - 2026-12-04

### Changed

- **Breaking:** NetWasm.UI is built for NetWasm.Sdk 0.16.0 (was 0.15.2). Set
  `"NetWasm.Sdk": "0.16.0"` in `global.json` together with NwUi 0.19.0, as the templates and
  samples/Hosted now do: NwUi 0.18.0 does not work with NetWasm.Sdk 0.16 (`KeyedList` calls an
  `Array.Clear` overload that 0.16 does not have, NW1016). Async methods compile with .NET 11's
  runtime async, and the keyed benchmark's C# side runs 6–17 % faster with a 4 % (Oz) to 17 % (O3)
  smaller module under Wasmtime. Counter's module shrinks raw (366 → 359 KB) but compresses worse,
  4 KB more Brotli (95.4 → 99.3 KB), so its size budget rises to 100 KiB Wasm and 152 KiB in
  total. Note NetWasm's own breaking changes: `JSException` is now
  `System.Runtime.InteropServices.JavaScript.JSException` and its message is the JS value's
  `toString()`, `Task.Yield()` returns to the browser's event loop, and `Array.CreateInstance` of
  a value type works only for types the program names. See the
  [NetWasm 0.16.0 release notes](https://github.com/zion-sati/NetWasm/releases/tag/v0.16.0).
- On Windows ARM64 the benchmark runner and the E2E tests use an installed Chrome (or Edge), since
  Playwright's Chromium there is an x64 build that runs emulated. Choose
  another with the runner's `--channel` or the tests' `E2E_CHANNEL`.

## [0.18.0] - 2026-12-01

### Changed

- The benchmark runner lets the apps take turns run by run, in alternating order, and reports the
  median of each app's runs without the first and last. It measured all of one app's runs before
  the next app's, so whatever drifted during a session, the machine or the browser, always fell on
  the app measured last.

### Added

- Docs for AI coding assistants: an agent skill (`skills/netwasm-ui/SKILL.md`), `llms.txt` and
  `llms-full.txt` on the website (built from `docs/` by the Pages workflow), a `context7.json` for
  Context7, and an `AGENTS.md` in each `dotnet new` template. The
  [AI coding assistants](docs/ai-assistants.md) guide shows how to set each one up.
- `Html.SvgEl` for SVG elements in builder code, `Template.Svg` for markup cloned into an `<svg>`,
  and `TestElement.NamespaceUri` in `NwUi.Testing`. They use two new render ops,
  `CreateSvgElement` and `DefineSvgTemplate`, which `dom.mjs`, the prerenderer and `FakeDomHost`
  handle.
- `Html.FieldAttributes(field)`: what `Bind(field)` adds besides the value (`id`, touched on blur,
  `aria-invalid` and `aria-describedby`, and the element `Form.Submit` focuses), for controls
  `Bind` does not cover, such as a number input bound to a `Field<int>` or a `<select>` of enum
  values. In a template: `@attributes="FieldAttributes(age)"`.
- The benchmark runner measures in Firefox with `--browser firefox`, with `performance.now()` at
  full resolution. Chromium stays the default, as in js-framework-benchmark.

### Fixed

- `@if` and `@foreach` blocks inside an `<svg>` in `.nwui` templates render SVG elements. Their
  templates were parsed on their own as HTML, so the browser did not draw them. The generator now
  knows when a block sits inside an `<svg>` (and when a `<foreignObject>` switches back to HTML).

## [0.17.0] - 2026-11-25

### Added

- `NwUi.Primitives`, a new package with headless components for design systems: `Disclosure`,
  compound `Tabs` (`TabList`, `Tab`, `TabPanel`), `FocusScope` and `RovingFocus`. They were
  `samples/Primitives.Kit` and are now in `src/NetWasm.UI.Primitives`, in the
  `NetWasm.UI.Primitives` namespace (was `Primitives.Kit`). The public API is tracked in
  `PublicAPI.*.txt`, and pack validates the package. See
  [Building on NwUi.Primitives](docs/headless-libraries.md#building-on-nwuiprimitives).
- Preview packages: every push to `main` that changes the libraries publishes the `NwUi*`
  packages to GitHub Packages as `<next minor>-ci.<run>`, so component libraries in other
  repositories can build against unreleased changes. See
  [Preview packages](docs/headless-libraries.md#preview-packages).

### Changed

- The repository, samples and templates pin NetWasm.Sdk 0.15.2 (was 0.15.1).

## [0.16.0] - 2026-11-23

### Changed

- **Breaking:** NetWasm.UI is built with NetWasm.Sdk 0.15.1 for `net10.0-netwasm`, which replaces
  `netwasm0.1`. `NwUi`, `NwUi.Browser` and `NwUi.Workers` ship `net10.0-netwasm` builds in place of
  `netwasm0.1` ones, and the templates create `net10.0-netwasm` apps. To upgrade an app, pin
  NetWasm.Sdk 0.15.1, change its target framework and update the NwUi packages together; see
  [Upgrading from `netwasm0.1`](docs/compatibility.md#upgrading-from-netwasm01).
- The templates, samples and benchmarks set `NetWasmTypeNames` to `false`: none of them reads type
  names, and NetWasm.Sdk 0.15 would otherwise publish a type-names file the page fetches at startup.

### Added

- `samples/Tsp`: a route optimizer (traveling salesman) in a pool of Web Workers that stream
  shorter tours while the page stays responsive. It is published on GitHub Pages under `/tsp/` and
  linked from the examples page. See [Web Workers](docs/workers.md).

## [0.15.1] - 2026-11-19

### Added

- `NwUi.Workers` also targets `netstandard2.1`, with only the attributes and `WorkerException`, so a
  contracts project can target .NET Standard and be shared with servers and unit tests.
  `samples/Workers.Contracts` now does. See [Web Workers](docs/workers.md#projects).

## [0.15.0] - 2026-11-19

### Removed

- `NetWasmUIReusePrerender` (NwUi.AspNetCore): `UseNetWasmUIDevServer` no longer keeps the pages
  prerendered at startup across rebuilds. Putting them back did not reliably match what the new
  build wrote. A client with `NetWasmUIPrerender` now prerenders on every rebuild, which takes a
  few seconds longer. Remove the property if you set it; to skip prerendering in development, set
  `NetWasmUIPrerender` only for `Release` in the client project, see
  [ASP.NET Core](docs/deployment.md#aspnet-core-with-an-api-on-the-same-origin).

### Added

- `NwUi.Workers` (preview): C# services in Web Workers. Mark an interface `[WorkerContract]`,
  implement it in a worker project with `[WorkerService]` and register it in the app with
  `AddWorker<T>()` (one stateful worker) or `AddWorkerPool<T>()` (parallel, stateless calls).
  A source generator writes both sides. Supports `CancellationToken` (cooperative, or
  `terminateOnCancel`), `IProgress<T>`, `IAsyncEnumerable<T>` with back pressure, and JSON
  arguments through a `JsonSerializerContext`. See [Web Workers](docs/workers.md) and
  `samples/Workers`.
- The page no longer preloads `netwasm.runtime.worker.*.mjs`, which only runs inside workers.
- Library assets: a component library declares stylesheets, JavaScript modules and fonts with
  `<NwUiAsset Include="…" />`. Apps serve them at `_content/<PackageId>/`, bundle the modules
  for `[JSImport]`, and (with NwUi.Browser) link the stylesheets from `index.html` (in the project
  folder or in `wwwroot`) at build time, before the app's own CSS, so prerendered pages are styled
  on first paint. Opt out with `NetWasmUIInjectAssets=false`. Works for project and package
  references, and a `netstandard2.1` library packs its assets too. See
  [Stylesheets, scripts and fonts](docs/libraries.md#stylesheets-scripts-and-fonts).
- `ListenerFlags.Capture` and `ListenerFlags.Passive` (`@onfocus:capture`,
  `@onwheel:passive`): the listener is added to the element instead of being delegated.
  `Passive` with `PreventDefault` throws. `OnDocument` and `OnWindow` accept them too.
- Focus: `element.FocusFirst()` and `FocusLast()` focus the first or last tabbable element
  inside an element after the pending DOM updates, and `Html.Focus(id)` focuses the element
  `ActiveElementId()` returned. `samples/Primitives.Kit` builds a `FocusScope` (trap and
  restore) and roving focus on them.
- Exit animations: `When(…).AnimateExit()` and `Each(…).AnimateExit()`, `@if (…) animate-exit`
  and `@foreach (…) animate-exit` in templates. Removed content gets `data-state="closed"` and
  stays in the DOM until its CSS animations finish; shown content gets `data-state="open"`. See
  [Exit animations](docs/components.md#exit-animations).
- `NwUi.Testing` (preview): `TestRenderer.Render(component)` renders components in a .NET test
  without a browser, with `Find`, `Click`, `Input`, `KeyDown`, `Focused` and more. See
  [Testing](docs/testing.md).
- `NwUi` also builds for `netstandard2.1`, so a component library can target `netstandard2.1` and
  work in browser apps, prerendering and `net10.0` tests alike. See
  [Your own libraries](docs/libraries.md#your-own-libraries).
- [Building a headless library](docs/headless-libraries.md): how to layer headless and
  design-system libraries on these pieces, with API conventions, compound components, dialog and
  menu patterns, an accessibility checklist and pitfalls.
- `dotnet new netwasm-ui-lib` (NwUi.Templates): a `netstandard2.1` headless component library with
  a `Disclosure` and a test project on `NwUi.Testing`.
- [Build a component library](docs/component-library-tutorial.md): a tutorial from the template
  to a themed library and packages. `samples/Primitives.Kit` gains a `Disclosure` and compound
  `Tabs` (`Tabs`, `TabList`, `Tab`, `TabPanel`), and `samples/Primitives.Theme` is a design-system
  library on top of it, with its stylesheet as an `NwUiAsset`.
- `EventChannel<T>`: a typed, synchronous event channel for in-app pub/sub. `Publish` runs every handler in
  one batch, and a `Subscribe` made while building a component ends with that component. Handler
  errors go to the subscriber's error boundary. See [Events](docs/reactivity.md#events).
- `Services.AddServiceProvider(IServiceProvider)`: `Inject<T>()` falls back to any
  `IServiceProvider`, such as a `Microsoft.Extensions.DependencyInjection` container from
  `NetWasm.Microsoft.Extensions.DependencyInjection`, for types that are not registered by type.
  `AddServiceProvider(Func<IServiceProvider>)` creates the provider per providing scope and disposes
  it with that scope, so `() => root.CreateScope().ServiceProvider` gives each subtree its own
  container scope. See [Using Microsoft.Extensions.DependencyInjection](docs/services.md#using-microsoftextensionsdependencyinjection).

### Changed

- A custom DOM host (`createDomHost` replacement or a host of your own) must handle two new ops:
  `RemoveAnimated` (28) and `FocusEdge` (29). See the [op table](docs/architecture.md). The
  hosts in NwUi.Browser and the prerenderer handle them.
- The templates, samples and docs no longer declare an empty `Main` in `Program.cs`. A
  `JsModule` app only needs its `[JSExport]` methods. Existing apps can delete theirs.
- The benchmark runner waits until a page has made no request for 500 ms before the setup clicks,
  as js-framework-benchmark does. Starting the warm-up right after the app is ready made some
  cases of the JavaScript frameworks faster than the official benchmark measures them. The same
  wait keeps the runner from polling the page while NetWasm.UI is still starting, which had added
  about 5 ms to its startup figure.
- A computation keeps its first two sources inline, and a signal its first two observers. A list
  row whose bindings read two signals (its label and the selected key, say) no longer allocates
  two arrays for the second one.
- A `Scope` keeps its first registration inline. A list row's scope, which owns one thing, no
  longer allocates an array of eight.
- A template row whose bindings ask a `Selector` about the row's own `@key`
  (`class="@(isSelected.Is(row.Id) ? "danger" : null)"` on a row with `@key="row.Id"`) is told
  about selection changes through its list, instead of the selector keeping a node and a
  dictionary entry per row. Only a selector with the default comparer does this; others work as
  before.
- The renderer no longer keeps a render batch buffer that one large batch grew (a list of thousands
  of rows) for the small batches after it. It kept two of them, about 1 MB each after 10,000 rows;
  a later large batch grows its buffer again.

## [0.14.0] - 2026-11-17

### Changed

- `nwui.dom` keeps the browser's compiled code for applying a batch across the browser's own
  garbage collections. It created a reader object per batch, and when a collection freed the
  shape of those short-lived readers (or of a cleared list's rows) the browser threw away the
  code compiled for them, so the next batch ran slower while it was compiled again. One reader
  now reads every batch, and each template keeps one node shaped like its clones' root.
- A template clone releases its node ids with one op (new `ReleaseBlock` op) instead of one per
  node, and clones whose ids follow each other share that op. Clearing a list of 1,000 rows
  sends 18 bytes instead of 25 KB, and replacing one sends a third less. A host of your own has
  to handle the new op.
- The keyed list builds no table of the old keys' positions when none of them stays in the new
  list (a list replaced by new rows, or rows removed from one end).
- The benchmark runner forces the same last-resort GC before the measured click as
  js-framework-benchmark does, instead of a plain one.

## [0.13.0] - 2026-11-17

### Added

- `TemplateRuntime.Rows`, `TemplateRow` and `Template.Listen`: the rows of a keyed list as clones of
  one template, filled in by functions of the row that all rows share. See
  [Rows](docs/architecture.md#rows). New `TemplateListener` op.
- `benchmarks/WasmBench`: the keyed benchmark's C# side under Wasmtime, with times that repeat
  within about 1 % and exact allocation and batch sizes. See
  [Benchmarks](docs/benchmarks.md#the-c-side-alone-under-wasmtime).

### Changed

- `.nwui`: the element of an `@foreach` body is compiled to rows of a template. A row is one
  clone and one object: its `@expr` text and bound attributes are one effect, and its `@on…`
  handlers for delegated events are registered once for the whole list. Creating rows takes about
  40 % less time on the C# side and sends about 40 % fewer bytes to the host. Templates need no
  change. Two things behave differently, see
  [Rows of an `@foreach`](docs/templates.md#rows-of-an-foreach):
  - A row whose key gets a different item in a new list (another object, or for a value type a
    value that is not equal) now shows that item in all of its content. A row that is only
    bindings and delegated handlers takes it in place; a row with a component, a block, `@bind`,
    `@ref` or other content that is applied once is built again for it. Before, the row kept the
    object it was created for. Keep the same object to keep the row.
  - The bindings of a row are evaluated together when something one of them reads changes. Only
    values that differ are written to the DOM.
- `Each` and every other keyed list follow the same rule: a key that stays but gets a different
  item has its row disposed and rendered again for that item, in the same place. Before, the row
  kept the object it was created for. Lists without `@key` (the items are the keys) are not
  affected. See [Conditionals and lists](docs/components.md#conditionals-and-lists).
- `nwui.dom` clones a template from its own inert document (a template with custom elements is
  still imported first) and finds a clone's text holes when they are first written to, instead of
  walking to every hole of every clone. Creating 10,000 rows spends about 8 ms less in the browser.
- The keyed list reuses its keys and lookup tables from one list to the next, and it clears a list
  or swaps two rows without building them. Swapping two of 1,000 rows no longer allocates per row.
- The benchmark runner warms up every case the way js-framework-benchmark does: create 10,000
  rows, append and select row were measured with less or no warm-up before.
- The benchmark app is a `.nwui` template (`benchmarks/NetWasmBench/BenchApp.nwui`), so the
  benchmark measures what the template compiler emits.

## [0.12.0] - 2026-11-17

### Added

- `NwUi.AspNetCore`: hosts a NetWasm.UI app in ASP.NET Core on the same origin as your API.
  `app.MapNetWasmUI()` serves the client with the right MIME types and the prerendered page for
  each route; `app.UseNetWasmUIDevServer()` adds live reload and the error overlay in
  development (rebuilds use `O0` and reuse the startup prerender, about 5 s; turn that off with
  `NetWasmUIReusePrerender=false`); setting
  `NetWasmUIClientProject` publishes the client into the server on build
  and publish. See [ASP.NET Core](docs/deployment.md#aspnet-core-with-an-api-on-the-same-origin)
  and the new `samples/Hosted`.
- **Template:** `dotnet new netwasm-ui-hosted` creates a client, an ASP.NET Core server and a
  shared library (Home, Counter and Weather, prerendering, live reload). Needs .NET 11.

### Changed

- Live reload also reloads the page when the connection to the dev server comes back, for
  example after `dotnet watch` restarts the server.

## [0.11.0] - 2026-11-16

### Added

- Attribute splatting: on a component tag, lowercase or dashed attributes (`class`, `aria-*`,
  `data-*`…) and `@on…` handlers go to the new `Component.Attributes`, and `@attributes="expr"`
  applies them to an element (or forwards them to another component). `class` and `style` join
  the element's own value. From C#, use `Html.Splat`. See
  [Attribute splatting](docs/templates.md#attribute-splatting) and the new
  [live example](https://matengo.github.io/NetWasm.UI/examples/splatting).
- `TemplateInstance.Text(int, int)` and `Text(int, Func<int>)`: integer text holes (also `@expr` of
  type `int` in `.nwui`) go to the host as a number (new `SetTextInt` op) instead of a C# string.
- Primitives for component libraries (see
  [Building component libraries](docs/components.md#building-component-libraries) and the new
  `samples/Primitives`):
  - Element calls: `Element.Call(method, args…)` and the helpers `ShowModal`, `Show`, `Close`,
    `ShowPopover`, `HidePopover`, `TogglePopover`, `Blur`, `Select`, `ScrollIntoView`, applied in
    order with the other DOM updates. `BrowserDom.GetHandle(element)` returns the element as a
    `JSObject`.
  - Document and window listeners: `Html.OnDocument`, `Html.OnWindow` (with `within` for
    outside-click detection) and `Html.OnResize`, owned by the current component or effect run.
  - Synchronous DOM reads: `Element.GetRect`, `Contains`, `HasFocus`, `Html.ActiveElementId` and
    `Html.Viewport` (new `IDomQueries` host interface). They flush pending updates first and
    throw while building or inside an effect.
  - `DomEvent.TargetId`, `RelatedTargetId`, `Inside`, `RelatedInside`, `NewState` and
    `IsTarget(element)`.
  - `Html.Portal(target, …)` and the `Portal` component render content elsewhere in the document.
  - `Html.UseId(prefix)` for unique ids.
  - `Slot<T>` (slots with a parameter) with `.With(arg)`.
- Templates: `@typeparam T [where …]` for generic components, generic component tags with
  explicit type arguments (`<Select TItem="Fruit">`), `<template slot="Row" context="item">` for
  `Slot<T>` properties, `@render(slot, arg)`, and `@bind-Prop="signal"` on component tags.
  `inert`, `novalidate`, `formnovalidate`, `default`, `playsinline` and `nomodule` are boolean
  attributes.

### Changed

- **Breaking:** on a component tag, an attribute whose name starts lowercase or contains `-` is no
  longer assigned to a property of that name; it goes to `Attributes`. Rename such properties to
  PascalCase. A component property named `Attributes` now hides the base one.
- **Breaking:** in `.nwui` templates, a `bool` written into an attribute value
  (`aria-expanded="@open"`) renders as `"true"`/`"false"` instead of `"True"`/`"False"`, which is
  what ARIA and CSS selectors such as `[aria-selected=true]` expect. Update selectors and tests
  that match the capitalized value.
- Clearing or replacing a keyed list (`Each`/`For`) removes the old rows with one `RemoveRange` op
  instead of one `Remove` per row. When the list is its parent's only content, the browser host
  empties the parent in one call.

## [0.10.0] - 2026-11-15

NetWasm.Sdk 0.14.2. NetWasm now includes its framework (LINQ, `System.Text.Json`, `HttpClient`,
regular expressions, XML and more) in every `netwasm0.1` project, and apps can use NuGet
packages built for .NET Standard. The demo app's Wasm drops from 92 to 88 KB (Brotli).

**Upgrading:** set `"NetWasm.Sdk": "0.14.2"` under `msbuild-sdks` in your `global.json`, and
remove references to `NetWasm.System.*` packages such as `NetWasm.System.Net.Http` and
`NetWasm.System.Text.Json`: the framework includes them now.

### Added

- [Libraries and packages](docs/libraries.md): NuGet and .NET Standard packages, what fails at
  run time, component libraries with `.nwui` files, and what libraries cost in size.

### Changed

- NetWasm.Sdk 0.13.0 → 0.14.2. `samples/Fetch` no longer references the `NetWasm.System.*`
  packages; its Wasm drops from 463 to 435 KB (Brotli).

## [0.9.0] - 2026-11-13

NetWasm 0.13.0 with its NetWasmGC collector, and the first per-row speedups from the profile in
[#2](https://github.com/matengo/NetWasm.UI/issues/2), contributed by @zion-sati. The demo app's
Wasm drops from 108 to 92 KB (Brotli), and allocation-heavy work is up to 2× faster. See
[Benchmarks](docs/benchmarks.md#results).

**Upgrading:** set `"NetWasm.Sdk": "0.13.0"` under `msbuild-sdks` in your `global.json`, and any
`NetWasm.System.*` packages to 0.13.0. To use NetWasmGC like the template does, add
`<NetWasmGarbageCollector>NetWasm</NetWasmGarbageCollector>` to your app's project file.

### Added

- `TemplateInstance.With(hole, content)` overloads for one, two and three pieces of content, so the
  common case allocates no `params` array. Existing code, including the generated `.nwui`
  templates, picks them up when it is rebuilt.
- `benchmarks/Runner --gc NetWasm,Compact` adds the Oz app built with each named NetWasm collector,
  so a run compares collectors side by side.

### Changed

- NetWasm.Sdk 0.13.0 (was 0.12.2). The Counter sample's Wasm is 17% smaller (Brotli, at `Oz`, with
  the same collector).
- The template, the samples, the site and the benchmark app use NetWasm's NetWasmGC collector
  (`<NetWasmGarbageCollector>NetWasm</NetWasmGarbageCollector>`): it allocates small objects inline
  and collects faster than the default Compact collector, for about 1.6 KB more download. An app
  that removes the property keeps Compact.
- NetWasm 0.13.0 programs no longer carry type names, so `GetType().Name` reads `type#<id>` unless
  `NetWasmTypeNames` writes the names beside the program (on in Debug). NetWasm.UI does not read
  type names.
- `nwui.dom` keeps the page's nodes in an array indexed by node id instead of a `Map`, and the
  renderer reuses the ids of released nodes (a template clone reuses a released block of its size),
  so the array stays dense in a long-running app. A node handle used after its scope disposed it
  now reaches whichever node reuses the id rather than failing; as before, such use is a bug.
- `Node.Dispose()` and `TemplateInstance.Dispose()` release their ids at most once, so disposing
  twice cannot hand one id to two live nodes. Disposing a template-hole handle (`Root`,
  `Element(hole)`) does nothing; its `TemplateInstance` releases it.
- Counter size budget tightened to 96 KiB Wasm / 144 KiB total (Brotli).

## [0.8.0] - 2026-11-13

The first screen can now be rendered into the HTML at publish time, so visitors see content
before the Wasm has loaded:

```xml
<PropertyGroup>
  <NetWasmUIPrerender>true</NetWasmUIPrerender>
  <NetWasmUIPrerenderShell>404.html</NetWasmUIPrerenderShell>
</PropertyGroup>
<ItemGroup>
  <NetWasmUIPrerenderRoute Include="/about;/blog" />
</ItemGroup>
```

This is a snapshot, not hydration: links work right away, but event handlers start with the
app, which then replaces the markup. Hydration is planned next. The build runs the published
Wasm in the Node that NetWasm ships, so nothing more needs to be installed. See
[Why Node and not .NET?](docs/deployment.md#why-node-and-not-net).

### Added

- Prerendering (opt-in): with `NetWasmUIPrerender=true`, `dotnet publish` runs the app in Node
  for `/` and each `NetWasmUIPrerenderRoute`, and writes the rendered HTML into the mount
  element of `index.html`, `about.html` and so on. Content shows before the Wasm has loaded, and
  the app replaces it when it starts. `NetWasmUIPrerenderShell` writes a bare page, e.g.
  `404.html`, for the SPA fallback. See [Prerendering](docs/deployment.md#prerendering).
- The project website prerenders its home, examples and benchmarks pages.
- `nwui-dev` serves `/about` from `about.html` when it exists, then `404.html`, then
  `index.html`, as static hosts do.

## [0.7.0] - 2026-11-13

### Added

- Startup preloading: `dotnet publish` adds `<link rel="modulepreload">` and
  `<link rel="preload" as="fetch">` tags for the NetWasm module chain, `deployment.json` and the
  Wasm to the published `index.html`. This removes about seven serial round-trips before the Wasm
  download starts. On a 150 ms RTT network, `samples/Counter` renders about 1.2 s sooner. Set
  `NetWasmUIPreload=false` to opt out. See
  [Startup preloading](docs/deployment.md#startup-preloading).

## [0.6.0] - 2026-11-12

### Added

- `[Reactive]` partial properties: `[Reactive] public partial int Count { get; set; }` is
  implemented by the source generator with a `Signal<T>`, so `Count++` is a signal write and
  reading `Count` in a binding subscribes to it. A `CountSignal` property returns the signal
  itself. The initial value goes in the attribute (`[Reactive(5)]`). Works in C# files and in
  `.nwui` `@code` blocks; invalid declarations are build error `NWUI020` (C#) or `NWUI002`
  (templates). The Counter sample's Components page uses it. See
  [Reactive properties](docs/reactivity.md#reactive-properties).

### Changed

- NetWasm.Sdk 0.11.1 → 0.12.2 (template and repository); `NetWasm.System.*` packages in the Fetch
  sample → 0.12.1. **Breaking:** set `"NetWasm.Sdk": "0.12.2"` under `msbuild-sdks` in your
  `global.json`, and any `NetWasm.System.*` packages to 0.12.1. The Counter sample's Wasm shrinks
  from 111.2 to 108.4 KB Brotli.
- `global.json` (repository and template) rolls forward to the latest installed major version,
  so the .NET 11 SDK is used when installed. The minimum is still the .NET SDK 10.0.303; use
  .NET 11 if you want C# 15.

## [0.5.0] - 2026-11-07

### Added

- [JavaScript interop](docs/js-interop.md) guide: `[JSImport]`, Promises, `JSObject`, callbacks
  with `JSSubscription`, `[JSExport]`, and wrapping a JS library in a component.
- `samples/Interop`: a JS library driven by a signal in both directions, with E2E tests.
- Dev reloads keep state. After a rebuild, `nwui-dev` restores `int`, `bool` and `string`
  signals, form fields, focus and scroll; F5 starts clean. Signals are matched by creation order
  and initial value, so a signal whose initial value or position changed starts fresh. Lists and
  objects are not kept. Active only in `Debug` builds (a generated module initializer calls
  `DevReload.Install()`); `<NetWasmUIDevState>true|false</NetWasmUIDevState>` overrides. Release
  builds do not include the code (+0.1 KB Brotli for the hook in `Signal<T>`).

### Changed

- NetWasm.Sdk 0.10.7 → 0.11.1 (template and repository); `NetWasm.System.*` packages in the Fetch
  sample → 0.11.0. **Breaking:** set `"NetWasm.Sdk": "0.11.1"` under `msbuild-sdks` in your
  `global.json`, and any `NetWasm.System.*` packages to 0.11.0. The Counter sample's Wasm grows
  from 101 to 108 KB Brotli with the same code
  (no SDK default changed; the growth is in the runtime/compiler), so `size-budget.json` is
  raised to 111 KB Wasm / 160 KB total.
- The dev server (`nwui-dev`) now builds `Debug` with `NetWasmOptimization=O0` by default.
  NetWasm 0.11 recompiles only changed methods there, and watch mode keeps the build servers
  warm: save → reloaded page drops from ~8 s to ~3.5 s on the Counter sample. `--release` now
  means `-c Release -O Oz`.

## [0.4.0] - 2026-11-04

### Added

- `SetInterval(tick, milliseconds)` in `Html`: a repeating timer that stops when its component,
  branch or effect run is torn down. Each tick is batched, and errors go to the nearest
  `ErrorBoundary`. The Counter sample shows the seconds spent on the page.
- `Services.AddLazy<TService, TImplementation>()` and `AddLazy<T>()`: register a class whose
  constructor parameters are injected. The source generator rewrites each call at compile time
  (a C# interceptor) into `AddLazy<TService>(() => new TImplementation(Inject<…>(), …))`, with no
  reflection. Types it cannot construct are build error `NWUI010`. The NwUi package sets
  `InterceptorsNamespaces`. The Fetch sample now registers its `Api` this way and uses `@inject`.
  See [Services](docs/services.md#auto-wired-services).

## [0.3.0] - 2026-11-04

### Added

- Constructor injection for component tags: in a `.nwui` template, `<Forecast />` compiles to
  `new Forecast(Inject<IWeatherApi>())` when the component's only constructor takes parameters
  (primary constructors and code-behind partial classes included).

## [0.2.0] - 2026-11-04

### Added

- **Services and DI:** `Services` (`Add<T>`, `AddLazy<T>`), `Inject<T>()`/`TryInject<T>()`,
  `Provide(services)`/`Provide(services, render)`, `App.Mount(root, selector, services)` and
  `BrowserApp.Start(root, services)`. Lookups walk the scope tree like `Context<T>`, with no
  reflection. Lazy services are created once per providing scope and disposed with it.
  See [Services and DI](docs/services.md).
- **Templates:** `@inject Type Name` declares a field filled from `Inject<T>()` before `OnInit`.

## [0.1.0] - 2026-11-03

The first public release: NuGet packages, a `dotnet new` template and the features needed for
real applications. It requires NetWasm.Sdk 0.10.7 and the .NET SDK 10.0.3xx.

### Added

- **Packages:**
  - `NwUi` and `NwUi.Browser` on NuGet. The packages set up the source generator,
    the `*.nwui` files and the `nwui.dom` browser module automatically.
  - Opt-outs: `NetWasmUIEnableTemplates` and `NetWasmUIAddDomModule`.
  - `NetWasmUIDomModulePath`, for apps that create their own DOM hosts.
- **Template:** `NwUi.Templates` (`dotnet new netwasm-ui`): an app with a router, a C#
  component, `.nwui` pages and the dev server as a local tool.
- **Dev server:** `NwUi.DevServer` (`dotnet nwui-dev`), the dev server as a .NET tool.
- **Async data:** `Resource<T>` (keyed reloads, cancellation, `Latest`, `Refetch`, `Mutate`)
  and `Suspense` / `<Suspense>`. `samples/Fetch` shows `HttpClient` and `System.Text.Json`.
- **Forms:**
  - `Form`, `Field<T>` and `Validators`.
  - `@bind` for fields sets the input's `id`, `aria-invalid` and `aria-describedby`.
  - `FieldError`, server errors with `SetError`, and async submit with `Submitting`.
  - Focus moves to the first invalid input.
- **Routing:**
  - Nested routes and layouts with prefix patterns (`/settings/*`).
  - Base path support from `<base href>`, `BrowserApp.Start(..., basePath)` or
    `createDomHost({ basePath })`, and `Router.Href`.
  - A new page scrolls to the top.
- **Embedding:**
  - `createDomHost({ root, basePath, history })` gives every Wasm instance its own DOM host, so
    several apps can run on one page (`samples/Widgets`).
  - `BrowserApp.Stop()` / `App.Unmount()`.
- **Security:**
  - `dom.mjs` creates a Trusted Types policy named `nwui` for template HTML.
  - A tested strict Content Security Policy in [docs/security.md](docs/security.md).
- **Quality:**
  - Public API baselines (`PublicAPI.*.txt`).
  - E2E tests in Chromium, Firefox and WebKit.
  - A size budget in CI (`size-budget.json`, `tools/size-report`).
  - A packaging and template smoke test in CI.
  - A tag-driven release workflow.
  - Benchmark runner: `--apps` and `--cases` select a subset of apps and cases for quick runs.
- **VS Code extension:** prepared for the Marketplace (icon, metadata, `npm run package`).

### Changed

- NetWasm.Sdk 0.10.0 → 0.10.7. The DOM batch is passed to JavaScript without copying.
- `Computed` is push-pull: a change marks it and everything below it stale, and it recomputes on
  read, only if a dependency actually changed. A diamond recomputes its join once per change
  (benchmark `diamond`: 7.8 → 2.6 ms), and a `Computed` nobody reads is not recomputed. An effect
  behind a `Computed` whose value didn't change is now queued and then skipped instead of never
  being queued; it still does not run.
- Short ASCII strings in a render batch are encoded and decoded without `Encoding.UTF8` /
  `TextDecoder`.
- The `.nwui` generator adds `using System.Threading.Tasks;` and `using NetWasm.UI.Forms;` to
  every generated file.

### Breaking changes

These apply if you used the projects in this repository before 0.1.0:

- **Import module renamed.** The browser module is now `nwui.dom`; it was `netwasm.ui.dom`.
  With the package, remove your own `<NetWasmJavaScriptModule … dom.mjs>` item; the package
  adds it.
- **`IDomHost.ApplyBatch`** takes a `ReadOnlySpan<byte>`; it took a `byte[]`.
- **Internal APIs.** `BatchWriter` and the low-level operations on `Renderer` are now internal.
  Use components and the `Html` API.
- **`Router.Install`** has a new parameter: `Router.Install(history, basePath = null)`.
- **`BrowserApp.Start`** has a new parameter: `BrowserApp.Start(root, selector, basePath = null)`.
  Code that compiled against the old signatures needs to be recompiled.
- **Dev server.** Run it as `dotnet nwui-dev` (from the package) or
  `dotnet run --project tools/DevServer` (in this repository). With `--no-watch` it no longer
  injects the live-reload script.

### Before 0.1.0

#### Core

- Signals (`Signal<T>`, `Computed<T>`, `Effect`, `Selector<TKey>`), a batching `Scheduler` and
  `Scope` ownership.
- Build-once components and the `Html` builder API: elements, static and reactive attributes,
  properties, events, `Bind`, `Spread`, `When`, keyed `Each` with a minimal-move diff.
- Binary render protocol: one `applyBatch` call per update, decoded by `dom.mjs`.
- Structured event payloads (`DomEvent`: key, value, checked, modifiers, button, coordinates).
- Client-side router: `Routes`, `Route` patterns with `{id}` and `{*rest}`, `Link`, `NavLink`,
  `MemoryHistory` for tests.
- Context and stores (`Context<T>`, `Provide`, `Use`) and lifecycle hooks (`OnMount`,
  `OnCleanup`).
- Error handling: `ErrorBoundary` with a fallback and `Reset()`, and a global `App.OnError`
  hook. Errors from builds, effects, event handlers and `OnMount` go to the nearest boundary.
  Unhandled errors are rethrown after the DOM update has been applied.

#### Templates

- `.nwui` templates compiled by a Roslyn source generator: `@expr`, attributes, events,
  `@bind`, `@ref`, `@if`/`else`, keyed `@foreach`, components, `@code`, `#line` mapping for
  C# errors.
- Child content and named slots (`Slot`, `@render`, `<template slot="…">`).
- `<ErrorBoundary>` with `<template slot="Fallback" context="error">`.
- Reactive props: `@prop` and `Prop<T>`.
- VS Code extension with syntax highlighting (`tools/vscode-nwui`).

#### Tooling

- Kestrel dev server (replacing a Python server): Brotli/gzip, correct MIME types, SPA fallback,
  live reload over WebSocket, build error overlay, content-hash change detection, `O1` dev
  builds, `no-cache` with 304s.
- Playwright E2E tests and GitHub Actions CI with a size report.
- Benchmark against SolidJS, React and Blazor WebAssembly (`benchmarks/`).

#### Size

- `Counter.wasm` reduced from 645 KB to 463 KB (102 → 77 KB Brotli): no interpolation with
  number holes, no `IFormattable`, a non-generic keyed-list diff, own URL encoding, no multicast
  delegates.

#### Performance (fixes found by the benchmark)

First run (Oz, script + layout) before the fixes: select row 40.8 ms, clear 119.9 ms, replace
213.8 ms, create 10,000 rows 2369.6 ms, reactive `broad` 3509.2 ms. After: 11.3, 15.8, 106.1,
1050.4 and 65.7 ms.

- Signals kept dependents in a `List` (`Contains` on subscribe, `Remove` on re-track), so many
  readers of one signal were O(n²). Links are now index-based (O(1)), and `Selector<TKey>` was
  added for selection state.
- `dom.mjs` scanned every listener for each released node; it now keeps a per-node handler list.
- `Each` row scopes were registered with (and never removed from) the owner scope.
- Reactive attributes emitted an op on every re-run; they now skip unchanged values.

#### Performance (template cloning and event delegation)

- `Template`: static HTML with holes (`<tag $>`, `<!--$-->`, `<!--@-->`) that the browser parses
  once and clones. New ops `DefineTemplate` and `CloneTemplate`; appending to a comment inserts
  before it, so any content can go into an insertion point.
- The `.nwui` generator turns every native element subtree into a static template; only bound
  attributes, handlers, `@expr` text and components/blocks are set per instance.
- Common bubbling events are delegated to one `document` listener per type.
- The benchmark row uses a `Template`. Creating 1,000 rows sends ~95 KB of ops instead of
  ~440 KB. Script + layout (Oz): create 1,000 rows 95.2 → 79.0 ms, replace 106.1 → 74.1,
  create 10,000 rows 1050.4 → 773.8, select 11.3 → 3.9, clear 15.8 → 12.5. The Wasm grows by
  ~5 KB raw (~1 KB Brotli) for the Counter sample.

#### Performance (fewer allocations per row)

- Signal/computation links keep the first link inline and only allocate an array from the second.
  A signal with one observer notifies it without a snapshot copy.
- Reactive text and attributes are `Effect` subclasses (`TextBinding`, `AttrBinding`) instead of
  an effect plus closures. `Effect` can be subclassed internally.
- `Attr.Static`/`Attr.Dynamic` and `OnClick(Action)` no longer wrap the callback in a closure;
  the renderer stores the `Listener` itself.
- `TemplateInstance` creates hole handles lazily and frees all hole ids in one dispose; scopes
  keep owned items in an array.
- `For`/`Each` skips the common prefix and suffix before diffing, so append, remove and swap only
  diff the changed keys. Duplicate keys are still rejected before the DOM is touched.
- Oz script time: create 10,000 rows ~420 → 271 ms, append 1,000 rows 53.6 → 45.1, reactive
  `deep` 33.4 → 14.2, `broad` 68.0 → 37.9, `create` 54.3 → 19.3. Download size unchanged.
