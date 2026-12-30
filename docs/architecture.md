# Architecture

This page explains how NetWasm.UI works inside, for contributors. To build apps, start with
[Getting started](getting-started.md) instead.

## Why not a Blazor-style render tree?

NetWasm is a closed-world AOT toolchain: no reflection, no runtime code generation, and a small
output. Blazor-style render trees and reflection-driven binding do not fit that model.
NetWasm.UI instead uses:

- **Signals** (`Signal<T>`, `Computed<T>`, `Effect`) with automatic dependency tracking.
- **Build-once components.** `Build()` runs exactly once. Reactive expressions (`Func<T>` or
  signals) create targeted effects on single text nodes, attributes or properties.
- **A binary op batch.** All DOM mutations in a tick are encoded into one `byte[]`. A small JS
  decoder (`dom.mjs`) applies them in a single call.
- **One event entry point.** Events flow back through one JS→Wasm callback
  (`dispatch(handlerId, payload)`) that carries a small binary `DomEvent`. The handler runs in a
  scheduler batch, so a click that writes ten signals still yields one `applyBatch`.

The result: every state change crosses the Wasm→JS boundary **at most once**.

```mermaid
flowchart TB
    subgraph Wasm["C# (Wasm)"]
        S[Signal / Computed] --> E[Effect]
        E --> R[Renderer\nbinary op batch]
        SCH[Scheduler\nBatch / Flush] --> R
        D[Renderer.Dispatch] --> SCH
    end
    subgraph JS["dom.mjs"]
        AB[applyBatch] --> DOM[(DOM)]
        DOM -- events --> L[listener] --> CB[dispatch callback]
    end
    R -- "1 call: byte[]" --> AB
    CB -- "handlerId, payload" --> D
```

## Projects

| Project | Role |
|---|---|
| `src/NetWasm.UI` | Reactivity, renderer, components, `Html` API, router. Targets `net10.0-netwasm`, `net10.0` (tests, servers) and `netstandard2.1` (component libraries). Has no browser dependency. |
| `src/NetWasm.UI.Browser` | `[JSImport]`/`[JSExport]` bindings, `BrowserApp`, browser history, `dom.mjs`, `binding.mjs` (model binding support, bundled only into apps that bind), `files.mjs` (file support, bundled only into apps that read files) and `announce.mjs` (focus and announcements after a navigation, bundled only into apps that turn on `RouterOptions.Focus` or `Announce`). `net10.0-netwasm` only. |
| `src/NetWasm.UI.Generator` | Roslyn incremental source generator for `.nwui` templates (`netstandard2.0`). |
| `src/NetWasm.UI.Server` | Server rendering: `ServerRenderer` and `HtmlDomHost`, an HTML-writing decoder of the render protocol. `net10.0` (ASP.NET Core) and `net10.0-netwasm` (wasi:http). |
| `src/NetWasm.UI.AspNetCore` | Hosting in ASP.NET Core: `MapNetWasmUI`, live reload and publishing the client with the server. `net10.0`. |
| `src/NetWasm.UI.Primitives` | Headless components built on the core: dialog, popover, menu, select, combobox, command, tabs, accordion, focus scope and more. `netstandard2.1`. |
| `src/NetWasm.UI.Testing` | `TestRenderer` and `FakeDomHost`, for unit tests of components. `net10.0`. |
| `src/NetWasm.UI.Workers` | Typed C# Web Workers: `AddWorker<T>()` and `AddWorkerPool<T>()`. `net10.0-netwasm` and `netstandard2.1`. |
| `src/NetWasm.UI.Workers.Generator` | Source generator for `[WorkerContract]` interfaces: the proxy an app calls, the `[JSExport]` methods a worker exports, and the code that sends your own types between them as bytes (`netstandard2.0`). |

The core talks to the browser only through `IDomHost` (`ApplyBatch`). That is why unit tests can
run on `net10.0` against `FakeDomHost`, an in-memory decoder of the same protocol.

## Reactivity internals

**Subscriptions.** A `Signal<T>` keeps its subscribers in two-way links that remember their index
on both sides (as in Solid). Subscribing and unsubscribing are O(1), even with thousands of
readers.

**Propagation is push-pull.**

- A changed signal marks its observers Dirty, and everything further down Check, without running
  anything.
