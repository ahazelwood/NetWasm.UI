# Benchmarks

## js-framework-benchmark snapshot

In this snapshot of the **keyed CPU results**, NetWasm.UI 0.16.0 and Vue Vapor both scored
**1.11** to two decimal places, the lowest weighted slowdown among the ten implementations
shown. That does not mean they tied on every operation: NetWasm.UI created 1,000 rows in
20.4 ms versus Vue Vapor's 21.4 ms, while selecting a row took 3.1 ms versus 2.5 ms.

The other C# framework, Blazor WebAssembly 11.0.0, scored 4.92 in its default build and 4.95
with AOT compilation. For example, selecting a row took 3.1 ms in
NetWasm.UI versus 82.0 ms in Blazor and 83.1 ms in Blazor AOT.

These operations update the DOM of a table, and the timings include the browser's own style,
layout and paint. That work is the same whichever framework makes the DOM calls, which narrows
the gaps between the fastest implementations. Work that runs in C# alone shows a bigger
difference: in the [repository benchmarks](#results), sorting 100,000 strings took 47.0 ms
versus 113.0 ms for the same code in JavaScript (2.4×), a sieve up to 2 million took 6.2 ms
versus 57.5 ms (9.3×), and the reactive workloads ran 1.2–2.1× faster than Solid's signals.

| Keyed operation | NetWasm.UI 0.16.0 | Vue Vapor 3.6.0-rc.5 | Solid 1.9.3 | Svelte 5.42.1 | Vue 3.5.39 | Dioxus 0.7.2 | Leptos 0.7.0 | React Hooks 19.2.0 | Blazor WASM 11.0.0 | Blazor WASM AOT 11.0.0 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Create 1,000 rows | 20.4 ± 0.2 | 21.4 ± 0.1 | 21.1 ± 0.2 | 21.7 ± 0.1 | 23.7 ± 0.1 | 23.4 ± 0.1 | 24.8 ± 0.1 | 24.6 ± 0.5 | 72.2 ± 1.2 | 58.6 ± 1.4 |
| Replace 1,000 rows | 22.7 ± 0.1 | 22.7 ± 0.2 | 23.1 ± 0.1 | 24.4 ± 0.3 | 26.1 ± 0.2 | 26.9 ± 0.1 | 28.6 ± 0.1 | 28.4 ± 0.3 | 77.9 ± 0.5 | 60.6 ± 0.5 |
| Update every 10th row | 10.3 ± 0.3 | 10.2 ± 0.2 | 10.1 ± 0.2 | 10.6 ± 0.2 | 12.4 ± 0.2 | 11.6 ± 0.3 | 11.3 ± 0.3 | 14.1 ± 0.3 | 94.7 ± 0.4 | 95.1 ± 0.3 |
| Select a row | 3.1 ± 0.2 | 2.5 ± 0.2 | 3.1 ± 0.2 | 4.8 ± 0.2 | 3.6 ± 0.1 | 3.0 ± 0.2 | 3.0 ± 0.1 | 5.5 ± 0.1 | 82.0 ± 1.1 | 83.1 ± 0.9 |
| Swap two rows | 12.3 ± 0.2 | 12.6 ± 0.6 | 12.3 ± 0.6 | 12.8 ± 0.3 | 13.0 ± 0.5 | 14.3 ± 0.3 | 12.2 ± 0.2 | 87.4 ± 0.7 | 94.9 ± 1.7 | 95.2 ± 1.7 |
| Remove one row | 10.0 ± 0.1 | 10.3 ± 0.2 | 10.2 ± 0.1 | 10.4 ± 0.2 | 12.4 ± 0.1 | 10.9 ± 0.1 | 10.2 ± 0.1 | 11.2 ± 0.2 | 34.1 ± 1.6 | 92.1 ± 1.1 |
| Create 10,000 rows | 219.9 ± 0.4 | 222.2 ± 0.4 | 220.8 ± 0.7 | 223.3 ± 0.3 | 241.7 ± 0.7 | 259.3 ± 0.4 | 261.9 ± 0.7 | 341.6 ± 1.3 | 655.2 ± 2.0 | 623.1 ± 2.9 |
| Append 1,000 to 1,000 rows | 24.3 ± 0.2 | 25.2 ± 0.2 | 24.5 ± 0.2 | 24.8 ± 0.1 | 26.5 ± 0.3 | 27.4 ± 0.3 | 28.5 ± 0.2 | 28.0 ± 0.1 | 102.3 ± 1.2 | 98.2 ± 0.1 |
| Clear 1,000 rows | 9.3 ± 0.2 | 9.2 ± 0.2 | 10.9 ± 0.5 | 10.3 ± 0.2 | 12.0 ± 0.3 | 15.2 ± 0.3 | 14.9 ± 0.4 | 16.4 ± 0.2 | 29.5 ± 0.4 | 19.5 ± 0.2 |
| **Weighted slowdown** | **1.11** | **1.11** | **1.14** | **1.18** | **1.29** | **1.30** | **1.31** | **1.56** | **4.92** | **4.95** |

Operation times are medians in milliseconds, shown with 95% confidence intervals. The last row is a ratio,
not a duration: the benchmark divides each time by the fastest time for that operation,
then takes the [weighted geometric mean](https://github.com/krausest/js-framework-benchmark/wiki/Computation-of-the-weighted-geometric-mean).
Lower is better in both cases.

See the [original snapshot](images/js-framework-benchmark-keyed.png) for the per-operation
slowdowns and CPU throttling settings. For current runs and other frameworks, open
[JavaScript Framework Benchmark — Interactive Results](https://krausest.github.io/js-framework-benchmark/current.html).

## Repository benchmarks

`benchmarks/` compares NetWasm.UI with SolidJS, React and Blazor WebAssembly on the same app.
It uses a separate runner and timing method; compare its columns with each other, not with
the snapshot above.

| Folder | What |
|---|---|
| `NetWasmBench` | The js-framework-benchmark "keyed" table app (create/replace/update/select/swap/remove/clear rows) plus DOM-free workloads (`ReactiveBench.cs`, `PlainBench.cs`). |
| `solid` | The same app (based on the official keyed Solid implementation, with `createSelector`) and the same workloads in JS, built with Vite. |
| `react` | The official keyed `react-hooks` implementation (React 19, `memo` rows), built with Vite. |
| `BlazorBench` | The same app in Blazor WebAssembly (.NET 10, row components with `ShouldRender`, `InvariantGlobalization`), published both as default (interpreter) and with `RunAOTCompilation`. It links `Labels.cs` and `PlainBench.cs` from NetWasmBench, so `sort`/`sieve` run the same C#. |
| `Runner` | Publishes and builds all apps, serves them with Kestrel and drives Chromium (or Firefox) with Playwright. |
| `ModelsBench`, `ModelsDriver` | The "models" cases (`Shared/ModelCases.cs`) in a browser: one edit in a keyed list of 1,000 or 10,000 rows, by a signal of a list (a new list per edit, as apps do without `SignalList`), a `SignalList<T>` of plain items, and a `SignalList<T>` of `[Reactive]` items. `ModelsDriver` times each case with Playwright, script alone and with layout, and checks the rows in the DOM. |
| `ScalingBench`, `ScalingDriver` | The "scaling" cases (`Shared/ScalingCases.cs`) in a browser: work the table app doesn't time, at sizes ten apart, so a cost that grows faster than the count shows. Sorting, shuffling, filtering and other changes of many rows, many subscribers of a signal and of an `EventChannel`, long command menus, and memory after rows were created and cleared over and over; and what needs a page: typing in a text area, arrow keys in a menu, navigation between pages and hydration. |
| `SsrBench` | The server-rendering baseline: `ServerRenderer.RenderAsync` and the `MapNetWasmUI` endpoint under load, the deterministic gate and outcome checks CI runs, and the hosted `--ssr` Weather reference and `--fullstack` template checks. See [Server rendering](#server-rendering). |

## Running

```powershell
dotnet run --project benchmarks/Runner -c Release -- --runs 10
# options: --skip-build, --no-o3, --no-aot, --headed
#          --apps netwasm-oz,solid   only these apps (output folders under benchmarks/.out)
#          --cases create,diamond    only cases/workloads whose name contains one of these
#          --gc NetWasm,Compact      also run the Oz app built with each of these NetWasm collectors
#          --browser firefox         measure in Firefox instead of Chromium
#          --channel chrome          measure in an installed Chrome (or msedge) instead of Playwright's Chromium
```

js-framework-benchmark measures in Chrome, so Chromium is the default. On Windows ARM64,
Playwright only ships an x64 Chromium, which runs emulated, so the runner uses an installed Chrome
there (`--channel chrome`, the native ARM64 build), or Edge when Chrome is missing. Pass
`--channel chromium` to force Playwright's own Chromium. Firefox gives a second
opinion: it runs the same cases with its own collector and layout engine, and the runner turns off
its 1 ms rounding of `performance.now()`. A page cannot force a collection in Firefox, so its runs
start without the GC that each Chromium run is given. Playwright installs Firefox with
`pwsh benchmarks/Runner/bin/Release/net10.0/playwright.ps1 install firefox`.

Blazor AOT needs the `wasm-tools` workload (`dotnet workload install wasm-tools`) and takes a few
minutes to build; skip it with `--no-aot`.

### The C# side alone, under Wasmtime

Browser timings move by a few percent from run to run, which hides a change that saves 1 ms per
10,000 rows. `benchmarks/WasmBench` is the same `BenchApp.nwui` as a console program for
[Wasmtime](https://wasmtime.dev): it renders into a host that only counts the bytes of each batch,
so no browser, DOM or JavaScript takes part, and it starts every run right after a collection. Its
times repeat within about 1 %, and the bytes allocated and the batch size are exact.

```powershell
dotnet publish benchmarks/WasmBench -c Release -p:NetWasmOptimization=Oz
wasmtime run benchmarks/WasmBench/bin/Release/net10.0-netwasm/publish/WasmBench.wasm       # all cases
wasmtime run benchmarks/WasmBench/bin/Release/net10.0-netwasm/publish/WasmBench.wasm create 50  # filter, runs
wasmtime run benchmarks/WasmBench/bin/Release/net10.0-netwasm/publish/WasmBench.wasm reactive "" 25  # DOM-free workloads
```

It runs the cases of the browser runner from the same starting state. Each line is the case, the
median and the fastest time in microseconds, the time of the first run, and per run the bytes
allocated, the collections and the bytes of render batch. Use it for changes to the reactive core,
the renderer and the template compiler; changes to `dom.mjs` still need the browser.

`models` runs the cases of `benchmarks/Shared/ModelCases.cs` against a 1,000- and a 10,000-row list
(`models "" 25`, or a filter such as `models "insert middle"`). A line ends with `WRONG` when the
list's length after the edit isn't what the edit should leave; the unit tests (`ModelCasesTests`)
and `ModelsDriver` check the rows themselves. In a browser:

```powershell
dotnet publish benchmarks/ModelsBench -c Release -p:NetWasmOptimization=Oz
dotnet run --project benchmarks/ModelsDriver -c Release -- benchmarks/ModelsBench/bin/Release/net10.0-netwasm/publish 15 chromium
```

`scaling` runs the cases of `benchmarks/Shared/ScalingCases.cs` (`scaling "" 9`, or a filter such as
`scaling "list:"`), each at 1,000 and 10,000, and menus of 100, 1,000 and 4,000 items: when the count is ten times
larger, compare the time and the bytes with ten times the smaller line. A line ends with `WRONG` when the case
left its data wrong, and the unit tests (`ScalingCasesTests`) check the rows and menu items on the page after every case. The `memory` lines give the
bytes held before and after 20 rounds of creating and clearing the rows, which should be about the same. In a
browser, with typing, arrow keys, navigation and hydration as well (a filter goes last and works the same):

```powershell
dotnet publish benchmarks/ScalingBench -c Release -p:NetWasmOptimization=Oz
dotnet run --project benchmarks/ScalingDriver -c Release -- benchmarks/ScalingBench/bin/Release/net10.0-netwasm/publish 15 chromium
```

These cases find costs in NetWasm.UI and don't compare it with other frameworks: the other apps don't have them.

`reactive` runs the DOM-free workloads of `ReactiveBench.cs` instead (batch bytes are 0, the
checksum is appended). Two of them time the hottest paths on their own: `cached` reads an
unchanged `Computed` a million times and `writes` writes a signal with one effect 100,000 times.
`cached` is sensitive to whether NetWasm inlines `Computed<T>.Value`: one extra branch in the
getter once made it three times slower (6 ns per read), so keep the getter's fast path to a
single test and move everything else into a method it calls.

## Method

- Every DOM case opens a fresh page, waits until it has made no request for 500 ms, runs the setup
  clicks, forces a GC and then times one `element.click()` until the DOM check passes (row count,
  labels, selected row). The wait and the GC are the ones js-framework-benchmark uses: it loads
  each page with `waitUntil: "networkidle0"` before its warm-up, and forces a last-resort major GC
  before each measured run.
- The setup clicks are the warm-up that
  [js-framework-benchmark](https://github.com/krausest/js-framework-benchmark) gives the same case,
  so every case is measured warmed up. Create 10,000 rows, for example, follows five rounds of
  create 1,000 rows and clear.
- NetWasm.UI and Solid finish inside the click. React and Blazor may render after it, so the
  runner then waits on microtasks/macrotasks until the check passes.
- *+ layout* adds a forced layout (`document.body.offsetHeight`). Paint is not measured.
- DOM-free workloads return checksums that must match across implementations. React and Blazor
  have no signals, so the reactive workloads are "–" for them (React's `sort`/`sieve` would be
  Solid's JS again).
- *Startup* is `window.__ready`, the page's own `performance.now()` once the app has started. The
  runner reads it after the same network-idle wait, so nothing of the runner's runs in the page
  while the app is starting. Polling for `__ready` from the load event on added about 5 ms to
  NetWasm.UI's startup, whose module chain is still running at that point.
- *Download* sums every response of a first visit, compressed with Brotli quality 11.
- The apps take turns run by run, in alternating order (the first app, then the second, ...; then
  the same apps in reverse), for every DOM case, startup and each DOM-free workload. Whatever
  drifts during a run of the runner, the machine warming up or the browser slowing down, then
  falls on every app alike instead of on whichever app is measured last.
- Values are medians in ms of each app's runs without its first and last. Cases under ~10 ms move
  by a few ms between runs.
- Script time is stable within a few percent between runs. Script + layout is not: even on an
  idle machine it moves by 10–30 % between runs, because the browser's layout dominates. In an
  earlier run, two identical builds of the Oz app measured 67.3 and 53.1 ms for append 1,000 rows.
  Compare script times when judging a change to the framework.
- For stable numbers, close other apps, run on mains power with the "Best performance" power
  mode, use `--runs 20`, and run twice to see how much the cases move.

## Results

Windows arm64 laptop on an otherwise idle machine in the "Best performance" power mode, mains
power, Chromium 153 from Playwright 1.63, script + layout, NetWasm.Sdk 0.15.2 (`net10.0-netwasm`)
with NetWasmGC and `NetWasmTypeNames=false`, NetWasm.UI 0.16.0. Each value is
the mean of the medians of two runs with 20 runs per case (`--runs 20 --no-aot`). Blazor AOT was
not re-measured; an earlier run had it at 142.3 ms for create 1,000 rows and 1,400 ms startup.

These runs force the same last-resort GC before the measured click as js-framework-benchmark,
which makes most cases slower for every app than the plain GC of earlier runs (Solid's create
1,000 rows went from 37.7 to 44.9 ms), so compare the columns with each other rather than with
older tables.

| Case                         | NetWasm.UI Oz | NetWasm.UI O3 | SolidJS |  React | Blazor |
|------------------------------|--------------:|--------------:|--------:|-------:|-------:|
| create 1,000 rows            |          42.5 |          41.4 |    43.8 |   62.6 |  200.8 |
| replace 1,000 rows           |          49.5 |          46.8 |    51.6 |   75.7 |  235.4 |
| partial update (every 10th)  |          24.7 |          23.2 |    24.7 |   32.4 |   80.8 |
| select row                   |           1.6 |           1.4 |     1.7 |    7.8 |   57.9 |
| swap rows                    |           5.8 |           5.7 |     6.8 |   49.6 |   57.3 |
| remove row                   |           6.0 |           5.0 |     6.2 |   11.4 |   62.8 |
| create 10,000 rows           |         436.2 |         423.6 |   418.1 |  632.0 | 1418.8 |
| append 1,000 rows            |          55.7 |          55.9 |    52.2 |   75.8 |  223.5 |
| clear 1,000 rows             |           8.3 |           8.4 |     9.7 |   15.9 |   50.6 |
| reactive: deep (100-chain)   |           9.5 |           7.2 |    19.0 |      – |      – |
| reactive: broad (1,000 fan-out) |        29.1 |          18.6 |    35.1 |      – |      – |
| reactive: diamond            |           2.3 |           1.6 |     4.2 |      – |      – |
| reactive: create/dispose 10k |           7.0 |           4.5 |    14.8 |      – |      – |
| sort 100k strings (no UI)    |          47.0 |          45.1 |   113.0 |      – |  285.6 |
| sieve 2M (no UI)             |           6.2 |           6.2 |    57.5 |      – |   34.3 |
| startup (`__ready`)          |          89.4 |          94.2 |    21.7 |   49.4 |  969.1 |
| download, Brotli (KB)        |         122.8 |         140.3 |     6.2 |   58.4 | 2087.3 |

Script time alone (without layout), Oz vs. Solid: create 1,000 rows 10.0 vs 11.6, create 10,000
rows 94.4 vs 90.5, append 14.0 vs 13.4, replace 16.5 vs 18.7, partial update 2.8 vs 3.8.

In short: NetWasm.UI is faster than React on every DOM case, 0.85–1.07× Solid's time on every
DOM case (faster at create 1,000 rows, replace, select, swap, remove and clear, level at partial
update, 1.04× at create 10,000 rows and 1.07× at append), faster than Solid on every reactive and
compute workload, and 3–36× faster than Blazor (interpreter) with a ~17× smaller download and ~11×
faster startup. The two runs agreed within about 0.1× of Solid on every DOM case except select row,
where 0.2 ms of a 1.6 ms case is 12 %.
The pure-compute rows vary between runs because Chromium tiers Wasm and JS up at different
times (Liftoff → TurboFan).

### NetWasmGC vs. Compact

Earlier runs (NetWasm.Sdk 0.13.0, NetWasm.UI 0.9.0) with `--gc NetWasm,Compact` built the Oz
app with each collector the same way. Script time in ms, mean of two runs; NetWasmGC is the
default for the template, samples and benchmark since 0.9.0:

| Case                         | NetWasmGC | Compact |
|------------------------------|----------:|--------:|
| create 1,000 rows            |      12.0 |    11.4 |
| replace 1,000 rows           |      21.4 |    22.8 |
| create 10,000 rows           |     178.2 |   189.6 |
| append 1,000 rows            |      22.4 |    26.9 |
| clear 1,000 rows             |       8.9 |    11.2 |
| reactive: create/dispose 10k |       7.6 |    14.0 |
| sort 100k strings (no UI)    |      44.5 |    71.7 |
| sieve 2M (no UI)             |       6.0 |     7.8 |
| download, Brotli (KB)        |     114.1 |   112.4 |

Allocation-heavy work (sort, reactive create/dispose, clear, large lists) is clearly faster with
NetWasmGC; create and replace 1,000 rows are level. See
[#2](https://github.com/matengo/NetWasm.UI/issues/2) for runs on Linux.

An earlier run on a busy machine had Compact ahead at create 1,000 rows (14.6 vs 17.1 ms); the
quiet runs above show that was noise. The fixes made after earlier runs are listed in the
[CHANGELOG](../CHANGELOG.md).

## Still open

- Large lists and appending still cost a little more than Solid: create 10,000 rows 1.04× and
  append 1,000 rows 1.07× with layout, 1.04× and 1.04× in script time. Create 1,000 rows is faster. The browser's DOM work is the
  same as Solid's; the gap is per-row work in
  C# and in the batch-applying JavaScript (see the profile in
  [#2](https://github.com/matengo/NetWasm.UI/issues/2)). 0.9.0 removed the `params` array in
  `With` and the `Map` lookup in `nwui.dom`. Since then, integer text holes go to the host as
  numbers (`SetTextInt`) and clearing or replacing a list removes its rows with one op
  (`RemoveRange`; clear 1,000 rows 10.1 → 9.1 ms script). 0.13.0 made the rows of an `@foreach`
  share their bindings and event listeners
  ([#13](https://github.com/matengo/NetWasm.UI/issues/13)), and after it one op releases the
  node ids of a cleared list and `nwui.dom` keeps its compiled code across the browser's GC.
- Where the time for create 10,000 rows went before 0.13.0, measured warm in the benchmark app
  (Oz, about 34 ms in total, see [#8](https://github.com/matengo/NetWasm.UI/issues/8)): ~22 ms in the
  JavaScript that applies the batch, almost all of it the browser's own `cloneNode` and
  `insertBefore`, and ~12 ms in Wasm. Of the Wasm part, building the data, the list and the
  clones takes ~5 ms, the class and text bindings ~2 ms and the two click listeners per row ~4 ms
  (0.13.0 replaced those with one listener per template).
  Prototypes of the remaining ideas each saved 1 ms or less, below the run-to-run noise, so they
  were not merged: handlers that take data instead of a closure (0.2 ms), an array instead of a
  dictionary for the handler table (1 ms), and generated per-template walkers (the hole walk is
  ~3 ms in total and a walker saves at most 1 ms). Removing 10,000 laid-out rows takes the
  browser ~33 ms on its own, so clearing a large list is now at that floor.
- `O3` is faster than `Oz` on some reactive work but not on most DOM cases, and grows the total
  Brotli download by ~14 % (123 → 140 KB). `Oz` stays the default.
- Startup includes downloading and compiling the Wasm (~470 KB raw download in total vs. 17 KB of
  JS for Solid). On a local server the download and compile take only a few ms. Most of the time
  goes to the serial module chain before the Wasm request, which
  [startup preloading](deployment.md#startup-preloading) removes on a real network.

## Server rendering

`benchmarks/SsrBench` is the baseline for the fullstack work in
[#191](https://github.com/matengo/NetWasm.UI/issues/191): it tells whether a change completes more
server renders without slowing down standalone Wasm clients. The first baseline below measured the
serial renderer before [concurrent SSR](ssr.md#concurrent-renders) (#196); the second measures the
concurrent endpoint. The designs it compares against are in
[designs/0001](../designs/0001-fullstack-architecture.md#what-to-measure-before-changing-the-runtime)
and [designs/0002](../designs/0002-concurrent-ssr.md).

### What it renders

Two modes are measured separately: `direct` calls `ServerRenderer.RenderAsync` in process, and
`http` sends GETs to a real `MapNetWasmUI` endpoint (Kestrel on loopback, in its own process; the
load generator runs in another process on the same machine). Six pages:

| Page | What it does |
|---|---|
| `sync` | A synchronous page, no loads. |
| `list` | A template-heavy `.nwui` table: an `@foreach` of 1,000 rows of the user's data, a class hole and three text holes per row. |
| `form` | 100 cards of a form: text, checkbox, select and text area bound to signals, conditions, links and attributes, without a template in common with `list`. The baselines below were measured before it was added. |
| `io` | One keyed load that genuinely suspends: the render yields and is resumed from another thread. |
| `nested` | A parent load whose completion mounts a child that starts its own load (two round trips). |
| `mixed` | Like `io`, but one request in 8 is slow (100 ms instead of 5 ms). |

Every request has its own user, and the page and transfer state carry that user's data, so a
response with another user's data is caught. Loads are not sleeps and there is no shared static
loader: each load is a barrier owned by its request. In timed runs one clock thread
(`IoClock`, a high-resolution waitable timer on Windows) releases each barrier after its delay; in
`verify` the harness releases them by hand.

Each response is classified by inspecting what came back:

| Outcome | Meaning |
|---|---|
| full | Rendered with all of the request user's data (and transfer state for keyed loads). |
| partial | Rendered, but a load was still pending at `ServerRenderOptions.Timeout` (2 s): loading markup, no data. |
| fallback | The request was never admitted: no turn (direct) or permit (http) within `QueueTimeout` (1 s), or the endpoint's queue was full; the client shell was returned for the browser to render. |
| abort | The request was cancelled (client gone) before it finished. |
| error | The page threw, or the server answered with an error status. |
| foreign | The response contained another request's user. This must never happen; `run` exits 1 if it does. |

### Admission

The two modes admit renders differently:

- `ServerRenderer.RenderAsync` (direct) admits one render per process (`SemaphoreSlim(1, 1)`), held
  while the render awaits its data. `SsrBench verify` and
  `tests/NetWasm.UI.Tests/ServerRenderGateTests.cs` show it deterministically: while A awaits its
  data, B either gets the client shell (fallback, its root never built) or, with a longer queue
  timeout, waits and is admitted only after A's data arrives.
- The `MapNetWasmUI` endpoint (http) renders concurrently behind the app's FIFO limiter
  ([`NetWasmUIOptions`](ssr.md#concurrent-renders)). `verify` checks that B renders in full while A
  awaits its data and that A completes after B. On a second server limited to one permit and a
  queue of one, it checks that B gets the shell when B does not wait and the queue is full, and
  that C waits in the queue and is admitted only after A releases its permit.
  `tests/NetWasm.UI.Tests/AspNetCoreRenderTests.cs` covers the limiter, cancellation and
  request-scoped services.

`verify` also produces partial, abort and error results on both modes and checks that each one
releases its turn or permit. It also checks that 32 users, 8 at a time, never see each other's
data. CI runs `verify` after the unit tests; it takes a few seconds and has no timing assertions.

In the first baseline below, the endpoint was still behind the process-wide gate, and the timed run
shows that gate as throughput. `io` stays at ~179 renders/s (one per 5.5 ms) and `nested` at ~89/s
(one per two loads) at 1, 8 and 64 concurrent requests, while queue time grows linearly with
concurrency. At 64, `mixed` hits the 1 s queue timeout and about a third of the requests fall back
to the client shell. The second baseline shows the concurrent endpoint; `RenderAsync` is unchanged.

### Reproducing

```powershell
dotnet build benchmarks/SsrBench -c Release
$bench = "benchmarks/SsrBench/bin/Release/net10.0/SsrBench.exe"
& $bench verify                                  # the deterministic checks CI runs
& $bench run --repeats 3 --out ssr.json          # the timed matrix below (~12 min)
& $bench report ssr.json                         # its Markdown tables again
& $bench compare base.json head.json             # see Comparing a change
& $bench weather --loads 5 --out weather.json    # the hosted --ssr Weather reference
& $bench weather --variant fullstack --checks 1  # the --fullstack --ssr template's end-to-end checks (CI)
& $bench weather --variant fullstack --throughput 1 --out fullstack.json   # and its req/s, allocations
& $bench pool --repeats 5                        # the render-state pool's Rent + Return alone (#209)
```

`run` options: `--modes direct,http`, `--workloads sync,list,form,io,nested,mixed`,
`--concurrency 1,8,64`, `--repeats`, `--warmup` (s), `--duration` (s), `--io` (ms), `--slow` (ms),
`--slow-every`, `--rows`, and the endpoint's `--permits` and `--queue-limit` (default: those of
`NetWasmUIOptions`). Every cell (mode × page × concurrency) runs in a fresh process: warm-up,
then a measured window, then repeated. Closed loop: each of the N concurrent clients sends its next
request when the previous one has answered.

Per cell it reports:

- **Full/s**: full renders per second; the other outcomes are counted, not included.
- **TTFB** (http only): request start to the first byte of the body. The endpoint writes the page
  after rendering it, so TTFB ≈ latency today.
- **Latency p50/p95/p99**: request start to the result (direct) or the whole response (http), every
  outcome.
- **Queue p50/p95/p99**: arrival to admission, for admitted requests (http reads it from the
  response's `Server-Timing`).
- **CPU ms / full** and **Alloc KB / full**: the rendering process's CPU time and allocated bytes
  (`GC.GetTotalAllocatedBytes`) in the window, divided by full renders. They are process-wide, so
  they include Kestrel and the harness, not only the renderer.
- **Peak MB**: the rendering process's peak working set, warm-up included.
- **Idle MB**: the rendering process's live managed heap a moment after the window, once two full
  compacting collections have run (`GC.GetTotalMemory`): what an idle server keeps, such as the
  pooled render states.
- **Spread**: (max − min) / median over the repeated runs, for full/s and latency p95.

The **noise threshold** of a baseline is the largest spread of full/s over all its cells. Results
are stored as JSON (every run of every cell, the environment and the settings).

`pool` options: `--items renderstate,object`, `--designs` (from
`linear8,linear64,linear256,hint64,queue64,stack64,current`; `current` is the shipped
`RenderState.Rent` and `Return`), `--repeats`, `--warmup` (s), `--duration` (s).

### Timing results

Baseline [`baselines/ssr-002fcd4.json`](../benchmarks/SsrBench/baselines/ssr-002fcd4.json),
run on a quiet machine (Release, `run --repeats 3`):
Revision `002fcd4a472d6c919712665cdcb5443beac5ec7d`, 2026-12-15 10:53 UTC. Microsoft Windows 10.0.28000, Arm64, NVIDIA RTX Spark N1X (6144-core GPU, 20-core CPU), 20 logical cores, 64 GB; .NET 10.0.16, SDK 11.0.100, server GC on.
Warm-up 2 s, measured 5 s, 3 runs per cell (median shown), I/O 5 ms (mixed: one in 8 at 100 ms), list 1000 rows; I/O clock high-resolution waitable timer, 0.464 ms late. Noise threshold 22.9 %.

`ServerRenderer.RenderAsync` (in process):

| Page | Conc. | Full/s | Full / partial / fallback / abort / error | TTFB p50 / p95 / p99 ms | Latency p50 / p95 / p99 ms | Queue p50 / p95 / p99 ms | CPU ms / full | Alloc KB / full | Peak MB | Spread full/s, p95 |
|---|---:|---:|---|---|---|---|---:|---:|---:|---|
| sync | 1 | 293003.4 | 1465017 / 0 / 0 / 0 / 0 | – | 0 / 0 / 0.01 | 0 / 0 / 0 | 0.006 | 10.8 | 101 | 6.2 %, 0 % |
| sync | 8 | 245781.4 | 1228907 / 0 / 0 / 0 / 0 | – | 0.02 / 0.05 / 0.13 | 0.02 / 0.04 / 0.11 | 0.012 | 11.3 | 101 | 11.8 %, 37.8 % |
| sync | 64 | 237375.4 | 1186877 / 0 / 0 / 0 / 0 | – | 0.2 / 0.57 / 1.58 | 0.19 / 0.56 / 1.58 | 0.013 | 11.3 | 108 | 11.1 %, 12.9 % |
| list | 1 | 585.6 | 2928 / 0 / 0 / 0 / 0 | – | 1.01 / 4.63 / 11.89 | 0 / 0.01 / 0.01 | 3.554 | 3052.8 | 100 | 15.5 %, 20.8 % |
| list | 8 | 471.8 | 2359 / 0 / 0 / 0 / 0 | – | 15.15 / 33.68 / 40.14 | 13.16 / 30.54 / 37.56 | 4.267 | 3055 | 113 | 3.2 %, 8.9 % |
| list | 64 | 489.8 | 2449 / 0 / 0 / 0 / 0 | – | 130.12 / 157.71 / 163.83 | 128.04 / 154.87 / 161.3 | 3.795 | 3054.8 | 103 | 22.9 %, 27.5 % |
| io | 1 | 178.6 | 893 / 0 / 0 / 0 / 0 | – | 5.52 / 6.24 / 7.85 | 0.01 / 0.02 / 0.04 | 0.46 | 14.1 | 43 | 1.8 %, 3.4 % |
| io | 8 | 179.4 | 897 / 0 / 0 / 0 / 0 | – | 44.39 / 46.57 / 50.34 | 38.83 / 40.92 / 44.62 | 0.383 | 14.5 | 44 | 1.9 %, 3.9 % |
| io | 64 | 179.6 | 898 / 0 / 0 / 0 / 0 | – | 356.62 / 362.72 / 369.09 | 351.07 / 356.84 / 363.39 | 0.452 | 14.5 | 44 | 0.8 %, 3.2 % |
| nested | 1 | 89.4 | 447 / 0 / 0 / 0 / 0 | – | 11.07 / 12.17 / 13.18 | 0.01 / 0.02 / 0.03 | 0.561 | 19.7 | 43 | 0.4 %, 2.7 % |
| nested | 8 | 89.6 | 448 / 0 / 0 / 0 / 0 | – | 89.14 / 93.09 / 95.44 | 78 / 81.63 / 84.04 | 0.523 | 20.1 | 44 | 0.4 %, 0.7 % |
| nested | 64 | 88.6 | 443 / 0 / 0 / 0 / 0 | – | 720.16 / 739.41 / 744.23 | 708.89 / 728.45 / 733.05 | 0.487 | 20.2 | 44 | 1.8 %, 1 % |
| mixed | 1 | 57 | 285 / 0 / 0 / 0 / 0 | – | 5.53 / 100.66 / 101.27 | 0.01 / 0.02 / 0.09 | 0.33 | 14.1 | 43 | 1.4 %, 0.1 % |
| mixed | 8 | 57.2 | 286 / 0 / 0 / 0 / 0 | – | 139.28 / 143.81 / 146.26 | 133.63 / 138.09 / 140.59 | 0.601 | 14.5 | 43 | 0.3 %, 1.2 % |
| mixed | 64 | 42.4 | 212 / 0 / 108 / 0 / 0 | – | 1004.27 / 1015 / 1083.3 | 997.54 / 1004.4 / 1008.41 | 0.673 | 16.1 | 44 | 3.8 %, 0.7 % |

`MapNetWasmUI` endpoint (Kestrel, loopback):

| Page | Conc. | Full/s | Full / partial / fallback / abort / error | TTFB p50 / p95 / p99 ms | Latency p50 / p95 / p99 ms | Queue p50 / p95 / p99 ms | CPU ms / full | Alloc KB / full | Peak MB | Spread full/s, p95 |
|---|---:|---:|---|---|---|---|---:|---:|---:|---|
| sync | 1 | 3111.6 | 15558 / 0 / 0 / 0 / 0 | 0.23 / 0.58 / 1.4 | 0.24 / 0.63 / 1.66 | 0 / 0.01 / 0.02 | 0.335 | 56.1 | 79 | 19.7 %, 24.7 % |
| sync | 8 | 14913.6 | 74568 / 0 / 0 / 0 / 0 | 0.46 / 0.88 / 2.12 | 0.47 / 0.95 / 2.21 | 0 / 0.04 / 0.1 | 0.328 | 56.2 | 100 | 6.4 %, 18.9 % |
| sync | 64 | 15106 | 75530 / 0 / 0 / 0 / 0 | 3.93 / 6.89 / 8.6 | 3.95 / 6.92 / 8.63 | 0 / 0.15 / 1.3 | 0.261 | 56.3 | 105 | 30.5 %, 29.7 % |
| list | 1 | 290.6 | 1453 / 0 / 0 / 0 / 0 | 2.03 / 6.97 / 22.96 | 2.2 / 7.85 / 23.4 | 0.01 / 0.03 / 0.05 | 6.667 | 3193.9 | 133 | 2.8 %, 16.7 % |
| list | 8 | 505.8 | 2529 / 0 / 0 / 0 / 0 | 12.86 / 33.8 / 46.78 | 13.17 / 34.32 / 47.68 | 9.37 / 28.96 / 41.96 | 6.385 | 3205.4 | 184 | 7.4 %, 6.3 % |
| list | 64 | 521 | 2605 / 0 / 0 / 0 / 0 | 111.29 / 232.89 / 261.58 | 111.61 / 233.07 / 261.81 | 108.19 / 227.95 / 257.86 | 6.903 | 3200.9 | 189 | 13 %, 24.9 % |
| io | 1 | 146.8 | 734 / 0 / 0 / 0 / 0 | 6.54 / 8.14 / 9.71 | 6.59 / 8.2 / 10.04 | 0.02 / 0.05 / 0.07 | 2.278 | 67.6 | 69 | 5.4 %, 4.6 % |
| io | 8 | 176.4 | 882 / 0 / 0 / 0 / 0 | 44.94 / 47.77 / 52.8 | 44.98 / 47.82 / 52.83 | 38.19 / 40.96 / 45.37 | 2.294 | 68.1 | 70 | 3.1 %, 4.2 % |
| io | 64 | 176.8 | 884 / 0 / 0 / 0 / 0 | 361.58 / 394.31 / 400.54 | 361.61 / 394.33 / 400.57 | 354.69 / 386.63 / 391.74 | 2.473 | 68 | 86 | 1.4 %, 5.7 % |
| nested | 1 | 79.8 | 399 / 0 / 0 / 0 / 0 | 12.32 / 13.97 / 15.97 | 12.4 / 14.07 / 16.01 | 0.02 / 0.06 / 0.11 | 3.672 | 73.5 | 69 | 3 %, 5.3 % |
| nested | 8 | 89 | 445 / 0 / 0 / 0 / 0 | 89.52 / 93.55 / 96.54 | 89.59 / 93.59 / 96.57 | 76.94 / 80.93 / 83.46 | 3.125 | 74 | 70 | 0.9 %, 1.4 % |
| nested | 64 | 89 | 445 / 0 / 0 / 0 / 0 | 715.65 / 728.08 / 729.67 | 715.7 / 728.23 / 729.74 | 703.25 / 714.84 / 717.06 | 3.209 | 73.9 | 81 | 0.7 %, 0.6 % |
| mixed | 1 | 52.8 | 264 / 0 / 0 / 0 / 0 | 6.8 / 101.83 / 103.7 | 6.85 / 101.88 / 103.79 | 0.02 / 0.04 / 0.09 | 3.831 | 67.8 | 69 | 1.5 %, 0.8 % |
| mixed | 8 | 56.6 | 283 / 0 / 0 / 0 / 0 | 140.03 / 143.42 / 146.14 | 140.06 / 143.51 / 146.17 | 133.04 / 135.8 / 139.71 | 3.158 | 68 | 70 | 2.5 %, 1 % |
| mixed | 64 | 49.2 | 246 / 0 / 75 / 0 / 0 | 1003.71 / 1017.52 / 1094.78 | 1003.76 / 1017.54 / 1094.82 | 994.22 / 1002.2 / 1008.24 | 4.832 | 72.5 | 79 | 15.4 %, 1.8 % |

Baseline [`baselines/ssr-7c34395.json`](../benchmarks/SsrBench/baselines/ssr-7c34395.json), the
concurrent endpoint (#196) on the same machine and settings: revision `7c34395`, 2026-12-15 15:32
UTC. Noise threshold 21.6 %. `RenderAsync` is still serial: its cells stay within noise of the
first baseline (and of `main` before #196 in an interleaved rerun), so only the endpoint is shown.
Against the first baseline, at 64 concurrent requests `io` renders 8,505/s instead of 177 (p95
10 ms instead of 394), `nested` 4,820/s instead of 89, `list` 1,479/s instead of 521 (CPU-bound,
peak memory 535 MB instead of 189) and `mixed` 3,529/s with no fallbacks instead of 49/s with 75.
Throughput is limited by the permits: with 16 and 32 permits `io` ×64 drops by about 66 % and 33 %.

Render states pooled up to the permit limit (#209), against 8 before, back to back on the same
machine (endpoint, 64 permits, `run --modes http --repeats 3`). Allocations are deterministic; the
machine had background load, so full/s and latency were rerun twice more, interleaved, for `sync`
and `list` at 1 and 64: no change above the noise in any of the three pairs, and the head was
ahead at 64 in both reruns.

| Page ×64 | Alloc KB / full, 8 → limit | Gen 1 / gen 2 collections | Idle MB |
|---|---:|---:|---:|
| sync | 59.1 → 59.2 | 1 / 1 → 0 / 0 | 3.2 → 3.3 |
| list | 3,256.6 → 3,209.9 (−1.4 %) | 267 / 83 → 243 / 59 | 9.2 → 13.1 |
| io | 73.6 → 71.8 (−2.4 %) | 27 / 1 → 26 / 1 | 3.2 → 3.4 |
| nested | 79.7 → 78.0 (−2.1 %) | 23 / 0 → 24 / 1 | 3.2 → 3.4 |
| mixed | 72.5 → 71.8 (−0.9 %) | 19 / 1 → 21 / 1 | 3.2 → 3.4 |

At 64 concurrent requests a render now allocates what it does at 1 (`io` 71.7, `list` 3,197.3,
`nested` 77.6 KB with 8). The `sync` page renders without awaiting, so few renders overlap and 8
states were already enough. An idle server keeps the states its busiest moment used, with the
buffers they grew: 3.9 MB after 64 concurrent 1000-row lists, under 1 % of that cell's peak working
set (about 500 MB).

The pool itself, on its own (`SsrBench pool`, the real `RenderState` items, CPU ns per Rent + Return
pair, median of 5 × 2 s, 20 logical cores; every pair allocates the 24 B `RenderToken` a render
gets, and pool 8 at 64 also its misses). Each thread rents and returns back to back, so this is the
worst case of contention; a real render does one pair in 0.26 ms (`sync`) to 8.7 ms (`list`) of CPU.
*x64 parked* runs 8 threads with 56 states held outside a 64-slot pool, so it is nearly drained.

| Design | ×1 | ×8 | ×64 | ×64 parked |
|---|---:|---:|---:|---:|
| Linear scan from slot 0, 8 slots (before #209) | 48 | 1,586 | 6,462 (287 B) | 1,423 |
| Linear scan from slot 0, 64 slots | 48 | 1,087 | 4,068 | 1,129 |
| Linear scan from slot 0, 256 slots | 44 | 1,158 | 4,033 | 1,139 |
| `ConcurrentQueue` + count guard, 64 | 56 | 2,671 | 11,437 | 2,630 |
| Array stack under a lock, 64 | 59 | 1,283 | 2,050 | 1,352 |
| Scan from a processor-picked slot, 64 (a copy) | 60 | 416 | 1,185 | 384 |
| Scan from a processor-picked slot: `RenderState`, 64 | 61 | 126 | 966 | 303 |

Scanning from slot 0, every thread contends for the first slots' cache lines: about 4 µs a pair at
64, 1.5 % of a `sync` render. `RenderState` starts each scan at a slot picked from the current
processor, eight slots (one cache line of references) apart, and wraps around: 3–4× less under
contention (under 0.4 % of a `sync` render at 64), about 15 ns more at 1.

Baseline [`baselines/ssr-60ff338.json`](../benchmarks/SsrBench/baselines/ssr-60ff338.json), the
endpoint with a cached client page (#214), on the same machine and settings: revision `60ff338`,
2026-12-16 10:56 UTC, endpoint cells only (`RenderAsync` did not change). Noise threshold 45.8 %:
the `sync` cells finish in well under a millisecond, so their run-to-run spread is high.
`MapNetWasmUI` reads `index.html` (or `shell.html`) once, keeps it as UTF-8 parts split at the
`<base href>`, the mount element and `</body>`, and writes those and the render straight to the
response; the dev server's reload replaces the cached page. Against `main` before it (`1b25799`,
with #209), run back to back: `sync` ×64 renders 177,470/s instead of 10,542 and allocates 11.3 KB
per page instead of 59.2; `io`, `nested` and `mixed` allocate 74 % to 79 % less (15 to 20 KB
instead of 72 to 78) and use 57 % to 78 % less CPU at ×64; `list` allocates 11 % to 14 % less and
uses 40 % to 66 % less CPU (×64 renders 1,800/s instead of 585; the base run was slow, about 690/s
in the interleaved runs below). Its ×64 peak, 566 MB instead of 463, is within noise; in the
interleaved runs it was 418 MB against 445.

A rendered page is sent chunked; the shell keeps an exact `Content-Length`. An exact length for a
render needs `Encoding.UTF8.GetByteCount` over its HTML and state. Interleaved on `list` (two
rounds of `run --modes http --workloads list --concurrency 1,64 --repeats 3`; full/s is the
median of the six runs, the rest their mean):

| Write | ×1 full/s | ×1 CPU ms | ×64 full/s | ×64 CPU ms | ×64 alloc KB | ×64 peak MB |
|---|---:|---:|---:|---:|---:|---:|
| `main` (`1b25799`) | 214 | 9.09 | 691 | 17.78 | 3,192 | 445 |
| Exact `Content-Length` | 270 | 6.48 | 694 | 15.12 | 2,827 | 475 |
| Chunked | 273 | 6.39 | 754 | 14.92 | 2,831 | 418 |
| Chunked, flush every 16 KB | 259 | 6.18 | 733 | 15.91 | 2,829 | 422 |
| Chunked, flush every 64 KB | 266 | 6.59 | 683 | 15.37 | 2,841 | 420 |

The four are within noise of each other in full/s; chunked was ahead at ×64 with the lowest peak.
Flushing as the page is written does not lower the peak: a 1000-row render's HTML string (about
2.8 MB allocated per page) dominates it, not the response buffered before the one flush.

`MapNetWasmUI` endpoint (Kestrel, loopback; 64 permits, queue 256):

| Page | Conc. | Full/s | Full / partial / fallback / abort / error | TTFB p50 / p95 / p99 ms | Latency p50 / p95 / p99 ms | Queue p50 / p95 / p99 ms | CPU ms / full | Alloc KB / full | Peak MB | Idle MB | Spread full/s, p95 |
|---|---:|---:|---|---|---|---|---:|---:|---:|---:|---|
| sync | 1 | 15199.6 | 75998 / 0 / 0 / 0 / 0 | 0.04 / 0.11 / 0.24 | 0.05 / 0.12 / 0.27 | 0 / 0.01 / 0.01 | 0.083 | 11.3 | 79 | 1.1 | 39.5 %, 59 % |
| sync | 8 | 92435.6 | 462178 / 0 / 0 / 0 / 0 | 0.06 / 0.11 / 0.18 | 0.06 / 0.12 / 0.53 | 0 / 0.01 / 0.01 | 0.062 | 11.3 | 101 | 1.4 | 36.8 %, 60.3 % |
| sync | 64 | 177470 | 887350 / 0 / 0 / 0 / 0 | 0.23 / 1.01 / 1.94 | 0.24 / 1.06 / 2.03 | 0 / 0.01 / 0.04 | 0.047 | 11.3 | 115 | 3.7 | 45.8 %, 62.2 % |
| list | 1 | 371 | 1855 / 0 / 0 / 0 / 0 | 1.41 / 6.49 / 14.81 | 1.57 / 7.05 / 18.84 | 0.01 / 0.02 / 0.05 | 4.893 | 2755.7 | 134 | 1.3 | 10.6 %, 4.3 % |
| list | 8 | 1424.2 | 7121 / 0 / 0 / 0 / 0 | 3.34 / 14.09 / 25.63 | 3.76 / 17.32 / 26.86 | 0.01 / 0.02 / 0.08 | 5.558 | 2839.1 | 218 | 3 | 7.8 %, 11.7 % |
| list | 64 | 1799.6 | 8998 / 0 / 0 / 0 / 0 | 27.45 / 64.2 / 86.17 | 31.51 / 70.23 / 91.81 | 0.01 / 0.04 / 8.6 | 6.876 | 2843 | 566 | 13.4 | 8.3 %, 10.6 % |
| io | 1 | 160.6 | 803 / 0 / 0 / 0 / 0 | 6.05 / 7 / 8.44 | 6.09 / 7.06 / 8.5 | 0.02 / 0.05 / 0.09 | 1.732 | 15.1 | 70 | 1.1 | 4.5 %, 0.7 % |
| io | 8 | 1281.4 | 6407 / 0 / 0 / 0 / 0 | 6.07 / 8.17 / 10.03 | 6.1 / 8.2 / 10.09 | 0.01 / 0.03 / 0.09 | 0.362 | 15 | 72 | 1.4 | 5.3 %, 13.9 % |
| io | 64 | 8918.8 | 44594 / 0 / 0 / 0 / 0 | 6.87 / 9.44 / 12.3 | 6.88 / 9.58 / 12.38 | 0 / 0.02 / 0.05 | 0.13 | 15 | 105 | 3.7 | 7.2 %, 7.5 % |
| nested | 1 | 84.2 | 421 / 0 / 0 / 0 / 0 | 11.62 / 12.8 / 14.1 | 11.66 / 12.87 / 14.14 | 0.02 / 0.06 / 0.11 | 2.906 | 20.4 | 70 | 1.1 | 3.8 %, 8.3 % |
| nested | 8 | 665.2 | 3326 / 0 / 0 / 0 / 0 | 11.82 / 13.74 / 15.45 | 11.84 / 13.77 / 15.57 | 0.01 / 0.04 / 0.1 | 0.606 | 20.3 | 72 | 1.4 | 1.3 %, 5.8 % |
| nested | 64 | 5069.4 | 25347 / 0 / 0 / 0 / 0 | 12.28 / 15.16 / 18.68 | 12.29 / 15.2 / 18.71 | 0 / 0.02 / 0.05 | 0.189 | 20.3 | 112 | 3.6 | 0.5 %, 5.4 % |
| mixed | 1 | 55.4 | 277 / 0 / 0 / 0 / 0 | 6.19 / 101.29 / 102.28 | 6.26 / 101.36 / 102.34 | 0.02 / 0.05 / 0.13 | 2.136 | 15.1 | 70 | 1.1 | 2.2 %, 0.4 % |
| mixed | 8 | 443.8 | 2219 / 0 / 0 / 0 / 0 | 6.06 / 101.07 / 101.73 | 6.1 / 101.1 / 101.82 | 0.01 / 0.04 / 0.07 | 0.817 | 15 | 72 | 1.4 | 0.5 %, 0.1 % |
| mixed | 64 | 3582.6 | 17913 / 0 / 0 / 0 / 0 | 5.87 / 100.82 / 101.44 | 5.89 / 100.84 / 101.49 | 0.01 / 0.02 / 0.05 | 0.255 | 15.1 | 112 | 3.5 | 0.4 %, 0.1 % |

### Client size

Server rendering must not grow the standalone client. The baseline for that is the `Oz` Counter
sample, which CI checks against [`size-budget.json`](../size-budget.json), and the allocation
guards in `tests/NetWasm.UI.Tests/PerformanceGuardTests.cs`. Both are deterministic and run in CI
([performance guards](../CONTRIBUTING.md#performance-guards)); this branch changes no client code.

```powershell
dotnet publish samples/Counter -c Release -p:NetWasmOptimization=Oz
node tools/size-report/size-report.mjs samples/Counter/bin/Release/net10.0-netwasm/publish --name Counter
```

| Counter (`Oz`, revision `002fcd4`) | Raw | gzip -9 | Brotli 11 | Budget raw / Brotli |
|---|---:|---:|---:|---:|
| `Counter.wasm` | 348,925 | 116,107 | 93,988 | 352,256 / 95,232 |
| 9 runtime and page modules, `Counter.mjs`, `Counter.raw-adapter.mjs`, `app.mjs` | 234,566 | 64,794 | 56,845 | |
| **Total** | **583,491** | **180,901** | **150,833** | 589,824 / 152,576 |

The largest module is the NetWasm runtime (`netwasm.runtime.*.mjs`, 183,826 raw / 39,049
Brotli), then `netwasm.page.mjs` (19,551 / 6,686).

| Allocation guard | Bytes |
|---|---:|
| 100 slot fallback regions | 904 |
| Signal write → effect | 40 |
| Effect with cleanup | 128 |
| DOM attribute | 40 |
| Template click | 272 |
| `@bind` text / checkbox | 800 / 864 |
| Keyed row selection click | 3,528 |
| Template row created and removed | 277 |

The guards fail on any increase, so these are today's exact values.

The same Counter with each startup from [design 0003](../designs/0003-application-builder.md)
(#195), replacing `BrowserApp.Start` in `Program.cs`:

| Counter startup (`Oz`) | `Counter.wasm` raw / Brotli | Total raw / Brotli |
|---|---:|---:|
| `BrowserApp.Start(new AppRoot())` (the sample) | 348,958 / 93,973 | 583,668 / 150,868 |
| `NetWasmApp.Run<AppRoot>()` | 335,087 / 90,893 | 569,797 / 147,787 |
| `NetWasmApp.CreateBuilder().Build().Mount<AppRoot>()` | 336,035 / 91,014 | 570,745 / 147,906 |
| `NetWasmApp.CreateBuilder().AddRouting().Build().Mount<AppRoot>()` | 353,846 / 95,195 | 588,556 / 152,090 |

`Run` and the bare builder never reference the history installer. The routed builder adds the
app runtime (start, stop, app scope, singletons) on top of routing.

### Hosted `--ssr` Weather reference

`SsrBench weather` is the manual end-to-end reference: it packs this checkout's packages into a
local feed, runs `dotnet new netwasm-ui-hosted --ssr` from it (own template hive and package
cache), publishes the server in Release, starts it in `Production` and loads `/weather` in headless
Chrome with an empty cache, one warm-up and then `--loads` measured loads, each in a new context.
It records the HTML and its transfer state, every request with its raw, Brotli and transferred
bytes, and when the Refresh button first works: from `DOMContentLoaded` on, it clicks until the
button turns disabled or `/api/weatherforecast` is requested. It exits 1 unless every load
renders the five server-rendered rows, hydrates, makes no API request before the first
interaction and ends interactive. On Windows ARM64 it uses the installed Chrome (or Edge) like the
`Runner`; `--channel chromium` forces Playwright's emulated x64 Chromium.

Baseline [`baselines/weather-5415ee5.json`](../benchmarks/SsrBench/baselines/weather-5415ee5.json),
revision `5415ee5`, Chrome 159 (headless), same machine as above, 5 loads (median, range).
The server uses response compression and Chrome negotiated zstd, so "Transferred" is zstd plus
headers; "Brotli 11" is the same file compressed by the harness, for comparison with the Counter.
| Client file | Raw | Brotli 11 |
|---|---:|---:|
| browser/WeatherRef.Client.wasm | 1851267 | 433477 |
| browser/netwasm.runtime.DqTgN-QX.mjs | 176868 | 36859 |
| browser/netwasm.page.mjs | 34958 | 7869 |
| browser/WeatherRef.Client.raw-adapter.mjs | 46557 | 7816 |
| browser/netwasm.runtime.filesystem.Sa93wYYc.mjs | 26051 | 7281 |
| site.css | 19227 | 4184 |
| browser/netwasm.runtime.http.C9CMEiiV.mjs | 9074 | 2890 |
| browser/netwasm.runtime.C_zQd_o6.mjs | 7180 | 2336 |
| browser/netwasm.runtime.page.B1ZktpGW.mjs | 6616 | 2284 |
| browser/deployment.json | 8726 | 1410 |
| browser/WeatherRef.Client.wasm.type-symbols | 6648 | 1170 |
| browser/netwasm.runtime.CeS-oneZ.mjs | 2065 | 1017 |
| browser/interop.json | 7766 | 867 |
| browser/WeatherRef.Client.mjs | 1816 | 715 |
| browser/netwasm.runtime.lqDkKBc_.mjs | 1662 | 697 |
| browser/netwasm.runtime.DOOVqDDl.mjs | 1579 | 680 |
| index.html | 2089 | 449 |
| browser/WeatherRef.Client.d.mts | 1280 | 438 |
| browser/netwasm.runtime.BtsZq8ua.mjs | 883 | 387 |
| browser/netwasm.runtime.DFloXpyi.mjs | 406 | 246 |
| browser/runtime-layout.json | 402 | 213 |
| favicon.svg | 175 | 139 |
| app.css | 224 | 134 |
| app.mjs | 164 | 119 |
| **.wasm** | 1851267 | 433477 |
| **.wasm + .mjs + .js** | 2167146 | 504673 |

| Request (first measured load) | Status | Encoding | Raw | Brotli 11 | Transferred |
|---|---:|---|---:|---:|---:|
| /app.css | 200 | zstd | 224 | 134 | 475 |
| /app.mjs | 200 | zstd | 164 | 119 | 448 |
| /browser/WeatherRef.Client.mjs | 200 | zstd | 1816 | 715 | 1180 |
| /browser/WeatherRef.Client.raw-adapter.mjs | 200 | zstd | 46557 | 7816 | 9951 |
| /browser/WeatherRef.Client.wasm | 200 | zstd | 1851267 | 433477 | 557336 |
| /browser/WeatherRef.Client.wasm.type-symbols | 200 | – | 6648 | 1170 | 241 |
| /browser/WeatherRef.Client.wasm.type-symbols | 200 | – | 6648 | 1170 | 6901 |
| /browser/deployment.json | 200 | zstd | 8726 | 1410 | 2172 |
| /browser/interop.json | 200 | zstd | 7766 | 867 | 1438 |
| /browser/netwasm.page.mjs | 200 | zstd | 34958 | 7869 | 9727 |
| /browser/netwasm.runtime.BtsZq8ua.mjs | 200 | zstd | 883 | 387 | 788 |
| /browser/netwasm.runtime.C_zQd_o6.mjs | 200 | zstd | 7180 | 2336 | 3046 |
| /browser/netwasm.runtime.CeS-oneZ.mjs | 200 | zstd | 2065 | 1017 | 1521 |
| /browser/netwasm.runtime.DFloXpyi.mjs | 200 | zstd | 406 | 246 | 598 |
| /browser/netwasm.runtime.DOOVqDDl.mjs | 200 | zstd | 1579 | 680 | 1113 |
| /browser/netwasm.runtime.DqTgN-QX.mjs | 200 | zstd | 176868 | 36859 | 45486 |
| /browser/netwasm.runtime.filesystem.Sa93wYYc.mjs | 200 | zstd | 26051 | 7281 | 8786 |
| /browser/netwasm.runtime.http.C9CMEiiV.mjs | 200 | zstd | 9074 | 2890 | 3668 |
| /browser/netwasm.runtime.lqDkKBc_.mjs | 200 | zstd | 1662 | 697 | 1103 |
| /browser/netwasm.runtime.page.B1ZktpGW.mjs | 200 | zstd | 6616 | 2284 | 2977 |
| /browser/runtime-layout.json | 200 | zstd | 402 | 213 | 579 |
| /favicon.svg | 200 | – | 175 | 139 | 416 |
| /site.css | 200 | zstd | 19227 | 4184 | 5643 |
| /weather | 200 | zstd | 8316 | 2325 | 3154 |
| /api/weatherforecast | 200 | zstd | 432 | 137 | 349 |

| Per load | Value |
|---|---|
| Requests until the first interaction | 24 |
| HTML raw / Brotli bytes | 8298 (8272–8316) / 2330 (2320–2346) |
| Transfer state bytes (inside the HTML) | 515 (502–524) |
| Total raw / Brotli / transferred bytes | 2225260 (2225234–2225278) / 516290 (516280–516306) / 668754 (668747–668759) |
| API fetches before the first interaction | 0 |
| TTFB ms | 3.1 (2.5–8) |
| First contentful paint ms | 72 (68–80) |
| DOMContentLoaded / load ms | 35.6 (32.7–63.1) / 36.7 (33.9–63.3) |
| Hydrated (app.start returned) ms | 120.9 (110–122.8) |
| First working Refresh click ms | 120.9 (110.3–123.1) |

The Weather client was much larger than the Counter because it pulled in `HttpClient` and
`System.Text.Json` (since then it uses `fetch`; see [Fetch transport](#fetch-transport)). The first interaction needs 24 requests (the API call the click makes comes
after them); no data is fetched before it, because the forecasts come with the page as transfer
state.

One finding, recorded here and not fixed by this baseline: although the template sets
`NetWasmTypeNames=false`, the client still fetches `WeatherRef.Client.wasm.type-symbols` twice
(a 241-byte and a 6,901-byte response), because the generated `WeatherRef.Client.mjs` lists it
among its preload paths. With NetWasm.Sdk 0.18.0 it is fetched once (6,120 bytes, with
`ExceptionTypeNamesOnly`), and the first interaction needs 22 requests.

#### Server Functions variant

`SsrBench weather --variant functions` applies the [Server Functions migration](server-functions.md#migrating-a-hand-written-api)
to the generated template before it publishes (it fails if the template text it edits has
changed): `IServerContract` and `[Query]` on `IWeatherApi`, `AddServerService` and
`MapServerFunctions()` on the server, `AddServerClient<IWeatherApi>()` in the client. The URL, the
JSON and the transferred state stay the same, and the same checks apply. It also fails if a client
file contains ASP.NET Core code. `--publish-only 1` stops after these checks of the published
output, without starting the server; CI runs it that way.

Measured at the same revision from the same feed, 5 loads each (`--variant manual` is the default):

| Per load | Hand-written | Server Functions | Difference |
|---|---:|---:|---:|
| .wasm raw / Brotli 11 | 1,856,466 / 434,963 | 1,879,456 / 440,115 | +22,990 / +5,152 |
| .wasm + .mjs + .js Brotli 11 | 506,226 | 511,375 | +5,149 |
| Total raw / Brotli 11 | 2,231,272 / 517,935 | 2,254,736 / 523,101 | +23,464 / +5,166 |
| API fetches before the first interaction | 0 | 0 | |
| First working Refresh click ms (median) | 113.6 | 117.4 | within noise |

The difference is the shared transport (status and error mapping, the contract check, the JSON
error reader); each further operation adds only its generated proxy method.

The sizes after commands, object arguments and invalidation were added (`--publish-only 1`, same
feed for all three): hand-written 1,904,042 / 437,360, Server Functions 1,939,753 / 446,296
(+35,711 / +8,936) and with `UseMessagePack()` 1,934,364 / 444,246 (+30,322 / +6,886). The Weather
app uses none of the new features; they cost it about 3,000 bytes raw. See
[Cost](server-functions.md#cost).

With retries, idempotency keys and client filters (on by default): Server Functions 1,949,564 /
448,408 (+9,811 / +2,112 against the revision above) and with `UseMessagePack()` 1,937,945 /
445,738 (+3,581 / +1,492). Without the retry filter (every operation `Retries = 0`), Server
Functions is 1,943,339 / 446,808. The hand-written client is unchanged.

#### Shared queries variant

`SsrBench weather --variant queries` applies the Server Functions migration, then reads the
forecast as a [shared query](data.md): it adds `NwUi.Data` to the shared project,
`builder.AddQueries()` to the client and `forecasts = Api.GetForecastQuery();` (a `Query<…>`
instead of a keyed `Resource<…>`) to `WeatherPage.nwui`. The server needs no change.

Measured at the same revision from the same feed, 5 loads each (medians):

| Per load | Server Functions + keyed `Resource` | Server Functions + query | Difference |
|---|---:|---:|---:|
| .wasm raw / Brotli 11 | 1,879,514 / 440,174 | 1,818,057 / 428,863 | −61,457 / −11,311 |
| .wasm + .mjs + .js Brotli 11 | 511,429 | 500,100 | −11,329 |
| Total raw / Brotli 11 | 2,254,782 / 523,181 | 2,193,469 / 511,923 | −61,313 / −11,258 |
| HTML raw (of which transferred state) | 8,288 (510) | 8,338 (560) | +50 (+50) |
| API fetches before the first interaction | 0 | 0 | |
| First working Refresh click ms | 112.5 | 107.3 | within noise |

The client is smaller because the page no longer references the template's own `ApiJson`
serialize and deserialize helpers: the query uses the operation's generated codec. Kept alive
next to the query, they bring the `.wasm` to 1,899,153 / 444,913 (+4,739 Brotli against the
keyed resource), which is what `NwUi.Data` itself costs in this app; 1,313 bytes of that is the
default diagnostic writer (`Console.Error`). The state is 50 bytes larger: the entry's key is
`$:` plus the length-prefixed operation ID, and the value starts with the operation's signature,
so a client built from other code loads again instead of misreading it. The hand-written
(`--variant manual`) client at this revision is 1,856,524 / 434,928, unchanged from the table
above, and the `Oz` Counter grows by 10 bytes raw / 29 Brotli (the core hooks
for data libraries).

At the revision that added commands, the query variant publishes 1,601,157 / 376,367, against
1,939,753 / 446,296 for the keyed resource. With retries and client filters it is 1,605,759 /
377,744 (+4,602 / +1,377), against 1,949,564 / 448,408. Since the generated codecs replaced the JSON context,
the page's `ApiJson` calls were the last use of System.Text.Json's serializer in the client, so the
query variant drops it.

Allocations on the query hot paths, in Wasm (`WasmBench queries`; each line is a case, bytes
allocated per operation and nanoseconds per operation):

```powershell
dotnet publish benchmarks/WasmBench -c Release -p:NetWasmOptimization=Oz
wasmtime run benchmarks/WasmBench/bin/Release/net10.0-netwasm/publish/WasmBench.wasm queries
```

| Operation | Bytes | ns |
|---|---:|---:|
| `key.With(term)` (the key string) | 72 | 50 |
| Reading `Value` of a loaded query | 0 | 10 |
| A reader joining and leaving an entry another reader keeps | 248 | 600 |
| The same with its key and request built | 320 | 750 |
| `Resource.Create(fetch)` and `Dispose()`, for comparison | 480 | 740 |

#### Realtime events

`SsrBench weather --variant realtime` applies the Server Functions migration, then adds
[realtime events](realtime.md): one event type, `ForecastUpdated(int Day)`, in the shared
project; `builder.Services.AddRealtime()` in the client; `AddRealtime(o => o.AllowAnonymous())`
and `MapRealtime()` on the server; and in `WeatherPage.nwui` a subscription that refetches the
forecast: `Updates.Subscribe(_ => forecasts.Refetch())`.

Measured from the same feed (`--publish-only 1`):

| | Server Functions | + realtime | Difference |
|---|---:|---:|---:|
| .wasm raw / Brotli 11 | 1,945,267 / 447,962 | 1,959,363 / 451,140 | +14,096 / +3,178 |
| .wasm + .mjs + .js raw / Brotli 11 | 2,268,010 / 521,254 | 2,282,931 / 524,858 | +14,921 / +3,604 |

The client, its SSE transport, the envelope and one event type cost about 14 KB raw and 3 KB
Brotli. The `EventSource` module adds 825 bytes raw / 359 Brotli of JavaScript.

A further event type costs this much. The rows add one thing each to the realtime variant above, in
order; Brotli differences of a few hundred bytes are noise at this size.

| Second event type | .wasm raw | Brotli 11 |
|---|---:|---:|
| The record `ForecastNote(int Day)`, unused by realtime | +581 | +396 |
| Marked `IRealtimeEvent`: registered, its codec and channel, no subscriber | +794 | +62 |
| Injected and subscribed in a component | +1,418 | −161 |
| **Total for a subscribed type** | **+2,793** | **+297** |

For comparison, without realtime: a local `EventChannel<T>` that a component creates and
publishes costs 101 bytes, subscribing to it with a lambda 1,052, a second lambda 148, and
registering and injecting it as a service 1,182.

Before this revision a registered type cost about 7,000 bytes and a subscribed one 14,404. Three
changes brought them down:

- `EventChannel<T>` is a thin typed facade over a non-generic `EventChannel` that holds the
  handlers and the publish loop. NetWasm compiles generic code once per type argument, also for
  reference types, so only `Subscribe`, `Publish` and the handler cast are compiled per type
  (subscribing and a lambda: 5,121 → 1,060).
- The browser app's event codecs are non-generic (`JsonEventCodec`/`MessagePackEventCodec`):
  the framing and errors are shared, and a type adds its reader (and its writer only if the app
  publishes). Registration is one instance per type, and the realtime client dispatches without
  generics.
- `Services` stores entries as objects and looks them up by `Type`; only a thin cast is
  compiled per service type. That saves about 1.3 KB for every service type any app injects:
  the `functions` variant is 4,297 bytes smaller (1,949,564 → 1,945,267) and `queries` 6,148
  (1,612,386 → 1,606,238). Other variants only shrink too.

The `functions` and `queries` variants don't reference `NwUi.Realtime`; their only change is
the smaller `Services`.

#### Push invalidation

`SsrBench weather --variant push` applies the queries variant, then adds
[push invalidation](data.md#push-invalidation-from-the-server): a command
`[Invalidates(nameof(GetForecastAsync))] Task RefreshForecastAsync()` in the contract,
`NwUi.ServerFunctions.Realtime` in the shared and client projects (`.AspNetCore` on the server),
`builder.Services.AddRealtime()` and `builder.AddServerInvalidation()` in the client, and
`AddRealtime(o => o.AllowAnonymous())`, `AddServerInvalidation()` and `MapRealtime()` on the
server. The page is unchanged: its `GetForecastQuery()` loads again when the server pushes.
`--variant push-hold` also holds that query (`HoldRemoteChanges()`) and shows a notice when it
changed.

Measured from the same feed (`--publish-only 1`), raw .wasm bytes; Brotli 11 from one compressor,
so compare Brotli only within a row:

| | .wasm raw | Brotli 11 |
|---|---:|---:|
| `queries` | 1,606,238 | 378,635 |
| `queries` + realtime + one event that calls `Refetch()` (by hand) | 1,623,675 | 382,384 |
| `push` | 1,636,082 | 385,289 |
| `push-hold` | 1,638,036 | 385,898 |

- **Push vs. writing it by hand** (one realtime event type whose subscriber refetches): +12,407
  raw / +2,905 Brotli. That buys every `[Invalidates]` command broadcasting by itself, coalescing,
  echo suppression, reconnect handling and the key helpers.
- **Push vs. the queries app without realtime**: +29,844 raw / +6,654 Brotli, of which realtime
  itself (the client, its transport and channel) is most of the rest.
- **Hold for one reader**: +1,954 raw / +609 Brotli. Readers that don't hold pay nothing:
  the held value lives in `HeldQuery<T>`, not in `Query<T>` or the cache entry.
- **Apps that don't reference the package pay nothing**: `functions`, `queries`,
  `queries-cache` and `realtime` are byte-identical to before (1,945,267, 1,606,238, 1,610,964
  and 1,959,363 bytes raw). The generator emits the invalidation code only when the app
  references `NwUi.ServerFunctions.Realtime`.

#### Fetch transport

The client sends server function calls with NetWasm.Browser's `IFetchClient` (the browser's `fetch`)
instead of `HttpClient`, and the template's hand-written `WeatherApi` (`--variant manual`) does the
same, so no variant has `HttpClient` in its Wasm (no `System.Net.Http` string is left in any `.wasm`).
Before: the push revision above; after: this revision, each from its own feed (`--publish-only 1`).
Brotli 11 from one compressor:

| Variant | Before .wasm raw / Brotli | After .wasm raw / Brotli | Difference | .wasm + .mjs + .js Brotli |
|---|---:|---:|---:|---:|
| `manual` | 1,902,696 / 436,957 | 999,363 / 241,180 | −903,333 / −195,777 | 510,311 → 309,719 (−200,592, −39 %) |
| `functions` | 1,945,267 / 448,052 | 1,055,393 / 254,398 | −889,874 / −193,654 | 521,401 → 322,979 (−198,422, −38 %) |
| `queries` | 1,606,238 / 378,657 | 714,362 / 184,123 | −891,876 / −194,534 | 452,004 → 252,710 (−199,294, −44 %) |
| `queries-cache` | 1,610,964 / 379,641 | 719,313 / 184,774 | −891,651 / −194,867 | 453,000 → 253,360 (−199,640, −44 %) |
| `functions-stream` | 2,013,197 / 460,755 | 1,125,142 / 269,705 | −888,055 / −191,050 | 534,089 → 338,286 (−195,803, −37 %) |
| `realtime` | 1,959,363 / 451,208 | 1,068,998 / 257,484 | −890,365 / −193,724 | 524,929 → 326,380 (−198,549, −38 %) |
| `push` | 1,636,082 / 384,967 | 743,347 / 190,569 | −892,735 / −194,398 | 458,671 → 259,466 (−199,205, −43 %) |
| `push-hold` | 1,638,036 / 385,950 | 745,334 / 191,295 | −892,702 / −194,655 | 459,669 → 260,195 (−199,474, −43 %) |
| `fullstack` | 1,605,761 / 378,326 | 713,886 / 183,838 | −891,875 / −194,488 | 451,724 → 252,463 (−199,261, −44 %) |

- About 890 KB raw and 194 KB Brotli of Wasm go in every variant: `HttpClient`, its handler
  pipeline, header parsing and the wasi:http client under it. The rest is JavaScript: the
  `netwasm.runtime.http` module (9,171 raw) is no longer loaded, and the raw adapter is 25 KB smaller.
- The differences between variants (streaming, realtime, push, hold) are unchanged, so the earlier
  sections still give what each feature costs.
- An app that registers `UseServerHttpClient(http)` or uses `HttpClient` itself pays the old size again.

#### Fullstack template

`SsrBench weather --variant fullstack` publishes `dotnet new netwasm-ui-hosted --fullstack --ssr` as
generated: Server Functions, a shared query and a `WeatherStore` that reads `weather.json`
asynchronously once, caches it and returns fresh copies. `--checks 1` (run in CI with Playwright's Chromium) starts the
published server and fails unless all of these pass, at `/` and again under
`--PathBase /weather-app`:

- **Direct SSR:** `GET /weather` has the five rows and their transfer state, from exactly one read
  of the store.
- **No JavaScript:** with scripts disabled, the forecast is visible.
- **Hydration:** with the Wasm delayed, the server's root, rows and button are the same DOM nodes
  after the app starts, and Refresh works on them.
- **Requests:** no API call while hydrating, one `GET /api/weatherforecast` (under the base path)
  on Refresh, one document request.
- **Client visit:** navigating from `/` to the weather page makes one API `GET` and no document
  request; **History:** back and forward make no document request (forward loads again: an
  inactive query is not cached).

and, at `/`, three server behaviours with the template's default admission limits:

- **Concurrent users:** 128 requests at once each render in full, each with its own read.
- **Partial render:** with a 4 s read, the 2 s render timeout sends the page in its loading state,
  and the browser loads the forecast with one `GET`.
- **Queue fallback:** while 64 slow renders hold every permit, the next request waits the 1 s
  queue timeout and gets the shell, which the browser renders with one `GET`.

The check build adds one hook to the generated `WeatherStore`, a delay from an environment
variable, for the last two; everything else is the template. Separately,
`tests/NetWasm.UI.E2E` checks that what the user typed, focused, checked and selected before the
app started survives hydration and reaches the app's bindings.

`--throughput 1` (any variant) also runs closed-loop `GET /weather` against the published server
for `--duration` seconds at each `--concurrency`, and reads the server process's allocated bytes
per request through a startup hook. Measured on the same machine, Chrome 159 (headless), from the
same feed, 5 loads each (medians); throughput is noisy on this machine:

| Per load | Hand-written `--ssr` | `--fullstack` | Difference |
|---|---:|---:|---:|
| .wasm raw / Brotli 11 | 1,856,203 / 435,502 | 1,817,124 / 428,849 | −39,079 / −6,653 |
| .wasm + .mjs + .js raw / Brotli 11 | 2,172,228 / 506,766 | 2,133,231 / 500,129 | −38,997 / −6,637 |
| Requests until the first interaction | 24 | 24 | |
| HTML raw / Brotli 11 (of which transferred state) | 8,298 / 2,334 (515) | 8,503 / 2,462 (552) | +205 / +128 (+37) |
| API fetches before the first interaction | 0 | 0 | |
| TTFB ms | 3.1 | 4.4 | |
| First contentful paint ms | 68 | 68 | |
| Hydrated / first working Refresh click ms | 117.6 / 117.9 | 111 / 111.9 | within noise |
| `GET /weather` req/s at 1 / 8 / 64 concurrent | 1,743 / 13,725 / 13,602 | 1,604 / 13,565 / 13,426 | −8% / −1% / −1% |
| Latency p50 / p95 at 64 ms | 4.42 / 7.21 | 4.52 / 7.02 | |
| Server bytes allocated per request | ~144–145 KB | ~150–151 KB | +~6 KB |

The last three rows come from a later run of both variants, back to back, after the template's
`WeatherStore` started caching `weather.json`. Before that it opened, read and deserialized the
file on every render: 1,103 / 9,681 / 10,954 req/s and ~155 KB per request against 1,789 /
12,130 / 12,981 and ~141 KB for hand-written in the same session. The remaining ~6 KB is the
Server Functions and query plumbing plus the store's per-call copies. The allocations count the
whole request (ASP.NET Core, response compression and the render), so they are not comparable
with the `RenderAsync`-only numbers above. The template has no hand-written HTTP client, JSON
helpers or endpoint: the client's `WeatherApi.cs` (15 lines) is gone and the shared one is 17 lines
instead of 33, for a `WeatherStore` that reads and caches a 7-line `weather.json`.

### Comparing a change

Timing comparisons are noisy, so they stay off shared CI runners; CI only runs `verify` and the
deterministic size and allocation guards. A pull request that may change server-rendering
performance (`NetWasm.UI.Server`, `NetWasm.UI.AspNetCore`, resources, transfer state, the render
path in core) measures base and head on the same quiet machine, one after the other, with the same
settings:

```powershell
git worktree add ../nwui-base origin/main
dotnet build ../nwui-base/benchmarks/SsrBench -c Release
../nwui-base/benchmarks/SsrBench/bin/Release/net10.0/SsrBench.exe run --repeats 3 --out base.json
dotnet build benchmarks/SsrBench -c Release
benchmarks/SsrBench/bin/Release/net10.0/SsrBench.exe run --repeats 3 --out head.json
benchmarks/SsrBench/bin/Release/net10.0/SsrBench.exe compare base.json head.json
```

`compare` prints the change of full/s, latency p95/p99, queue p95, CPU and allocations per full
render and peak memory for every cell. A change counts only when it is larger than the noise:
the larger of the two baselines' noise thresholds and the cell's own run-to-run spread. Better
changes are bold, worse ones italic. It warns when the two runs come from different machines,
runtimes or settings, and prints both endpoints' admission limits when they differ. Paste its output into the pull request. When a change alters an outcome on
purpose (as #196 did, letting B render while A awaits data instead of falling back), update
`verify` and the gate tests in the same pull request; the timed `mixed` and `nested` cells then
show the effect.

A change to the client (core, generator, `NetWasm.UI.Browser`) also reports the Counter size and
guard numbers above, and a change to hosting or the templates reruns `SsrBench weather`. When a
change is merged that moves the baseline, add a new `baselines/ssr-<revision>.json` (or
`weather-<revision>.json`) and update the tables here.
