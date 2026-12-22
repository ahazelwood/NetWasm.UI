# Instructions for AI coding agents

This project uses [NetWasm.UI](https://github.com/matengo/NetWasm.UI), a signal-driven C# UI
framework compiled ahead-of-time to WebAssembly with NetWasm. It is not Blazor: Blazor APIs and
habits do not apply.

- Documentation in one file: https://matengo.github.io/NetWasm.UI/llms-full.txt
- Agent skill with the essentials: https://github.com/matengo/NetWasm.UI/tree/main/skills/netwasm-ui

## Rules

- `Build()` and `.nwui` markup run once. Only reads inside lambdas (`Text(() => …)`, `When`,
  `Each`) or `@expr` in a template update. A `signal.Value` read in `Build` or `OnInit` is a
  snapshot.
- In `.nwui` templates, only `@if`, `@switch` and `@foreach` exist. Each template, branch and loop body has
  exactly one root node. Create `Computed`, `Resource` and effects in `partial void OnInit()`.
- Use `@prop Type Name = default;` (`Prop<T>`) for component inputs that change; plain properties
  are read once. Lists mutated in place need `signal.Touch()`.
- NetWasm has no reflection. Use a source-generated `JsonSerializerContext`. `HttpClient`,
  `System.Text.Json` and LINQ are built in; do not add `NetWasm.System.*` packages.
- For HTTP calls use `IFetchClient` from `NetWasm.Browser` (`Fetch.Default`, already referenced),
  as `WeatherApi` does: `HttpClient` adds about 200 KB (Brotli) to the download.
- The client starts in `Program.cs` with `NetWasmApp.CreateBuilder()`. Register app-wide state there
  with `builder.Services.AddSingleton<T>()` (one instance shared by every page, constructor
  injected) and resolve it with `@inject` or `Inject<T>()`, not with static fields.
- Packages are `NwUi.*`; namespaces are `NetWasm.UI.*`.

<!--#if (fullstack) -->
<!--#if (ssr) -->
## Fullstack: server rendering, Server Functions and queries

- The pages, `AppRoot`, the DTOs and the API contract live in `NwUiApp.Shared`. The server renders
  every page per request, and the client hydrates it: both must render the same markup.
<!--#else -->
## Fullstack: Server Functions and queries

- The pages and `AppRoot` live in `NwUiApp.Client`, and the browser renders them; the server serves
  the client's `index.html` for every page. The DTOs and the API contract live
  in `NwUiApp.Shared`. To render on the server and hydrate, create the app with `--fullstack --ssr`.
<!--#endif -->
- The API is an interface that inherits `IServerContract` (`IWeatherApi`); its DTOs are plain classes or records, serialized by generated code (no JSON context).
<!--#if (aspnetcore) -->
  The server implements it (`WeatherStore` in `NwUiApp.Server`), registers it with
  `AddServerService<IWeatherApi, WeatherStore>(...)` and maps it with `MapServerFunctions()`; the
  client registers
<!--#else -->
  The server implements it (`WeatherStore` in `NwUiApp.Server`) and serves it from a
  `ServerFunctionHost` in `ServiceExports.cs`: `.Add<IWeatherApi, WeatherStore>(...)`, then
  `Functions.TryHandleAsync(request)` in `Handle`. Always dispose the request; the
  client registers
<!--#endif -->
  the generated proxy with `AddServerClient<IWeatherApi>()`. Do not hand-write
  endpoints, proxies or JSON for contract methods. Every server service needs a guard
  (`AllowAnonymous()`, `RequireAuthorization(...)`).
<!--#if (ssr) -->
- Pages read data with the generated query helpers (`Api.GetForecastQuery()`, NwUi.Data) created in
  `OnInit`. With `Transfer = true` the server's result comes with the page, and hydration calls
  nothing. Use `Refetch()` to reload.
<!--#if (aspnetcore) -->
- Services the server registers in its DI container resolve with `@inject` during the server
  render, per request.
<!--#else -->
- During the server render, `@inject IWeatherApi` gets the guarded service from
  `Functions.AddTo(new Services(), request)`; add other services to that `Services`.
<!--#endif -->
- Code that only works in the browser (JS interop, `localStorage`) belongs in effects or event
  handlers.
<!--#else -->
- Pages read data with the generated query helpers (`Api.GetForecastQuery()`, NwUi.Data) created in
  `OnInit`; they call the API from the browser and cache the result. Use `Refetch()` to reload.
<!--#endif -->

<!--#elif (ssr) -->
## Server rendering

- The pages, `AppRoot` and the API types live in `NwUiApp.Shared`. The server renders every page
  per request (`NetWasm.UI.Server`), and the client hydrates it: both must render the same markup.
- Data a page shows on the first render comes from a keyed `Resource.Create("key", fetch,
  serialize, deserialize)`: the server sends it with the page, and the browser starts with it.
- Services differ per side: the server registers `WeatherStore`, the client `HttpWeatherApi`. Code
  that only works in the browser (JS interop, `localStorage`) belongs in effects or event handlers.

<!--#endif -->
## Commands

<!--#if (aspnetcore) -->
- `dotnet watch --project NwUiApp.Server --no-hot-reload`: run the server and client with live
  reload.
<!--#if (ssr || fullstack) -->
- `dotnet publish NwUiApp.Server -c Release`: publish the server with the client.
<!--#else -->
- `dotnet publish NwUiApp.Server -c Release`: publish the server with the prerendered client.
<!--#endif -->
<!--#else -->
- `dotnet publish NwUiApp.Server -c Release -o publish`, then
  `wasmtime serve -Sp3 -Scli --addr 127.0.0.1:5180 publish/NwUiApp.Server.wasm`: build the server
  component with the client embedded, and run it. There is no live reload: publish again after a
  change. Install wasmtime from https://wasmtime.dev.
<!--#endif -->