- Before a computation runs, it refreshes its sources in order. It re-runs only if one of them
  changed; otherwise it goes back to Clean.
- A `Computed<T>` recomputes on read, and only propagates if its value changed.
- A `Selector` is told the same way, but reads its source in the flush, before the next effect
  runs (or earlier, if `Is` or a `Computed` is read meanwhile). So every observer of a shared
  `Computed` is marked before the selector pulls it.

**Scheduling.** `Effect` re-runs are queued on the `Scheduler`. At batch depth 0 the queue is
flushed, and the `Renderer` ships one batch to the host. `OnMount` callbacks run after that, in
their own batch.

**Ownership.** A `Scope` owns disposables (effects, nested scopes, components). Scopes form a tree
that context lookups walk. `Each` rows get scopes detached from the owner (the list disposes
them), so removed rows do not accumulate in the parent scope.

**Kept pages.** A page put aside (`Route.KeepAlive`) keeps its scope, marked as paused. The
scheduler makes effects in a paused scope wait, as it does for a branch whose condition is about to
run. All pages put aside are in one list and their waiting effects in one queue, which goes back to
the scheduler after each page change: the effects of the page shown then run, the others wait again. `KeepAlive` plugs the code in through `KeptHooks`, so other apps don't include it.

**Keyed lists.** `Each` diffs the old and new keys with a longest-increasing-subsequence pass, and
emits the minimum number of `InsertBefore` ops. The diff is non-generic (`KeyedList` over boxed
keys) to keep the Wasm small.

## Render protocol

The renderer encodes DOM mutations as a stream of ops:

- each op starts with an opcode (`u8`);
- integers are little-endian `i32`;
- strings are a `u32` byte length followed by UTF‑8;
- booleans are `u8`.

The ops are defined in `src/NetWasm.UI/Dom/Op.cs`. Four decoders mirror it: `dom.mjs`,
`build/prerender.mjs`, `FakeDomHost.cs` and `HtmlDomHost.cs`. Change them together.

| Op | Operands | Note |
|----|----------|------|
| CreateElement / CreateText / CreateAnchor | id, tag / text / – | anchors are comment nodes used as insertion markers |
| CreateSvgElement | id, tag | an element in the SVG namespace (`createElementNS`), from `Html.SvgEl` |
| SetText, SetAttribute, RemoveAttribute, SetProperty, SetBoolProperty | id, … | |
| AppendChild, InsertBefore | parent/reference, child | `InsertBefore` uses `reference.parentNode`; appending to a comment inserts before it (template insertion points) |
| Remove / Release | id | `Remove` detaches but keeps the handle; `Release` drops it and its listeners |
| ReleaseBlock | firstId, count | `Release` for the ids `firstId` to `firstId + count - 1`: the nodes of a template clone, or of several clones whose ids follow each other (a cleared list sends one) |
| AddListener | id, event, handlerId, flags, [keys] | flags: 1 = preventDefault, 2 = stopPropagation, 4 = preventDefault only for a plain primary click, 8 = capture, 16 = passive (8 and 16 are never delegated), 32 = preventDefault only when the event carries files (dragged over, dropped or pasted), 64 = preventDefault only for the keys in a key list. With 64, a str with the list (keys separated by spaces, as `ListenerFlags.PreventDefaultKeys` takes them) follows the flags; without it, nothing does |
| RemoveListener | id, handlerId | |
| AddGlobalListener | target (u8: 0 = document, 1 = window), event, handlerId, flags, [keys], withinId (0 = none) | a `document` or `window` listener (`Html.OnDocument`, `Html.OnWindow`); with a `withinId`, the event says whether its target is inside that element |
| RemoveGlobalListener | handlerId | also stops an `ObserveResize` |
| ObserveResize | id, handlerId | a `ResizeObserver` on the element (`Html.OnResize`); dispatches a `resize` event with the element's rect |
| Mount | id, selector | `document.querySelector(selector).appendChild`. A target with `data-nwui-hydrate` or `data-nwui-prerender` is hydrated when the page loaded its hydration script (server rendering, or prerendering with `NetWasmUIHydrate`); otherwise its content is replaced |
| Portal | id, selector | appends to the target like `Mount` (`Html.Portal`), but never replaces prerendered content |
| Call | id, method, argCount (u8), args (str)… | calls `node[method](...args)` with string arguments |
| Focus | id | |
| FocusEdge | id, edge (u8: 0 = first, 1 = last) | focuses the first or last tabbable descendant (not disabled, not inert, visible), or the element itself if there is none |
| DefineTemplate | templateId, html | parses the HTML into a `<template>` once and records the paths to its holes |
| DefineSvgTemplate | templateId, html | `DefineTemplate` for SVG content (`Template.Svg`, and `.nwui` blocks inside an `<svg>`): the HTML is parsed inside an `<svg>` wrapper, which is then dropped, so its elements are SVG elements. `build/prerender.mjs` treats it as `DefineTemplate`, since the page's parser puts the serialized markup in the SVG namespace |
| CloneTemplate | templateId, firstId | clones it; the root gets `firstId`, hole *i* gets `firstId + i` |
| TemplateListener | templateId, hole, event, slot (u8), flags, [keys] | the element at that hole of every clone listens for the event, with no op per clone. The event is dispatched to handler 0, with the clone's `firstId` (i32) and the slot before the event payload. See [Rows](#rows) |
| SetTextInt | id, value (i32) | sets a text node to the decimal number, so C# builds no string |
| RemoveRange | firstId, endId | detaches `firstId` and its next siblings up to, not including, `endId` (a keyed list replaced or cleared). `dom.mjs` removes nothing unless `endId` is a later sibling of `firstId`. C# has released the rows by then, so when other code detached or moved one of the two, the rows still on the page stay there and the list no longer tracks them. In WebKit it takes the nodes of a `RemoveRange`, and of the `Remove` ops that follow each other, last first: WebKit renumbers every list item after a removed one |
| RemoveAnimated | id | `Remove` that lets an element animate out: sets `data-state="closed"` and `inert`, waits for its finite CSS animations and transitions (including descendants), then detaches it. Comes from `Show`/`For` with `.AnimateExit()`; the handle can be released at once because the host keeps its own reference. `build/prerender.mjs` removes at once |
| SetSelectedValues | id, count, values (str)… | a `<select multiple>`: selects the options with these values, now and when options are added or change later in the batch |

