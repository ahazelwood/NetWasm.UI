# NetWasm.UI documentation

| Guide | What it covers |
|---|---|
| [Getting started](getting-started.md) | Prerequisites, the `dotnet new` template, the dev server |
| [Set up an app](setup.md) | Client only, ASP.NET Core server, wasi:http server, adding a client to an existing ASP.NET Core app |
| [Components and the C# API](components.md) | `Component`, elements, attributes, events, binding, `When`/`Each`, tabs that keep their state, props and slots |
| [Templates (`.nwui`)](templates.md) | The Razor-like template syntax, the source generator and editor support |
| [Reactivity](reactivity.md) | `Signal`, `[Reactive]` properties, `Computed`, `Effect`, `Watch`, `Selector`, batching, scopes, context, events (`EventChannel`) and lifecycle |
| [Services and DI](services.md) | `Services`, `Inject<T>()`, `@inject`, scoped and lazy services |
| [Async data and Suspense](async.md) | `Resource<T>`, `Suspense`, `fetch` and JSON |
| [Forms and validation](forms.md) | `Form`, `Field<T>`, validators, `@bind`, model binding (`Model<T>`, typed binders), accessible errors |
| [Build a component library](component-library-tutorial.md) | Tutorial: a headless library, its tests, a themed library on top, and packages |
| [Building a headless library](headless-libraries.md) | Layering, API conventions, compound components, dialog and menu patterns, an accessibility checklist |
| [Testing](testing.md) | Rendering components in unit tests with `NwUi.Testing` (preview) |
| [Error handling](error-handling.md) | `ErrorBoundary`, `App.OnError`, where exceptions go |
| [Routing](routing.md) | `Routes`, `Route`, `Link`, `NavLink`, route parameters, nested routes, routes that change, kept pages, base path |
| [Lazy routes and views](code-splitting.md) | `LazyPage`, `Lazy`, `<Lazy>` and preloading with NetWasm code splitting: pages and views whose code loads when first shown |
| [Web Workers](workers.md) | `NwUi.Workers` (preview): C# services in Web Workers, sending your own types, pools, cancellation, progress and streams |
| [JavaScript interop](js-interop.md) | `[JSImport]`, `[JSExport]`, Promises, callbacks, wrapping JS libraries in components |
| [Libraries and packages](libraries.md) | NuGet and .NET Standard packages, what fails at run time, your own component libraries, size |
| [Embedding](embedding.md) | Several apps on one page, `createDomHost` options |
| [Server-side rendering](ssr.md) | Rendering per request in ASP.NET Core or a NetWasm wasi:http server, hydration, transferred data, the `--fullstack` template (preview) |
| [Server Functions](server-functions.md) | `NwUi.ServerFunctions` (preview): typed queries, commands and streams, called directly in server renders and over HTTP in the browser |
| [Shared queries](data.md) | `NwUi.Data` (preview): reads shared by several components, transferred from a server render to hydration |
| [Edit models](reactive-models.md) | `NwUi.Reactive.Models` (preview): `[EditModel(typeof(Dto))]`, a reactive, editable copy of a DTO with change tracking |
| [Realtime events](realtime.md) | `NwUi.Realtime` (preview): events from the server and other browsers, delivered to `EventChannel<T>`, with audiences, groups and tenant partitions |
| [Push invalidation](data.md#push-invalidation-from-the-server) | `NwUi.ServerFunctions.Realtime` (preview): other users' commands refresh the queries on screen; edit forms hold their value and show a notice |
| [Publishing and size](deployment.md) | Release builds, what to deploy, hosting, caching, keeping the Wasm small |
| [Security](security.md) | Content Security Policy, Trusted Types, XSS |
| [Compatibility and versioning](compatibility.md) | Supported SDKs and browsers, the 0.x versioning policy |
| [Architecture](architecture.md) | How rendering works: the binary op batch, `dom.mjs`, events |
| [Benchmarks](benchmarks.md) | Keyed js-framework-benchmark results and local comparisons with SolidJS, React and Blazor WebAssembly |
| [Troubleshooting](troubleshooting.md) | Common problems and known limitations |
| [AI coding assistants](ai-assistants.md) | `AGENTS.md`, the agent skill, Context7, `llms.txt` and `llms-full.txt` |

Working on the framework itself? See [CONTRIBUTING.md](../CONTRIBUTING.md).
