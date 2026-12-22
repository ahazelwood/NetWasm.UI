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
- Packages are `NwUi.*`; namespaces are `NetWasm.UI.*`.

## Commands

- `dotnet test`: run the component tests (`NwUi.Testing` renders components in memory).
- `dotnet pack -c Release`: build the NuGet package.

Keep library code small for Wasm: avoid `ToLowerInvariant`, `char.IsWhiteSpace`,
`StringComparison.OrdinalIgnoreCase` and `Regex`; prefer ASCII loops.