Node ids are allocated in C#. `dom.mjs` keeps an id → node table and, per node, a list of
handlers, so releasing a node also drops its listeners.

### UTF-8 in the core

Inside `src/NetWasm.UI`, UTF‑8 goes through the internal `Utf8` class: the op strings
(`BatchWriter`), the [event payload](#event-payload) (`DomEvent`) and percent-encoding
(`Routing.Url`). Use `Utf8` there, not `Encoding.UTF8`:

- In a NetWasm module, `Encoding.UTF8` brings the base library's whole encoder and decoder, about
  7 KB Brotli in every app.
- `Utf8` writes and reads the same bytes. A lone surrogate is written as U+FFFD, and each maximal
  invalid byte sequence reads as one U+FFFD, as `Encoding.UTF8` and the browser's `TextDecoder` do.
- The test `NetWasm_UI_uses_its_own_UTF_8_and_not_Encoding_UTF8` fails if `Encoding.UTF8` comes
  back into `src/NetWasm.UI` outside `#if NWUI_ISOLATED`, the .NET server build, where
  `BatchWriter` keeps it for speed.
- Other projects (the server host, `NetWasm.UI.Testing`) may still use `Encoding.UTF8`. So may an
  app's own code, which then pays for it in its own module.

An app that ships `Encoding.UTF8` anyway can have `Utf8` use it (`NetWasmUIUseSystemUtf8=true`,
see [Keeping the Wasm small](deployment.md#keeping-the-wasm-small)):

- `Utf8.SystemEncoding.cs` holds those calls and is the one file the test allows.
- Its `UseSystemUtf8` getter is a feature switch (`[FeatureSwitchDefinition]`). The NetWasm
  compiler replaces it with the project's value before it works out what is reachable, so a module
  has either `Encoding.UTF8` or `Utf8`'s own code, never both.
- Where the app doesn't set the switch, the library's embedded `ILLink/ILLink.Substitutions.xml`
  (`featuredefault="true"`) folds it to false. Without that file the getter would read
  `AppContext` at run time and both encoders would be compiled.
- `Utf8SystemEncodingTests` checks that the attribute, the substitution and the MSBuild item name
  the same switch.

What `Utf8` costs in speed, against `Encoding.UTF8` in the same page (Wasm at Oz, headless
Chromium, median time per call to read the bytes back as a string):

| Text | `Encoding.UTF8` | `Utf8` | Difference |
|---|---:|---:|---:|
| ASCII, 100 bytes | 36 ns | 39 ns | +3 ns |
| ASCII, 10,000 bytes | 1.7 µs | 2.2 µs | +0.5 µs |
| Swedish, 100 bytes | 129 ns | 127 ns | −2 ns |
| Swedish, 10,000 bytes | 9.2 µs | 8.0 µs | −1.2 µs |
| Japanese, 100 bytes | 167 ns | 212 ns | +45 ns |
| Japanese, 10,000 bytes | 11.4 µs | 15.2 µs | +3.8 µs |
| Russian, 100 bytes | 85 ns | 152 ns | +67 ns |
| Russian, 10,000 bytes | 5.5 µs | 12.5 µs | +7.0 µs |

This read runs once per event value or URL, not per frame. A key press in a 10,000-byte Japanese
text area costs about 4 µs more, and in Russian, the slowest text measured, about 7 µs, against a
16,000 µs frame at 60 Hz. A short value costs a few ns to about 0.07 µs. Writing the page doesn't
go through it for ASCII text. So the 7 KB `Utf8` saves is worth more than the time it costs.

Reading 16 ASCII bytes at a time (`Vector128`, .NET builds only) keeps ASCII and mostly-ASCII text
close to `Encoding.UTF8`; a byte that is not ASCII goes through the byte loop. In that loop a
two-byte letter (Latin accents, Cyrillic, Greek, Hebrew, Arabic) is read with one check of each
byte, before the general decoder that handles every other sequence. Against the general decoder
alone, that reads Russian about a third faster (207 → 152 ns for 100 bytes, 2.0 → 1.25 µs for
1,000, 19.0 → 12.5 µs for 10,000) and Swedish 4–9% faster (132 → 127 ns for 100 bytes,
8.8 → 8.0 µs for 10,000), and leaves ASCII and Japanese within the noise of the measurement
(about ±4%).

Russian still gains least from the blocks: its letters are two bytes each and its only ASCII is
the space between words, so each space starts a block that keeps just that one byte. Starting a
block only when two ASCII bytes follow would help Russian but slow down Swedish, so a block starts
at any ASCII byte.

## Templates

The generator parses a `.nwui` file into a small tree (elements, text, `@expr`, `@if`,
`@foreach`, components, slots). It emits `Template`/`Html`/`TemplateRuntime` calls into a
`partial class` with a `Build()` override. Native elements become static templates (see the next
section). User C# is emitted under `#line` directives, so compiler errors point at the template.
For the user-facing syntax, see [Templates](templates.md).

## Static templates

A static template is a piece of HTML that the host parses once and then clones, instead of
building it node by node. The generator turns every native element subtree of a `.nwui` file into
a static template. Only bound attributes, handlers, `@expr` text and components/blocks cost ops
per instance.

**Holes.** The generator writes the list of holes next to the HTML (`new("<p><!--$--></p>", "p,$")`),
so an app whose templates are all `.nwui` files carries no scanner. For a `Template` written in C#,
`Template.cs` scans the HTML for them, without parsing it into nodes. A hole is one of:

- the root element;
- an element with a bare `$` attribute;
- `<!--$-->`, which becomes an empty text node;
- `<!--@-->`, which stays a comment and is used as an insertion point.

`dom.mjs` finds the same holes in the parsed `<template>`, so both sides agree on the numbering.

**Define and clone.**

- A template is defined lazily, the first time it is cloned in a renderer generation.
- `Clone()` then reserves consecutive ids and emits one `CloneTemplate` op.
- `dom.mjs` clones the parsed template in its own inert document. A template with custom elements
  is imported into the page's document first.
- `dom.mjs` finds a clone's text holes when they are first written to. Asking for an element or an
  insertion point finds all of the clone's holes, because what is done with those can change the
  clone's structure.

### Rows

The element of an `@foreach` body is a template too, and a list clones it once per item. Here the
generator goes further, because a long list pays for everything a row allocates. It emits
`TemplateRuntime.Rows(items, key, template, slots, setup, bind, events)`. The three functions take
the row and its item, and are shared by all rows:

- `bind` writes the row's `@expr` text and plain bound attributes. Each row is one `TemplateRow`,
  which is also the effect that runs `bind`. So a row has one effect instead of one per binding,
  and no closure or delegate of its own. The row remembers what each binding wrote, and sends an
  op only for a value that changed.
- `events` receives the row's `@on…` handlers for delegated events. The listeners are declared
  on the template (`Template.Listen`, the `TemplateListener` op), so a row has no listener object
  and no listener op. The host dispatches such an event with the row's first node id and the
  listener's slot. The renderer finds the row in a table indexed by node id.
- `setup` applies everything else: components, blocks, `@bind`, `@ref`, handlers for events the
  host does not delegate, and all attributes of an element that has `@attributes`. It runs once
  per row.

**Scopes.**

- A row with `setup` gets a scope of its own for what `setup` creates. The list disposes it when
  the row goes.
- A row without `setup` owns nothing but its bindings and template listeners, so it has no scope.
  It runs in the list's owner (for context and error boundaries), and the list disposes the
  `TemplateRow` itself.
- A row's event handlers run in a scope of the row's own, made on the row's first event and
  disposed with the row. So a timer, channel subscription or document listener that a handler
  starts goes away with the row, not with the list.

**When a key gets a new item.** The keyed list keeps a row while its key is in the list and has
the same item. When a new list has a different item for that key (another object or, for a value
type or a string, a value that is not equal), the whole row shows the new item:

- A row without `setup` takes it in place: `bind` runs for the new item, and later events get it.
- A row with `setup` is disposed and rendered again for the new item, in the same position
  (`KeyedList.Replace`), because what `setup` created was built for the old one.
- Every other keyed list (`Each`, a `@foreach` that is not rows) keeps the item each entry was
  rendered for, and replaces the entry the same way.
- When the items are their own keys (no `@key`), a key that stays has an equal item, so nothing is
  compared.

A row that throws while the list changes, as it is built or for its new item, is skipped. It keeps its place in the
order with an empty slot until the change is done, because the list matches rows with items by index. `KeyedList.Finish`
then drops it, so the next change finds the key missing and builds the row again, and throws the error.

## Event delegation

Bubbling events in a fixed set are not attached per element. The set is `click`, `dblclick`,
`input`, `change`, `submit`, `keydown`, `keyup`, pointer/mouse up/down, `focusin`/`focusout`,
`contextmenu` and `beforeinput`.

1. `AddListener` stores `[handlerId, flags]` on the node (`node.$$nw[type]`).
2. The first time a type is needed, `dom.mjs` adds one listener for it on `document`.
3. On an event, it walks `parentNode` up from the target. It applies each handler's flags, builds
   the payload once and calls `dispatch`. `stopPropagation` ends the walk.

Other events use a direct listener on the element. Delegated handlers run after native listeners
on ancestors.

## Event payload

JS → Wasm, decoded by `DomEvent.Decode`:

```
u8 flags, i32 button, i32 clientX, i32 clientY, str key, str value
  then, optionally: i32 targetId, i32 relatedTargetId, str newState, str pointerType
  then, optionally: u8 inputFlags, u32 count, str values[count]
  then, when inputFlags has files: u32 fileCount, file[fileCount]
flags = ctrl 1 | shift 2 | alt 4 | meta 8 | checked 16 | repeat 32 | inside 64 | relatedInside 128
inputFlags = composing 1 | values 2 | files 4 | filesCut 8
file = i32 id, f64 size, f64 lastModified (ms since 1970, UTC; NaN when unknown),
       str name, str type, str relativePath
```

- Each optional part is left out when it and everything after it are empty.
- An empty payload means "plain event, no data".
- `payloadFor` in `dom.mjs` is the production encoder. `DomEvent.Encode()` is the C# reference
  encoder, used by tests.

## Prerendering

The user-facing side is in [Prerendering](deployment.md#prerendering).
`NetWasm.UI.Prerender.targets` runs after `Publish`, the preload injection and, if enabled,
`NetWasm.UI.Versions.targets` ([versioned files](deployment.md#versioned-files)). It calls
`build/prerender.mjs` in Node once for all routes.

1. **Parent process.** It reads the published page, removes any earlier
   `<!--nwui:prerender-->…<!--/nwui:prerender-->` block, and writes `--shell` if requested. It then
   runs one child process per route (`spawnSync`). Each route needs its own process, because the
   bundled `nwui.dom` module keeps its default host in a module-level variable. A route that fails
   prints `NetWasm.UI prerender warning: …` and exits with code 0. MSBuild reports that line as a
   warning and leaves the page as it was.
2. **Child process.** It enables Wasm exception handling (`--experimental-wasm-exnref`) if Node
   needs it, and adds the browser APIs that the NetWasm loader uses: `fetch` for `file:` URLs,
   `Blob`/`URL.createObjectURL` as `data:` URLs, and a stub `document` with `title`, `baseURI`
   and `querySelector`. It sets `globalThis.__nwuiPrerenderHost` to an in-memory DOM host, which
   `dom.mjs` uses in place of `createDomHost()`. The host reports the route, under the base path,
   as the current location, so the router renders that page. Then the child imports the app
   module and calls the start export.
3. **In-memory DOM.** The host decodes the same [render protocol](#render-protocol) as `dom.mjs`,
   into a tree of plain objects. `DefineTemplate` parses the template HTML with a small
   parser, and finds the holes by the same rules as the browser. Listeners are ignored.
   Properties such as `value`, `checked` and `disabled` become attributes, so they appear in the
   HTML.
4. **Snapshot.** The child waits until no batch has arrived for 100 ms, for at most 3 s. That
   lets timers, resolved promises and local fetches render. It then serializes the mounted
   children and the last `document.title`, and prints them as JSON.
5. **Injection.** The parent writes the HTML between the markers inside the mount element. It
   adds `data-nwui-prerender` to the element, and replaces `<title>`. With `NetWasmUIHydrate`, the
   page also gets `nwui.hydrate.js`, and Mount hydrates the prerendered children, as for
   [server rendering](#server-rendering). Without it, Mount replaces them. `serialize` writes the
   same `<!--nw-->` text markers as `HtmlNode`.

### Contributions from packages

While a route renders, the child process sets `globalThis.nwuiPrerender` (it is absent in the
browser). A package's own JavaScript module, running inside the app, uses it to put content into
nodes the app created. An example is a rendered markdown body that is otherwise empty until the
app starts.

| Member | Meaning |
|---|---|
| `version` | `1`. A package checks `globalThis.nwuiPrerender?.version >= 1` and does nothing otherwise. |
| `options` | A frozen object of the `--option name=value` pairs, from `NetWasmUIPrerenderOption` items in the package's build targets. Values are strings; the core doesn't interpret them. |
| `parse(html)` | The template parser, returning plain nodes: `{ type: "element", tag, attrs: [[name, value]], children }`, `{ type: "text", data }`, `{ type: "comment", data }`, with `source: true` (values as written in HTML). It is not a full HTML parser: close every tag. |
| `insert(id, nodes, { before })` | Puts plain nodes into the node the app created with that id: as the children of an element that has none, or, with `before: true`, before it (a fragment's anchor). Returns `false` and writes nothing if the node is unknown or refused, and always with `--hydrate` (below). Without `source`, text and attribute values are plain text and are escaped. |

The core keeps the page well-formed, and nothing more. It is not a sanitizer: handlers and URLs
pass, and content policy stays in the package.

- Nodes are serialized, never pasted as a string, so every element and comment is closed.
- A `<script>` the package creates is dropped (inserted at runtime it would never run, in a page
  it would), and a `<plaintext>` is unwrapped. `<base>` and `<meta http-equiv>` are dropped: they
  would change where the page's own module script loads from, or reload the page. So are
  `shadowroot*` attributes: a declarative shadow root would hide the app's nodes until the app
  starts.
- A tag or attribute name that isn't valid drops the element with its content, or the attribute.
  An `attrs` entry that isn't a `[name, value]` pair is skipped.
- A comment that could end early, or that looks like the prerender or hydration markers, is
  dropped. So are attribute values that contain those markers, `data-nwui-*` attributes and
  `id="nwui-state"`: the next publish and hydration read them, the last as the transfer state.
  With `source: true`, an `id` written with a character reference is dropped too. `<` and `>` in a
  contributed attribute value are written as character references; the app's own attribute values
  are written as before.
- Raw text and escapable raw text elements (`style`, `xmp`, `iframe`, `noembed`, `noframes`,
  `noscript`, `textarea`, `title`) take text only, in any context. That includes inside `svg` and
  `math`, where HTML parsing resumes at `foreignObject` and the other integration points, and
  whether the package created them or the app did. A `<script>` the app created does too, so a
  package can fill an empty `<script type="application/ld+json">`. `before: true` inside one of
  them returns `false`.
- Their text is checked joined. Text that is written as it is (all of them but `textarea` and
  `title`) is refused if it contains any `<`, so nothing in it is markup in any context: CSS
  doesn't need one. `JSON.stringify` does not escape `<`, so a package writing JSON must do it
  itself, or `insert` returns `false` when the JSON holds a `<`:
  `JSON.stringify(data).replace(/</g, "\\u003c")` (still valid JSON, the same value once parsed).
  In a script that also rules out `<!--` and `<script`, which can keep its end tag from closing it.
  Text for `textarea` and `title` is always escaped, and refused only if it contains their end tag
  (ASCII case-insensitive). A refused text drops the element, or `insert` into it returns `false`.
- Whether text is written as it is or escaped is decided when the page is written, from where the
  element is then: inside `svg` and `math` all text is escaped. The app may fill a target before
  attaching it, or move it later.
- `insert` returns `false` for a `<plaintext>` the app created, as a target or as an anchor's
  parent, and for any node the app put inside a text-only element or a `<plaintext>`: the parser
  reads all of it as text. Contributed nodes the app moves into one later are left out of the page.
- Nodes nested more than 1,000 deep, given to `insert` or `parse`, throw a `RangeError`; `insert`
  writes nothing.
- With `--hydrate` (`NetWasmUIHydrate`), `insert` returns `false`. Hydration matches the page's
  nodes to the app's own tree by position, and that tree has no contributed nodes: they would be
  removed, and before an anchor they would shift the app's own nodes out of place.

Nothing changes for an app without such a package: no new output, and the option list is empty.

## Server rendering

The user-facing side is in [Server-side rendering](ssr.md).

**One render.** `ServerRenderer.RenderAsync`:

1. gives the render its own runtime state (on .NET), or resets the globals (in a NetWasm server);
2. installs `HtmlDomHost` as the renderer's host, and a `MemoryHistory` router at the request path;
3. mounts the root. `HtmlDomHost` decodes the [render protocol](#render-protocol) into a small
   tree (`HtmlNode`, `HtmlText`), and parses `DefineTemplate` HTML with the same hole rules as
   `dom.mjs`;
4. waits until `ServerRendering.PendingLoads` is zero, or the timeout. Resources count their loads
   there;
5. serializes the tree, and the values that keyed resources recorded in `TransferState`.

**Concurrency.** On .NET, each render's runtime state is an internal `RenderState`. It is bound to
the thread while the render's code runs (see [Globals](#globals)). `MapNetWasmUI` renders requests
concurrently, each on its own state, behind one FIFO `ConcurrencyLimiter` per app
([Concurrent renders](ssr.md#concurrent-renders)). A request keeps its permit until every load
its render started has finished. Direct `RenderAsync` calls and the NetWasm server still run one
at a time, behind a semaphore.

**Hydration in the browser.** `Mount` on a `data-nwui-hydrate` (or `data-nwui-prerender`) target
builds the client tree detached, and walks it against the server's nodes (`hydrate.js`, which
only pages that hydrate load). Matching nodes are adopted: the renderer's node ids map to the
server's nodes, and
attributes, text and listeners move over. A node that does not match is replaced, and counted in
a console warning.

## Globals

`Scheduler`, `Renderer`, the dependency tracker and `Router.Current` are static. That keeps the
code small and fast, but it means one app per Wasm module instance.

The browser and NetWasm builds compile them as plain fields, with no lookup or check.

The `net10.0` build used by .NET servers needs several renders at once, so there these statics
are properties that forward to the current `RenderState`:

- There is one `RenderState` per server render, plus one for code that runs outside renders
  (tests, a console).
- A finished render's state is cleared and kept for the next render, so its buffers and tables
  are not allocated again. It gets a new token, so its old signals still count as another
  render's.
- A signal records the state it belongs to, and throws when another render uses it.
