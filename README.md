# NetWasm.UI

A reflection-free, signal-driven C# UI framework for the browser, compiled ahead-of-time to
WebAssembly with [NetWasm](https://www.netwasm.com). Inspired by Solid and Svelte rather than
Blazor: components build their DOM once, fine-grained signals patch exactly the nodes that
changed, and every state change crosses the Wasm→JS boundary **at most once**.

**Documentation and live examples: [netui.dev](https://netui.dev/)**
([source](site/): statically generated with NetWasm.UI's server renderer, with the interactive parts as a small NetWasm.UI app).

> **Status: 0.24, an early but usable release.** The packages are on NuGet and the framework is
> tested in Chromium, Firefox and WebKit. The public API may still change in 0.x releases; every
> change is listed in the [CHANGELOG](CHANGELOG.md). See
> [Compatibility and versioning](docs/compatibility.md).

## Get started in 30 seconds

You need the [.NET SDK 10.0.3xx or 11](https://dotnet.microsoft.com/download).

```shell
dotnet new install NwUi.Templates
dotnet new netwasm-ui -o MyApp
cd MyApp
dotnet nwui-dev            # → http://localhost:8765, rebuilds and reloads on save
```

The template brings:

- a router,
- a C# component,
- two `.nwui` pages,
- CSS,
- the `nwui-dev` dev server, as a local .NET tool.

Want an ASP.NET Core backend on the same origin? Use the hosted template (needs .NET 11). It
creates a client, a server and a shared library, with prerendering and live reload:

```shell
dotnet new netwasm-ui-hosted -o MyApp
cd MyApp
dotnet watch --project MyApp.Server --no-hot-reload
```

Add `--ssr` to render every page on the server per request and hydrate it in the browser
([server-side rendering](docs/ssr.md), preview). Add `--fullstack` (preview) for a
generated, typed API: the server implements a shared C# interface and the browser gets a generated
client; with `--ssr` too, the page's data arrives with the page. Add `--server netwasm` for a NetWasm wasi:http
server instead of ASP.NET Core, run with `wasmtime serve`.

Building a component library? `dotnet new netwasm-ui-lib -o MyUi` creates a headless library and its
tests; see the [component library tutorial](docs/component-library-tutorial.md).

Every template includes an `AGENTS.md` for AI coding agents; see
[AI coding assistants](docs/ai-assistants.md).

Read [Getting started](docs/getting-started.md) next, and [Set up an app](docs/setup.md) for every
way to host the client: on its own, with ASP.NET Core or a wasi:http server, or inside an existing
ASP.NET Core app.

## Packages

All packages are on nuget.org and are released together with the same version number. Package IDs
start with `NwUi` because the `NetWasm.` prefix on nuget.org belongs to the NetWasm toolchain; the
namespaces are `NetWasm.UI`.

| Package | What it is | Install |
|---|---|---|
| [`NwUi.Browser`](https://www.nuget.org/packages/NwUi.Browser) | The package an app references: the browser host and the `nwui.dom` module. It brings in `NwUi`. | `dotnet add package NwUi.Browser` |
| [`NwUi`](https://www.nuget.org/packages/NwUi) | The core: signals, components, router, forms and the `.nwui` template compiler. | Comes with `NwUi.Browser`. |
| [`NwUi.Templates`](https://www.nuget.org/packages/NwUi.Templates) | `dotnet new netwasm-ui`, `dotnet new netwasm-ui-hosted` (ASP.NET Core or NetWasm server, optionally server-rendered) and `dotnet new netwasm-ui-lib` (component library). | `dotnet new install NwUi.Templates` |
| [`NwUi.DevServer`](https://www.nuget.org/packages/NwUi.DevServer) | `dotnet nwui-dev`: publishes, serves (Brotli, SPA fallback) and live-reloads. | In the template. Otherwise `dotnet tool install --local NwUi.DevServer`. |
| [`NwUi.AspNetCore`](https://www.nuget.org/packages/NwUi.AspNetCore) | Hosts the app in ASP.NET Core next to your API: `MapNetWasmUI()`, live reload and client publishing. See [ASP.NET Core](docs/deployment.md#aspnet-core-with-an-api-on-the-same-origin). | `dotnet add package NwUi.AspNetCore` (in the server). |
| [`NwUi.Server`](https://www.nuget.org/packages/NwUi.Server) (preview) | Server-side rendering with hydration, in ASP.NET Core (through `NwUi.AspNetCore`) or a NetWasm wasi:http server. See [Server-side rendering](docs/ssr.md). | Comes with `NwUi.AspNetCore`. Otherwise `dotnet add package NwUi.Server`. |
| [`NwUi.Workers`](https://www.nuget.org/packages/NwUi.Workers) (preview) | Typed C# Web Workers: a shared interface, `AddWorker<T>()` / `AddWorkerPool<T>()` and a source generator. See [Web Workers](docs/workers.md). | `dotnet add package NwUi.Workers` in the app, the worker and the contracts project. |
| [`NwUi.ServerFunctions`](https://www.nuget.org/packages/NwUi.ServerFunctions) (preview) | Typed Server Functions: a shared `IServerContract` interface with plain DTOs in JSON or MessagePack, streaming queries (`IAsyncEnumerable<T>`), `AddServerClient<T>()` in the browser and a source generator. See [Server Functions](docs/server-functions.md). | `dotnet add package NwUi.ServerFunctions` in the shared project and the client. |
| [`NwUi.ServerFunctions.AspNetCore`](https://www.nuget.org/packages/NwUi.ServerFunctions.AspNetCore) (preview) | The server side: `AddServerService<T, TImpl>()` and `MapServerFunctions()`, with authorization and validation on every call. | `dotnet add package NwUi.ServerFunctions.AspNetCore` in the server. |
| [`NwUi.ServerFunctions.Redis`](https://www.nuget.org/packages/NwUi.ServerFunctions.Redis) (preview) | Retried commands run once across several server instances: `AddRedisIdempotencyStore()` keeps idempotency keys in Redis. See [Redis](docs/server-functions.md#redis). | `dotnet add package NwUi.ServerFunctions.Redis` in the server. |
| [`NwUi.ServerFunctions.Server`](https://www.nuget.org/packages/NwUi.ServerFunctions.Server) (preview) | The host-agnostic server side, which the ASP.NET Core package builds on: `ServerFunctionHost` serves contracts from a NetWasm wasi:http component, and server filters run around every call. | `dotnet add package NwUi.ServerFunctions.Server` in a wasi:http server. |
| [`NwUi.Data`](https://www.nuget.org/packages/NwUi.Data) (preview) | Shared queries: one load per key for all the components that read it, transferred from a server render to hydration. With Server Functions, generated `…Query()` helpers. See [Shared queries](docs/data.md). | `dotnet add package NwUi.Data` in the shared project (or the app). |
| [`NwUi.Reactive.Models`](https://www.nuget.org/packages/NwUi.Reactive.Models) (preview) | Edit models: `[EditModel(typeof(Dto))]` makes a reactive, editable copy of a type you don't own, with `From`, `Apply`, `ToDto` and change tracking (`IsDirty`, `AcceptChanges`, `RevertChanges`). See [Edit models](docs/reactive-models.md). | `dotnet add package NwUi.Reactive.Models` in the app. |
| [`NwUi.Realtime`](https://www.nuget.org/packages/NwUi.Realtime) (preview) | Realtime events from the server and other browsers: plain `IRealtimeEvent` DTOs, delivered over one shared connection to the same `EventChannel<T>` components use for local events. See [Realtime events](docs/realtime.md). | `dotnet add package NwUi.Realtime` in the shared project and the client. |
| [`NwUi.Realtime.AspNetCore`](https://www.nuget.org/packages/NwUi.Realtime.AspNetCore) (preview) | The server side: `AddRealtime()`, `MapRealtime()` and `IRealtimePublisher`, with audiences, groups, tenant partitions and authorization. | `dotnet add package NwUi.Realtime.AspNetCore` in the server. |
| [`NwUi.Realtime.Redis`](https://www.nuget.org/packages/NwUi.Realtime.Redis) (preview) | Realtime events across several server nodes, over Redis pub/sub: `o.UseRedis()`. See [Redis](docs/realtime.md#redis). | `dotnet add package NwUi.Realtime.Redis` in the server. |
| [`NwUi.ServerFunctions.Realtime`](https://www.nuget.org/packages/NwUi.ServerFunctions.Realtime) (preview) | Push invalidation: when another user's command changes data, the server tells the open apps over the realtime connection and their queries load again; `HoldRemoteChanges()` keeps an edit form's value and flags the change instead. See [Push invalidation](docs/data.md#push-invalidation-from-the-server). | `dotnet add package NwUi.ServerFunctions.Realtime` in the shared project and the client. |
| [`NwUi.ServerFunctions.Realtime.AspNetCore`](https://www.nuget.org/packages/NwUi.ServerFunctions.Realtime.AspNetCore) (preview) | The server side: `AddServerInvalidation()` pushes the `[Invalidates]` of successful commands, and `IServerInvalidator` pushes from jobs and webhooks. ASP.NET Core only. | `dotnet add package NwUi.ServerFunctions.Realtime.AspNetCore` in the server. |
| [`NwUi.Primitives`](https://www.nuget.org/packages/NwUi.Primitives) (preview) | Headless components for design systems: disclosure, accordion, tabs, popover, tooltip, menu, dialog and alert dialog, select, combobox, multi-select combobox, command menu, focus scope, roving focus and typeahead. See [Building a headless library](docs/headless-libraries.md#building-on-nwuiprimitives). | `dotnet add package NwUi.Primitives` in the component library or app. |
| VS Code: *NetWasm.UI templates (.nwui)* | Syntax highlighting for `.nwui`. | See [Editor setup](#editor-setup). |
| [SharpLsp](https://github.com/Nimblesite/SharpLsp) (third party) | C# IntelliSense in `.nwui`: hover, completion, go to definition, references, rename, live errors. VS Code and other LSP editors. | See [Editor setup](#editor-setup). |

### Editor setup

For the full `.nwui` experience in VS Code, install two extensions:

**1. NetWasm.UI templates: syntax highlighting.** It is not on the Marketplace yet. Install it
from a GitHub release:

1. Download `nwui.vsix` from the [latest release](https://github.com/matengo/NetWasm.UI/releases/latest).
2. Run `code --install-extension nwui.vsix`. Or, in VS Code, open the Extensions view, click
   **…** and choose **Install from VSIX…**.

To build it from source, see [tools/vscode-nwui](tools/vscode-nwui/README.md).

**2. SharpLsp: C# IntelliSense.** Hover, completion, go to definition, find references,
rename and errors while you type, for the C# in your templates.

1. Install [SharpLsp](https://marketplace.visualstudio.com/items?itemName=nimblesite.sharplsp)
   (0.40.2 or later): `code --install-extension nimblesite.sharplsp`.
2. Add this to `.vscode/settings.json`:

   ```json
   {
     "sharplsp.templates.extensions": [".nwui"]
   }
   ```

Other editors (Neovim, Helix, Zed, …) can use SharpLsp with a `sharplsp.toml`. See
[IntelliSense with SharpLsp](docs/templates.md#intellisense-with-sharplsp) for setup and known
limitations.

## Quick look

You write components as `.nwui` templates (HTML with Razor-style `@`). A source generator
compiles them at build time:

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

Prefer plain properties? `[Reactive]` puts a signal behind a `partial` property, in `@code` or
any C# class ([Reactive properties](docs/reactivity.md#reactive-properties)):

```razor
<button @onclick="Count++">Clicked @Count times</button>

@code {
    [Reactive] private partial int Count { get; set; }
}
```

You can also write components directly in C#, which is what the generator emits:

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

## Size and speed

- **Size:** the whole demo app (counter, todos, router, forms, nested components) is about
  **135 KB** with Brotli, Wasm and JavaScript together. CI fails a pull request that grows it
  past its [size budget](size-budget.json).
- **Speed:** in a [keyed js-framework-benchmark snapshot](docs/benchmarks.md#js-framework-benchmark-snapshot),
  NetWasm.UI 0.16.0 and Vue Vapor both scored 1.11 on weighted slowdown, versus 4.92 for Blazor
  WebAssembly 11.0.0 (4.95 with AOT). In our separate
  [repository benchmarks](docs/benchmarks.md#results), DOM updates are
  on par with SolidJS (0.85–1.07× its time; slowest when appending rows), and reactive and compute
  workloads are faster than Solid, most of them about 2× (up to 9× for compute). It is faster than
  React on every DOM case, and 3–36× faster than Blazor WebAssembly (interpreter) with a ~17×
  smaller download.
- **Startup:** `dotnet publish` adds preload tags for the runtime modules and the Wasm to
  `index.html`, so everything downloads in parallel instead of one import level at a time. On
  ordinary broadband the demo app renders in about 315 ms instead of 700 ms. See
  [Startup preloading](docs/deployment.md#startup-preloading). With
  `NetWasmUIPrerender=true`, the first screen of each listed page is rendered into its HTML at
  publish time, so content shows before the Wasm has loaded. See
  [Prerendering](docs/deployment.md#prerendering). [Server-side rendering](docs/ssr.md) (preview) renders each request
  in ASP.NET Core or a NetWasm server, and the client hydrates the page instead of rendering it again.

## Requirements

| | |
|---|---|
| .NET SDK | 10.0.3xx or 11.0.x (C# 15 needs 11). The NetWasm SDK is resolved from `global.json`. |
| NetWasm.Sdk | 0.18.1, target framework `net10.0-netwasm` |
| Browsers | Chrome/Edge 137+, Firefox 131+, Safari 18.4+ (needed for Wasm exception handling with `exnref`) |

**Licensing.** NetWasm.UI is MIT. The NetWasm compiler and tools use the
[NetWasm Community License](https://github.com/zion-sati/NetWasm):

- It is free for individuals, open source, education, and organisations with fewer than 250
  employees and under USD 10 M in revenue.
- Larger organisations need a sponsorship.
- NetWasm's CoreLib and runtime are MIT, and the apps you build can use any license.

Check the current terms before you adopt it.

## Try the samples

From a clone of this repository:

```powershell
dotnet run --project tools/DevServer -- samples/Counter   # counter, todos, routing, forms, components
dotnet run --project tools/DevServer -- samples/Fetch     # fetch (NetWasm.Browser) + System.Text.Json with Suspense
dotnet run --project tools/DevServer -- samples/Widgets   # several apps on one page
dotnet run --project tools/DevServer -- samples/Interop   # a JS library wrapped in a component
dotnet run --project tools/DevServer -- samples/Primitives # every primitive, generic item select, table and model binding
dotnet run --project tools/DevServer -- samples/Board     # [Reactive] classes, SignalList, [Computed] and an edit model
dotnet run --project tools/DevServer -- samples/KeptPages # pages that keep their state while another is shown
dotnet run --project tools/DevServer -- samples/Workers   # C# services in Web Workers: one worker and a pool
dotnet run --project tools/DevServer -- samples/Tsp       # route optimizer in a pool of Web Workers
pwsh site/build.ps1 -Serve                                # the project website, netui.dev
dotnet run --project samples/Hosted/Hosted.Server         # hosted in ASP.NET Core with an API
dotnet run --project samples/Ssr/Ssr.AspNetCore          # server rendering and hydration in ASP.NET Core
```

`samples/Ssr` also runs as a NetWasm wasi:http server under `wasmtime serve`; see its
[README](samples/Ssr/README.md).

## Built with NetWasm.UI

Component libraries and apps built on NetWasm.UI:

| Project | What | Links |
|---|---|---|
| **NetWasm.UI Kit** | Styled, accessible components inspired by shadcn/ui. Add the ones you need with a CLI and own the code: C#, Tailwind CSS, no Node | [Repo](https://github.com/matengo/NetWasm.UI.Kit) · [Demo](https://matengo.github.io/NetWasm.UI.Kit/) |
| **Cloudflare Workers .NET samples** | Cloudflare Workers in C# with [SharpFlare](https://github.com/sebastienros/SharpFlare): KV, R2, queues, cron, the Cache API and a Durable Object over WebSockets, with a NetWasm.UI client served by the same worker | [Demo](https://netwasm-poc.mailpost.workers.dev/) |
| **Dnet.NetWasm** | The Datalnet component library (Dnet.Blazor's look, tokens and themes) ported natively to signals, including the `BlgGrid` data grid | [Repo](https://github.com/ValdtechSSO/DnetNetWasmUI) · [Demo](https://www.datalnet.com/netwasm/BlGrid?theme=liquid-glass&lang=en) |
| **BlaizioNw** | 77 components, a chart for 10 million points, a data grid for 1 million rows and a scheduler | [Repo](https://github.com/james-j-li/blaizio-netwasm) · [Demo](https://james-j-li.github.io/blaizio-netwasm/) |
| **NetWasm.UI.Magic** | A NetWasm.UI client hosted in ASP.NET Core that calls the server with [MagicOnion](https://github.com/Cysharp/MagicOnion) over gRPC-Web and MessagePack | [Repo](https://github.com/matengo/NetWasm.UI.Magic) |
| **Metro** | A live map of a made-up city's metro. Close a station, and a Web Worker plays a thousand days and streams how late the trains get | [Repo](https://github.com/ahazelwood/NetWasm.UI.Showcase) · [Demo](https://ahazelwood.github.io/NetWasm.UI.Showcase/metro/) |
| **Darkroom** | A photo editor: light, color, a tone curve and grain, worked out by a pool of Web Workers. Your photo stays in the browser | [Repo](https://github.com/ahazelwood/NetWasm.UI.Showcase) · [Demo](https://ahazelwood.github.io/NetWasm.UI.Showcase/darkroom/) |

Community packages that add what NetWasm.UI leaves out of its core. Each lives in its own repository and has its
own releases:

| Package | What | Links |
|---|---|---|
| [`NwUi.Contrib.RawHtml`](https://www.nuget.org/packages/NwUi.Contrib.RawHtml) | Raw HTML, sanitized by default: `Html.Raw(html)` in place and `Html.InnerHtml(html)` as an element's content, with allowlist policies, prerendering and Trusted Types support | [Repo](https://github.com/ahazelwood/NetWasm.UI.Contrib.RawHtml) · [Docs](https://github.com/ahazelwood/NetWasm.UI.Contrib.RawHtml/blob/main/docs/raw-html.md) · [Examples](https://ahazelwood.github.io/NetWasm.UI.Contrib.RawHtml/) |
| [`NwUi.Contrib.Styles`](https://www.nuget.org/packages/NwUi.Contrib.Styles) | Scoped component styles: a `Card.nwui.css` or `Card.nwui.scss` next to a component, its classes renamed for that component and exposed as C# constants. Build time only. Opt-in companions: `NwUi.Contrib.Styles.Sass` (full Sass with Dart Sass) and `NwUi.Contrib.Styles.Targets` (Lightning CSS for older browsers) | [Repo](https://github.com/ahazelwood/NetWasm.UI.Contrib.Styles) · [Docs](https://github.com/ahazelwood/NetWasm.UI.Contrib.Styles#readme) · [Examples](https://ahazelwood.github.io/NetWasm.UI.Contrib.Styles/) |
| [`NwUi.Contrib.Virtualization`](https://www.nuget.org/packages/NwUi.Contrib.Virtualization) | Virtual lists, grids and masonry for thousands of items: only what is in view is rendered, items can have any size, and what the user is reading stays in place while items load, resize or are added above it. Paged data, load-more, sticky group headers and tables | [Repo](https://github.com/ahazelwood/NetWasm.UI.Contrib.Virtualization) · [Docs](https://github.com/ahazelwood/NetWasm.UI.Contrib.Virtualization/blob/main/docs/guide.md) · [Examples](https://ahazelwood.github.io/NetWasm.UI.Contrib.Virtualization/) |

Built something with NetWasm.UI? Open a pull request that adds it here.

## Documentation

- [Getting started](docs/getting-started.md): the template, the dev server and a first component
- [Set up an app](docs/setup.md): client only, ASP.NET Core, wasi:http, or an existing ASP.NET Core app
- [Components and the C# API](docs/components.md), including
  [building component libraries](docs/components.md#building-component-libraries): element calls,
  outside-click listeners, DOM reads, portals and ids
- [Templates (`.nwui`)](docs/templates.md)
- [Tutorial: a component library](docs/component-library-tutorial.md): headless library, tests, design system, NuGet
- [Building a headless library](docs/headless-libraries.md): conventions, compound components, patterns, accessibility
- [Reactivity](docs/reactivity.md): signals, batching, context, events, lifecycle
- [Services and DI](docs/services.md): `Services`, `Inject<T>()`, `@inject`
- [Async data and Suspense](docs/async.md): `Resource<T>`, `Suspense`, `fetch`
- [Realtime events](docs/realtime.md): events from the server and other browsers, audiences, groups, multi-tenant (preview)
- [Push invalidation](docs/data.md#push-invalidation-from-the-server): refresh other users' queries when a command changes data; hold edit forms (preview)
- [Forms and validation](docs/forms.md)
- [Routing](docs/routing.md): parameters, nested routes, base path
- [Lazy routes and views](docs/code-splitting.md): pages and views whose code loads when first shown (code splitting)
- [Testing](docs/testing.md): rendering components in unit tests (preview)
- [Error handling](docs/error-handling.md): `ErrorBoundary` and `App.OnError`
- [Web Workers](docs/workers.md): C# services in Web Workers, one per service or a pool (preview)
- [JavaScript interop](docs/js-interop.md): `[JSImport]`, callbacks, wrapping JS libraries
- [Libraries and packages](docs/libraries.md): NuGet, .NET Standard and component libraries
- [Embedding and several apps on one page](docs/embedding.md)
- [Server-side rendering](docs/ssr.md): per request in ASP.NET Core or a NetWasm wasi:http server, with hydration (preview)
- [Publishing and size](docs/deployment.md)
- [Security](docs/security.md): Content Security Policy, Trusted Types, XSS
- [Compatibility and versioning](docs/compatibility.md)
- [Architecture](docs/architecture.md)
- [Benchmarks](docs/benchmarks.md)
- [Troubleshooting and known limitations](docs/troubleshooting.md)
- [AI coding assistants](docs/ai-assistants.md): `AGENTS.md`, the agent skill, Context7, `llms.txt`

## AI coding assistants

NetWasm.UI is new, so AI models have not seen it in training. Give your assistant the docs:

- **`AGENTS.md`:** projects created with `dotnet new netwasm-ui`, `netwasm-ui-hosted` and
  `netwasm-ui-lib` include an `AGENTS.md` with the rules agents most often get wrong.
- **Agent skill:** copy [`skills/netwasm-ui`](skills/netwasm-ui/SKILL.md) to your project's
  `.github/skills/` (GitHub Copilot) or `.claude/skills/` (Claude Code).
- **Context7:** assistants with the Context7 MCP server can look up the current docs and samples.
- **`llms.txt`:** [llms.txt](https://netui.dev/llms.txt) indexes the guides, and
  [llms-full.txt](https://netui.dev/llms-full.txt) is all of them in one file.

[AI coding assistants](docs/ai-assistants.md) shows how to set each one up.

## Repository layout

| Path                         | What                                                                 |
|------------------------------|----------------------------------------------------------------------|
| `src/NetWasm.UI`             | Core: reactivity, binary renderer, component/builder API, router, forms. Targets `net10.0-netwasm`, plus `net10.0` for tests. |
| `src/NetWasm.UI.Browser`     | Browser host: `[JSImport]` bindings and the `dom.mjs` decoder. `net10.0-netwasm` only. |
| `src/NetWasm.UI.Generator`   | Roslyn source generator: `*.nwui` templates → `Component` partial classes. Ships inside the `NwUi` package. |
| `src/NetWasm.UI.Server`      | `NwUi.Server`: server-side rendering to HTML for hydration (ASP.NET Core and NetWasm wasi:http). |
| `src/NetWasm.UI.AspNetCore`  | `NwUi.AspNetCore`: hosting in ASP.NET Core, live reload and client publishing. |
| `src/NetWasm.UI.ServerFunctions` | `NwUi.ServerFunctions`: Server Functions contracts, the HTTP client transport and (in `src/NetWasm.UI.ServerFunctions.Generator`) the source generator. |
| `src/NetWasm.UI.ServerFunctions.Server` | `NwUi.ServerFunctions.Server`: host-agnostic Server Functions guards, filters and negotiation, and `ServerFunctionHost` for wasi:http. |
| `src/NetWasm.UI.ServerFunctions.AspNetCore` | `NwUi.ServerFunctions.AspNetCore`: Server Functions registration, guard and endpoints in ASP.NET Core. |
| `src/NetWasm.UI.ServerFunctions.Redis` | `NwUi.ServerFunctions.Redis`: the idempotency store in Redis. |
| `src/NetWasm.UI.Data` | `NwUi.Data`: shared queries and their transfer to hydration. |
| `src/NetWasm.UI.Reactive.Models` | `NwUi.Reactive.Models`: edit models and (in `src/NetWasm.UI.Reactive.Models.Generator`) their source generator. |
| `src/NetWasm.UI.Realtime` | `NwUi.Realtime`: realtime events in the browser app (one shared Server-Sent Events connection). |
| `src/NetWasm.UI.Realtime.AspNetCore` | `NwUi.Realtime.AspNetCore`: the realtime endpoint, publisher, groups and partitions in ASP.NET Core. |
| `src/NetWasm.UI.Realtime.Redis` | `NwUi.Realtime.Redis`: the realtime backplane over Redis pub/sub. |
| `src/NetWasm.UI.ServerFunctions.Realtime` | `NwUi.ServerFunctions.Realtime`: pushed query invalidation in the browser app, and `HeldQuery<T>` for edit forms. |
| `src/NetWasm.UI.ServerFunctions.Realtime.AspNetCore` | `NwUi.ServerFunctions.Realtime.AspNetCore`: the server filter that pushes command invalidations, and `IServerInvalidator`. |
| `src/NetWasm.UI.Primitives`  | `NwUi.Primitives`: headless components (`netstandard2.1`): dialog, popover, menu, select, combobox, command, tabs, accordion, tooltip, focus scope, … |
| `samples/Counter`            | Demo app: counter, todos, routing, nested routes, forms and `/components`. |
| `samples/KeptPages`          | Pages that keep their state while another page is shown, three ways to refresh them on return, tabs that keep what was typed, and a route table that changes; also at [netui.dev/kept-pages/](https://netui.dev/kept-pages/). |
| `samples/LazyRouting`        | Lazy routes and views with NetWasm code splitting: `LazyPage`, `<Lazy>`, preloading on hover, retry after a failed load. |
| `samples/Fetch`              | `fetch` (NetWasm.Browser) + `System.Text.Json` with `Resource` and `Suspense`. |
| `samples/Realtime`           | Realtime chat with `NwUi.Realtime`: an ASP.NET Core server, a browser app and shared event types. |
| `samples/LiveOrders`         | Push invalidation: an order list that shows other users' saves, and an edit form that holds its value and shows a notice. |
| `samples/Widgets`            | Several independent apps (Wasm instances) on one page.              |
| `samples/Interop`            | `[JSImport]`, `JSObject`, callbacks and Promises: a JS library in a component. |
| `samples/Primitives`         | `NwUi.Primitives` components (dialog, popover, menu, select, combobox, command, accordion, …), a generic item select, a data table, model binding and the template language. |
| `samples/Board`              | Reactive models: a board of lanes and cards as `[Reactive]` classes with `SignalList` properties, `[Computed]` counts, and an editor on an `[EditModel]` of the card, beside its own source. |
| `samples/Primitives.Theme`   | A design system on top of `NwUi.Primitives`: wrapper components and a stylesheet asset. |
| `samples/Ssr`                | Server rendering and hydration, with an ASP.NET Core server and a NetWasm wasi:http server (`wasmtime serve`). |
| `samples/Workers`            | `NwUi.Workers`: C# services in Web Workers, one worker and a pool, with progress and cancellation. |
| `samples/Tsp`                | Route optimizer (traveling salesman) in a pool of Web Workers; also on GitHub Pages at `/tsp/`. |
| `samples/Hosted`             | ASP.NET Core server with a weather API hosting a prerendered client; uses only the NuGet packages. |
| `site/`                      | The project website, netui.dev: statically generated with NetWasm.UI's server renderer and published to Azure Static Web Apps. |
| `templates/`                 | The `dotnet new netwasm-ui`, `netwasm-ui-hosted` and `netwasm-ui-lib` template package. |
| `tests/NetWasm.UI.Tests`     | xunit tests against an in-memory `FakeDomHost`.                      |
| `tests/NetWasm.UI.E2E`       | Playwright browser tests against the samples (Chromium, Firefox, WebKit). |
| `tools/DevServer`            | `nwui-dev`: Kestrel dev server with Brotli, live reload and an error overlay. |
| `tools/size-report`          | Brotli/gzip size report and the budget check CI runs.                |
| `tools/coverage-report`      | Line and branch coverage summary of the unit tests, for CI.          |
| `tools/vscode-nwui`          | VS Code extension: `.nwui` syntax highlighting.                      |
| `benchmarks/`                | Comparison with SolidJS, React and Blazor WebAssembly.               |

## Known limitations

- No reflection on NetWasm, so libraries that rely on it throw at run time. See
  [Libraries and packages](docs/libraries.md).
- One app per Wasm module.
- Server-side rendering is in preview. [Prerendered](docs/deployment.md#prerendering) and
  [server-rendered](docs/ssr.md) pages are hydrated, but handlers only work once the Wasm has loaded.
- No hash routing; the server must fall back to `index.html` for app routes.
- No hot reload; live reload takes ~3 s and keeps simple signal values and form state.
- `.nwui` C# IntelliSense needs [SharpLsp](docs/templates.md#intellisense-with-sharplsp); there is
  no first-party language server. Control flow is only
  `@if`/`@switch`/`@foreach`. A generic component tag infers its type arguments from attributes
  C# can infer from; give them (`TItem="Fruit"`) when none does, for `@ref`, or on a `.nwui`
  component whose property types a template can't name (such as `Model<T>`) or whose type
  parameter constraints name your own types (such as `where TItem : IEntity`). See
  [Type inference](docs/templates.md#type-inference).

See [Troubleshooting](docs/troubleshooting.md#known-limitations).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for building, tests and the public API workflow.
The [roadmap](ROADMAP.md) and [design proposals](designs/README.md) describe future work.
See the [changelog](CHANGELOG.md) for what has changed.

## License

MIT – see [LICENSE](LICENSE).
