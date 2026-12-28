# Contributing

## Build and test

```powershell
dotnet build NetWasm.UI.slnx
dotnet test tests/NetWasm.UI.Tests                 # core unit tests (net10.0, < 1 s)
```

Unit tests run the core on `net10.0` against `FakeDomHost`, an in-memory decoder of the
[render protocol](docs/architecture.md#render-protocol). When you add an op, update `Op.cs`,
`Renderer`, `dom.mjs`, `build/prerender.mjs` (it has its own decoder), `src/NetWasm.UI.Server/HtmlDomHost.cs` (server rendering)
and `FakeDomHost.cs` together.

### Browser (E2E) tests

```powershell
dotnet build tests/NetWasm.UI.E2E
pwsh tests/NetWasm.UI.E2E/bin/Debug/net10.0/playwright.ps1 install chromium   # once
dotnet test tests/NetWasm.UI.E2E
```

The fixture starts the dev server (`--no-watch`, free port), waits for the first publish and runs
each test in a fresh Chromium context. Any console error or uncaught page error fails the test.
A sample is published when the first test that uses it starts, so a filtered run
(`--filter FullyQualifiedName~RoutingTests`) publishes only what it needs.

`node tools/e2e-progress/e2e.mjs` runs the same tests and shows how far they are: each test as it
finishes, and a count every 30 seconds. It takes the options of `dotnet test`, such as `--no-build`
and `--filter`. CI uses it, and puts the failures and the slowest tests on the run's summary page.

- `NETWASM_UI_E2E_URL=http://localhost:8765` reuses a server you already run.
- `HEADED=1` shows the browser.
- `E2E_BROWSER=firefox` or `E2E_BROWSER=webkit` runs the tests in another engine. The default
  is `chromium`. Install the engine first with `playwright.ps1 install firefox`.
- `E2E_CHANNEL=chrome` or `E2E_CHANNEL=msedge` uses an installed Chrome or Edge instead of
  Playwright's Chromium (`E2E_CHANNEL=chromium`). On Windows ARM64 the default is an installed
  Chrome, else Edge: Playwright only ships an x64 Chromium there, and under emulation the Debug
  Wasm in the Workers and Tsp samples is too slow.

### Template grammar tests

```powershell
cd tools/vscode-nwui
npm install
npm test
```

### CI

`.github/workflows/ci.yml` runs on `ubuntu-latest` and has these jobs:

- **`build`**: the whole solution, the server-rendering gate and outcome checks (`SsrBench verify`), the
  `.nwui` grammar tests with the packaged VS Code extension, and an `Oz` publish of `samples/Counter`
  checked against [`size-budget.json`](size-budget.json).
- **`unit`**: the unit tests, including the generator snapshots, with a code coverage summary on the
  run's page. The summary only reports: there is no threshold, and it can't fail the job. To measure
  locally, see [docs/testing.md](docs/testing.md#measure-this-repositorys-coverage).
- **`test`**: passes when `build` and `unit` did. `main` requires it by name.
- **`e2e`**: the E2E tests in Chromium, Firefox and WebKit, each in three parts that run side by
  side. `PART_1` and `PART_2` in the workflow list the test classes of two parts; part 3 runs every other class.
- **`e2e-browsers`**: passes when every `e2e` job did. `main` requires it by name.
- **`pack`**, then **`packages-templates`**, **`packages-fullstack`** and **`packages-apps`** side by
  side: pack the NuGet packages, then create, build and publish apps from the templates against them.
- **`packages`**: passes when those four did. `main` requires it by name.

A pull request that only changes Markdown files in `docs/` or `designs/`, or the changelog and other
guides at the root, skips `e2e` and the package jobs.

`.github/workflows/site.yml` builds the website, [netui.dev](https://netui.dev/), and deploys it
to Azure Static Web Apps on every push to `main` that touches `site/`, `src/`, `docs/`,
`README.md` or `llms.txt`; pull requests that touch `site/` or `docs/` get a preview. It
publishes `llms.txt` and builds `llms-full.txt` from `README.md` and the guides in the order of
`docs/README.md`. It needs the `AZURE_STATIC_WEB_APPS_API_TOKEN` secret, see
[`site/README.md`](site/README.md). `.github/workflows/pages.yml` keeps the old GitHub Pages
address redirecting to netui.dev.

### Performance guards

Speed and size come first in NetWasm.UI, and per-update costs creep in quietly: an extra DOM op
per component, a delegate per effect run, a second flush per update. The guards below catch these
in CI deterministically. Wall-clock benchmarks stay out of CI (they are too noisy on shared
runners); run them by hand, see [Benchmarks](#benchmarks).

When a guard fails, first check whether the extra cost is a mistake. If it is intended, update the
expected value or budget **in the same pull request** and say why in the description.

**Render ops and flushes** (`tests/NetWasm.UI.Tests/PerformanceGuardTests.cs`). Mounts and
updates typical views against the fake DOM host and asserts the exact DOM ops per step, grouped
and counted (for example `"InsertBefore x2"` for swapping two rows of a keyed list): a component
mount/update with splatted attributes, a keyed list (`Each` and a template `For` with row events),
a `When` toggle and an effect with a cleanup. An update that changes the content of 100 slot
fallback regions must ask the host once (one check round for all of them). Every update must also cause exactly one
`Scheduler.Flushed` notification and at most one batch. The failure message prints the expected
and actual ops; paste the actual string into the test if the change is intended.

**Allocations** (same file). Measures managed bytes allocated per operation with
`GC.GetAllocatedBytesForCurrentThread`, after 1,000 warm-up calls, taking the lowest of three
rounds of 10,000 calls and rounding down to whole bytes, so JIT tiering and one-off runtime work
aren't counted. The measured paths are a signal write that re-runs an effect, an effect run with
a cleanup, a signal write that updates a DOM attribute, an event dispatch and a row event
dispatch in a 100-row `For`, and a signal write that re-runs an effect in each of 100 slot fallback
regions, building the `@bind` content for a text input and a checkbox form field, and a
template row created and removed. The DOM host is swapped for a no-op one while measuring, so only
NetWasm.UI's own allocations count. Budgets are today's values with no slack: lower one when you
make a path cheaper. The tests run in a non-parallel collection.

**Size budget.** The `build` job publishes `samples/Counter` with `Oz` and fails when the raw or
Brotli size of its `.wasm`, or of all its `.wasm`, `.mjs` and `.js` files together, exceeds
[`size-budget.json`](size-budget.json). The sizes are in the job summary. The SDK is pinned in
`global.json`, so the output is the same on every run; the budgets have about 1% headroom. To
update them:

```powershell
dotnet publish samples/Counter -c Release -p:NetWasmOptimization=Oz
node tools/size-report/size-report.mjs samples/Counter/bin/Release/net10.0-netwasm/publish --name Counter --write-budget size-budget.json
```

`--write-budget` sets each budget to the current size plus 1%, rounded up to whole KiB.

**Server-rendering outcomes** (`tests/NetWasm.UI.Tests/ServerRenderGateTests.cs` and the
`SsrBench verify` step). With barriers the test releases by hand, never sleeps, they pin what
`ServerRenderer` and `MapNetWasmUI` do today: while request A awaits its data, request B waits for
the one-render gate and either gets its turn after A or returns the client shell; a pending load at
the render timeout gives a partial page, a cancelled request an abort and a throwing page an error,
and concurrent users never see each other's data. When a change alters one of these outcomes on
purpose (designs/0002 does), update the check in the same pull request. The timings of the same
harness are in [Server rendering](docs/benchmarks.md#server-rendering).

### Generator snapshots

`GeneratorSnapshotTests` runs the `.nwui` generator over the samples, the website, the
benchmark, the `dotnet new` templates, the test templates and a small corpus in
[`tests/NetWasm.UI.Tests/GeneratorSnapshots`](tests/NetWasm.UI.Tests/GeneratorSnapshots/README.md),
and compares every generated file with a committed snapshot. Templates that don't use a new
feature must generate the same code byte for byte, so new template features must be opt-in (for
example behind an MSBuild property). If your change alters the generated code on purpose, update
the snapshots in the same pull request and explain why in it:

```powershell
$env:NWUI_UPDATE_SNAPSHOTS=1; dotnet test tests/NetWasm.UI.Tests --filter GeneratorSnapshotTests; Remove-Item env:NWUI_UPDATE_SNAPSHOTS
```

```bash
NWUI_UPDATE_SNAPSHOTS=1 dotnet test tests/NetWasm.UI.Tests --filter GeneratorSnapshotTests
```

The variable is ignored when `CI=true`, so CI never rewrites snapshots.

### Public API

Every library under `src/` uses the public API analyzer (`src/Directory.Build.props`); the source
generators don't. A new public member fails
the build with `RS0016` until it is listed in that project's `PublicAPI.Unshipped.txt`. Copy the
signature from the build error; `dotnet format analyzers --diagnostics RS0016` does not handle
every case.

At a release, the `Unshipped` lines move to `PublicAPI.Shipped.txt`. Removing or changing a
shipped member is a breaking change; list it in the CHANGELOG.

### References between packages

A `ProjectReference` becomes a minimum version in the package. If the project uses `internal` members
of the other one (`InternalsVisibleTo`), or public members that are hidden or may change in any
version, add `ExactVersion="true"` to the reference. The package then requires exactly the version it
was built with (`src/Directory.Build.targets`).

### Packages and the template locally

```powershell
$feed = "$env:TEMP\nwfeed"
dotnet pack src/NetWasm.UI -c Release -o $feed
dotnet pack src/NetWasm.UI.Browser -c Release -o $feed
dotnet pack tools/DevServer -c Release -o $feed
dotnet pack templates/NetWasm.UI.Templates -c Release -o $feed
dotnet new install "$feed\NwUi.Templates.0.24.0.nupkg"
dotnet new netwasm-ui -o $env:TEMP\MyApp --skipRestore
dotnet restore $env:TEMP\MyApp -s $feed -s https://api.nuget.org/v3/index.json
```

NuGet caches packages by version. Clear `~/.nuget/packages/nwui*` before you test a
rebuilt package with the same version.

### Releasing

1. Update the [CHANGELOG](CHANGELOG.md) and move every `PublicAPI.Unshipped.txt` into
   `PublicAPI.Shipped.txt`; `release.yml` stops if an `Unshipped` file has more than its header.
2. Bump `VersionPrefix` in `Directory.Build.props`, and the versions the templates in
   `templates/NetWasm.UI.Templates/templates` pin: `netwasm-ui/NwUiApp.csproj` and its
   `.config/dotnet-tools.json`, the client, server and shared projects of `netwasm-ui-hosted`, and
   both projects of `netwasm-ui-lib`. `release.yml` stops when `nwui.devserver` or the main package
   of a project doesn't match. It doesn't check the hosted template's other pins, so check those
   yourself: `NwUi.ServerFunctions`, `NwUi.Data`, `NwUi.ServerFunctions.AspNetCore` and
   `NwUi.ServerFunctions.Server`.
3. Push a tag `v<version>` (for example `v0.1.0`). `.github/workflows/release.yml` builds, tests,
   publishes the packages to NuGet and the extension to the VS Code Marketplace, and creates a
   GitHub release.
4. Once the packages are on nuget.org, set `PackageValidationBaselineVersion` in
   `src/NetWasm.UI.Primitives/NetWasm.UI.Primitives.csproj` to the released version.

Publishing needs, once: a Trusted Publishing policy on nuget.org (owner `matengo`, repository
`NetWasm.UI`, workflow file `release.yml`), the repository variable `NUGET_USER` (your nuget.org
profile name) and the secret `VSCE_PAT` for the Marketplace. Without them the step is skipped.

### Benchmarks

See [docs/benchmarks.md](docs/benchmarks.md). Run them before and after changes to the
reactive core, the renderer or `dom.mjs`. For the C# side, `benchmarks/WasmBench` under Wasmtime
gives figures that repeat within about 1 %. For changes to server rendering (`NetWasm.UI.Server`,
`NetWasm.UI.AspNetCore`, resources and transfer state), run `benchmarks/SsrBench` on the base and
the head on the same machine and put the `compare` output in the pull request, see
[Comparing a change](docs/benchmarks.md#comparing-a-change).

### The website

`site/` is the project website, [netui.dev](https://netui.dev/): the guides in `docs/`, the
changelog, live examples and benchmarks, generated to static HTML with NetWasm.UI's
`ServerRenderer`. Build and serve it with `pwsh site/build.ps1 -Serve`; see
[`site/README.md`](site/README.md). Each guide is the Markdown file in `docs/`, listed in the
order and groups of `site/Site.Generator/SiteMap.cs`; a new guide must be added to both
`docs/README.md` and `SiteMap.cs`, or the build fails. Each live example is a `.nwui` file in
`site/Site.App/Demos`, published as `source/<name>.nwui.txt` so the page can show its own
source; what needs `[JSImport]` is in `site/Site.Client/Demos`. The benchmark table in `site/Site.App/Pages/BenchmarksPage.nwui` is copied from
`docs/benchmarks.md`; update both together.

### Docs for AI assistants

[docs/ai-assistants.md](docs/ai-assistants.md) describes these files for users. They repeat the
same rules, so keep them in sync:

- `skills/netwasm-ui/SKILL.md`: update it when a public API, the `.nwui` syntax or a rule changes.
- `templates/NetWasm.UI.Templates/templates/*/AGENTS.md`: one per template, with the rules and the
  template's commands. `dotnet new` replaces `NwUiApp` and `NetWasmLib` in them;
  keep the API name `NetWasmApp` (as in `NetWasmApp.CreateBuilder()`) distinct from them.
- `context7.json`: the folders Context7 indexes, and rules it returns with every answer.
- `llms.txt`: its links are written by hand. Add a new guide here as well as in `docs/README.md`.
  `llms-full.txt` follows `docs/README.md` by itself.

### Writing docs

The guides are read by people trying NetWasm.UI for the first time. Keep them direct:

- Start a page or section with what the reader gets, then the shortest code that does it. Options,
  details and edge cases come after the example, not before.
- One task per section, with a heading that names the task ("Add a page", not "Pages").
- Show `Program.cs` code with the builder (`NetWasmApp.CreateBuilder()`, `builder.Services`,
  `builder.AddRouting()`, `app.Mount<App>()`), like ASP.NET Core and Blazor, not with
  the older `BrowserApp.Start`. Web Workers register on the builder too
  (`builder.Services.AddWorker<T>()`).
- Hosting variants (client only, ASP.NET Core, wasi:http, an existing server) live in
  [docs/setup.md](docs/setup.md); link there instead of repeating them.
- Code in the docs must compile against the current API. Prefer code copied from a template or a
  sample that CI builds.
- Short sentences, plain words, no marketing. Explain a term the first time it appears, or link
  to the page that does.

## Code guidelines

- NetWasm has no reflection. Do not use `System.Linq` in the libraries; write plain loops.
  `async` works, but its first use costs about 15–20 KB Brotli, so keep it out of the core
  unless a feature needs it.
- Watch the Wasm size: avoid interpolated strings with non-string holes, `IFormattable`, new
  generic instantiations in the core and multicast delegates. Avoid culture-aware or
  case-insensitive string APIs (`ToLowerInvariant`, `StringComparison.OrdinalIgnoreCase`,
  `char.IsWhiteSpace`/`IsLetter`, even `IndexOf(string, StringComparison)`): they pull in Unicode
  tables (~100 KB raw). Use ASCII loops instead (see `Template.Scan`). See
  [Keeping the Wasm small](docs/deployment.md#keeping-the-wasm-small). The CI size table shows
  the effect of a change.
- Inside a `catch` block, do not branch before the exception is used (for example
  `catch (Exception ex) { if (x) throw; Report(ex); }`). In Release, Roslyn keeps `ex` on the
  IL stack and the NetWasm compiler fails with `NW1002: evaluation stack is not empty at control
  transfer`. Pick the path before the `try` instead (see `Effect.Run`).
- Update the docs in `docs/` and the [CHANGELOG](CHANGELOG.md) with user-visible changes, and the
  [docs for AI assistants](#docs-for-ai-assistants) when the API or the rules change.

## The dev server

`tools/DevServer` is packed as the .NET tool `NwUi.DevServer` (command `nwui-dev`). In
this repository, run it with `dotnet run --project tools/DevServer -- <app>`. It is a Kestrel
server that publishes the app, serves it with Brotli/gzip and the
right MIME types, falls back to `index.html` for extension-less paths, watches sources and
reloads the browser.

### Live reload, not hot reload

NetWasm is closed-world AOT: there is no runtime to patch, so .NET Hot Reload (Edit & Continue)
cannot apply. The dev server instead watches sources, re-runs `dotnet publish` and pushes a
reload over a WebSocket. Build errors are shown as an overlay in the page. Saves that do not
change file content (editor touches, formatters) are ignored via content hashing.

State survives the reload. In `Debug`, `DevStateGenerator` emits a `[ModuleInitializer]`
that calls `DevReload.Install()`. If the page has the reload client (`globalThis.__nwuiDev`), it
sets the static `DevState.Tracker` delegate, which every `Signal<T>` constructor invokes; the
tracker numbers signals in creation order and restores saved `int`/`bool`/`string` values whose
initial value still matches. Before reloading, `reload-client.js` asks each app for its
serialized signals and saves them, plus form fields, focus and scroll, in `sessionStorage`.
Release builds never assign the delegate, so the tracker code is trimmed. NetWasm does not remove
dead branches, so dev-only code must be unreachable rather than behind an `if`.

Responses other than the page use `Cache-Control: no-cache` (not `no-store`), so unchanged files are
revalidated with 304s and the browser can keep its compiled Wasm. The page uses `no-store`, because
the reload client is injected into it.

### Rebuild time

The browser layout (`browser/*.mjs`, `netwasm.page.mjs`, `deployment.json`) is only produced by
the SDK's publish target, so the dev server runs `dotnet publish` (a plain `build` is not faster).
Since NetWasm 0.11, a `Debug` build with `O0` keeps each method's compiled code and recompiles
only the methods that changed; that is the dev server default. In watch mode it also keeps the
MSBuild nodes and the compiler server warm.

Counter sample, one-line `.cs` change, NetWasm.Sdk 0.11.1:

| Configuration | `dotnet publish` after edit | Save → reloaded page |
|---|---:|---:|
| `Debug`, `O0` (dev default, warm build servers) | ~2.5–3.5 s | ~3.5–4 s |
| `Release`, `O1` (dev default before 0.11) | ~7 s | ~8 s |
| `Release`, `Oz` (production) | ~12 s | – |

Of the ~3 s, the NetWasm compile itself is ~0.9 s; the rest is MSBuild evaluation, project
references, linking and bindings. The `Debug`/`O0` Wasm is about 3× larger than `Oz`, which does
not matter on localhost.

## Roadmap ideas

See the [roadmap](ROADMAP.md) for priorities and open ideas. For a change that spans packages
or changes how apps are written, discuss the problem in an issue and link the relevant
[design](designs/README.md). Keep implementation progress in the issue and the reasons for
the decisions in the design. Update the user guides when the feature lands, not when it is
proposed.
