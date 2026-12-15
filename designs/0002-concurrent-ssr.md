# 0002: Concurrent server rendering

**Status: Implemented in #194 and #196** ([Concurrent renders](../docs/ssr.md#concurrent-renders)) | [Fullstack Preview](https://github.com/matengo/NetWasm.UI/issues/191)

## Let a fast request finish while a slow one waits

Today [ServerRenderer](../src/NetWasm.UI.Server/ServerRenderer.cs) holds one process-wide
permit even while a page waits for data. A second request can time out waiting and get a
client-only shell. Removing the gate alone would let one request read another's router,
signals or transfer state. Increasing the thread count or changing the .NET version does
not fix that.

Run different renders concurrently but execute UI work **within one render** serially.
Make this two changes: isolate state with the public gate still in place, then enable
bounded concurrency in the [ASP.NET Core adapter](../src/NetWasm.UI.AspNetCore/NetWasmUIWebApplicationExtensions.cs).

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<CartStore>();
builder.Services.AddNetWasmUI();

var app = builder.Build();
app.MapNetWasmUI<AppRoot>();
app.Run();
```

Create a root only after admission. Bridge `http.RequestServices` with
`Services.AddServiceProvider` rather than creating or disposing another request scope.
Keep the root-factory overload, its per-request configuration and explicitly supplied
services working without a mandatory registration. The no-root overload still serves files
and prerendered pages; it does not start rendering on the server.

## 1. Isolate state before changing admission

Give each .NET render a new internal `RenderState`. Group fields by subsystem and initialize
them once. Do not save and restore lists of static fields around continuations: one missed
field or an exception during restoration can leak a previous user's state. Do not pool the
state until reset cost and ownership are understood.

| Owner | Examples |
|---|---|
| Render | Mounted roots, renderer host, batch writer, listeners, row tables, generations, counters, buffer free lists |
| Render | Scheduler queues and flush callbacks, tracking, pending computations, lifecycle, timers, diagnostics and error handlers |
| Render | Router, outlets, generated DOM IDs, fallback slots, pending loads, idle notification and incoming/outgoing transfer state |
| UI environment | `DismissLayer` stack, version signal and Escape flags together: per render on the server, shared across roots in a browser document |
| Process | Immutable metadata and keys, thread-safe template identity allocation and the synchronized parsed-template cache |

Audit objects behind `static readonly` too. Add a test-only inventory of mutable shared state
so a new field forces a classification. Keep standalone reactivity and `TestRenderer` usable
outside SSR. Starting or ending a render must not reset them.

Select the isolated runtime in the appropriate .NET core build explicitly. Shared components
and Primitives may target .NET Standard, so `!NETWASM` in a component is not a host test.
Keep direct field access on the browser and WASI paths: no context lookup per signal or
batch there. Leave WASI serial per instance.

### Templates and application state

Share a [template](../src/NetWasm.UI/Template.cs) description, not its last host. Make
`nextId` safe under concurrent construction on .NET. Replace the single `definedIn` marker
there with a set of IDs defined by each renderer. Install listeners once per host and
freeze metadata at first clone so `Listen` cannot race with cloning. Retain the lock on
`HtmlDomHost.Parsed` until profiling justifies changing it. Template identity is not an HTML
ID: compare `UseId` and form associations with an isolated render of the same page.

Move user state from static signals to a [store](0003-application-builder.md) owned by the
client app or scoped to the request. On .NET, bind a signal to a small ownership token when
created in SSR, or atomically on first SSR use if created earlier in request configuration.
Reject another render's read or write before reading the value, comparing it or calling an
updater, including `Peek`, `Update` and `Touch`. Explain how to use a scoped store in the
error. Do not retain the render itself. This check cannot isolate arbitrary mutable objects.
Compile the token field and its checks only into NwUi's `net10.0` build. The
`net10.0-netwasm` build used by browsers and WASI keeps today's `Signal<T>` layout: no extra
field per signal and no check per read. Live heap size drives allocation cost in Wasm.

## 2. Schedule one render at a time per context

Extend [SerialContext](../src/NetWasm.UI.Server/SerialContext.cs), not the thread pool. Bind
one thread-local reference to its state around the initial synchronous `body()` and each
synchronous `Drain()` pass. Restore both the previous reference and synchronization context
in `finally` **before** waiting. A continuation may resume on another thread.

An ID flowing with `ExecutionContext` can diagnose an escaped call. It must not authorize
parallel UI access from `Task.Run`. Allow ordinary asynchronous I/O, but reject UI work
outside the owner's context rather than using another render or the standalone runtime.

- Track each load by owner and generation. Drain work started by continuations, including
  children created when a parent finishes. A replaced load cannot publish or decrement
  another load's count.
- On completion, failure, timeout or cancellation, close recording, cancel pending loads,
  unmount only this render's roots and always release its permit. Report cleanup errors
  without hiding the original failure.
- Close the context explicitly. Late completions cannot reopen UI work or accumulate in a
  queue with no reader. Observe faults and allow required cleanup to finish. Cancellation
  does not stop arbitrary I/O: test a service that ignores it and do not let work outlive
  the services it uses. If this cannot be guaranteed for a path, keep that path serial
  and resolve its ownership before enabling concurrency.

## Admission and outcomes

Use one `ConcurrencyLimiter` per ASP.NET Core app, shared by SSR mappings and disposed with
the host. Validate `PermitLimit` (positive), `QueueLimit` (non-negative, FIFO) and
`QueueTimeout`. Choose finite defaults from the [baseline workloads](0001-fullstack-architecture.md#what-to-measure-before-changing-the-runtime)
and document how to cap concurrency for a limited database pool. Zero queue length means
no waiting. A permit limit of one is a migration option, not isolation for shared user data.

| Outcome | Response |
|---|---|
| Full queue or queue timeout | `Rendered=false`: untouched client shell, no root, service call, marker or user data |
| Resource timeout after admission | `Rendered=true, TimedOut=true`: partial HTML, completed results and loading states |
| Success | Complete HTML and eligible results for this render only |
| Request aborted | Cancel queued or active work; do not try to write another response |
| Application error or access denied | Preserve error handling; never report successful client fallback |

Use the isolated internal path for ASP.NET Core without a second global gate. Keep direct
`ServerRenderer.RenderAsync` calls serialized initially. Preserve the separate
[queue and resource timeouts](../docs/ssr.md#any-other-server-serverrenderer). Count active,
queued, completed, partial, rejected, aborted and failed renders and queue duration separately
from API calls. Do not tag metrics with user data or unbounded route values.

## Acceptance

Hold A on an injected asynchronous barrier. B must complete **full SSR** before releasing A.
Use the same route, template and data key but different users. Check both HTML and transfer
state, IDs, callbacks and cleanup against serial references. Avoid sleeps and global test
loaders. Repeat with reversed completion order, nested loads, reused threads, two hosts,
queue saturation, cancellation, late completion and cleanup failure. Verify recovery and
compare completed renders, latency, allocations and Counter bytes with the baseline. Keep
the [existing SSR and WASI tests](../tests/NetWasm.UI.E2E/SsrTests.cs) passing.
