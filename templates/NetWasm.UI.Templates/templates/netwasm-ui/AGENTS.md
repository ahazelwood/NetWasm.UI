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
- For HTTP calls prefer `IFetchClient` from the `NetWasm.Browser` package (`Fetch.Default`):
  `HttpClient` adds about 200 KB (Brotli) to the download.
- The client starts in `Program.cs` with `NetWasmApp.CreateBuilder()`. Register app-wide state there
  with `builder.Services.AddSingleton<T>()` (one instance shared by every page, constructor
  injected) and resolve it with `@inject` or `Inject<T>()`, not with static fields.
- Packages are `NwUi.*`; namespaces are `NetWasm.UI.*`.

## Commands

- `dotnet nwui-dev`: build, serve on http://localhost:8765 and reload on save. Use it instead of
  `dotnet run`, which has no fallback to `index.html` for deep links.
- `dotnet publish -c Release`: production build in `bin/Release/net10.0-netwasm/publish`.
