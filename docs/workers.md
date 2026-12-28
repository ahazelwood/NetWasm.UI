# Web Workers

`NwUi.Workers` (preview) runs C# in Web Workers, so heavy computation (search indexes, solvers,
parsing, image work) does not freeze the page. You write an interface, implement it in a worker
project and inject it in the app. A source generator writes the message passing on both sides.

## Run C# in a worker

**1. The contract**, in a shared contracts project:

```csharp
[WorkerContract(Worker = "MyApp.Worker")]
public interface ISolver
{
    Task<int> SolveAsync(int size, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
}
```

**2. The implementation**, in the worker project `MyApp.Worker`:

```csharp
[WorkerService]
public sealed class Solver : ISolver
{
    public async Task<int> SolveAsync(int size, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        for (var i = 0; i < size; i++)
        {
            // ... work ...
            progress?.Report(i * 100 / size);
            await Worker.YieldAsync(cancellationToken); // lets a cancel through
        }

        return size;
    }
}
```

**3. The registration**, in the app's `Program.cs`:

```csharp
using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;
using NetWasm.UI.Workers;

public static partial class Program
{
    [JSExport("start")]
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddWorker<ISolver>();
        var app = builder.Build();
        app.Mount<SolverPage>("#app");
    }
}
```

The worker is an app singleton: `app.Stop()` disposes it, which terminates the worker. For
everything else about `Program.cs`, see [Set up an app](setup.md#the-client).

**4. The call**, in a component. Inject the interface and await it like any async service:

```csharp
public sealed class SolverPage : Component
{
    private readonly Signal<int> percent = new(0);
    private readonly Signal<string> result = new("");

    protected override Node Build()
    {
        var solver = Inject<ISolver>();

        async Task SolveAsync()
        {
            var answer = await solver.SolveAsync(1000, Worker.Progress<int>(p => percent.Value = p));
            result.Value = answer.ToString();
        }

        return Div(
            Button(OnClick(() => _ = SolveAsync()), "Solve"),
            P(Text(() => percent.Value.ToString() + "%")),
            P(Text(() => result.Value)));
    }
}
```

In a `.nwui` template, use `@inject ISolver Solver` instead (see [Services](services.md)).

### Samples

- [`samples/Workers`](../samples/Workers) is the app, with its worker in
  [`samples/Workers.Primes`](../samples/Workers.Primes) and the interfaces in
  [`samples/Workers.Contracts`](../samples/Workers.Contracts).
- [`samples/Tsp`](../samples/Tsp) is a larger example: a route optimizer (traveling salesman, up
  to 10,000 points) where a pool of workers streams shorter tours as an `IAsyncEnumerable` and the
  page stays responsive. It runs at [netui.dev/tsp/](https://netui.dev/tsp/).

## Projects

You need three projects. Add the package to each with `dotnet add package NwUi.Workers`; it brings
the source generator and the JavaScript modules.

| Project | Target | Contains | References |
|---|---|---|---|
| Contracts (`Library`) | `netstandard2.1` (or `net10.0-netwasm`) | `[WorkerContract]` interfaces and the types they send | `NwUi.Workers` |
| Worker (`JsModule`, `<NetWasmJavaScriptHosts>worker</NetWasmJavaScriptHosts>`) | `net10.0-netwasm` | `[WorkerService]` classes | Contracts, `NwUi.Workers` |
| App | `net10.0-netwasm` | Components; `AddWorker<T>()` | Contracts, `NwUi.Workers`, the worker with `NetWasmWorker="true"` |

The app references the worker project like this. It publishes the worker into
`browser/workers/MyApp.Worker/`:

```xml
<ProjectReference Include="..\MyApp.Worker\MyApp.Worker.csproj" NetWasmWorker="true" />
```

- The worker name in `[WorkerContract(Worker = "...")]` is the worker project's assembly name. You
  can also pass it when registering: `AddWorker<ISolver>(worker: "MyApp.Worker")`.
- One worker project can implement several contracts.
- The `netstandard2.1` part of `NwUi.Workers` holds only the attributes and `WorkerException`. So a
  .NET Standard contracts project can also be used by a server, or by ordinary unit tests with a
  fake implementation of the interface. A `JsonSerializerContext` there needs
  `<PackageReference Include="System.Text.Json" Version="10.0.16" />` (`net10.0-netwasm` has it in
  the box).
- The package registers its JavaScript modules in the app and the worker. Set
  `NetWasmUIAddWorkerModules` to `false` to register them yourself.

## Choose one worker or a pool

```csharp
builder.Services
    .AddWorker<IPrimeWorker>()            // one worker that keeps its state
    .AddWorkerPool<IPrimeMath>(size: 4);  // four workers for parallel, stateless calls
```

| | `AddWorker<T>()` | `AddWorkerPool<T>(size)` |
|---|---|---|
| Workers | One, started on the first call | Up to `size` (default `Worker.DefaultPoolSize`: `navigator.hardwareConcurrency - 1`), started on demand |
| State | Kept between calls (an index, a loaded model) | Do not rely on it: each call goes to any idle worker |
| Calls | Run concurrently in the one worker | One per worker at a time; the rest wait in order |
| Use for | Stateful services | Splitting work in parallel with `Task.WhenAll` |

To split work over a pool, start all calls, then await them together:

```csharp
var math = Inject<IPrimeMath>();
var parts = new Task<int>[4];
for (var i = 0; i < parts.Length; i++)
{
    parts[i] = math.CountRangeAsync(i * 1_000_000, (i + 1) * 1_000_000);
}

var counts = await Task.WhenAll(parts);
```

The service is disposed with its scope, and that terminates its workers.

## Write a contract

A contract is an interface marked `[WorkerContract]`. Its methods return `Task`, `Task<T>`,
`ValueTask`, `ValueTask<T>` or `IAsyncEnumerable<T>`, and can take:

- `bool`, `int`, `float`, `double`, `string`, and `byte[]`, `int[]`, `float[]`, `double[]`, passed
  directly;
- the other integer types, `char`, enums, `T?`, arrays, `List<T>`, `IList<T>` and `IReadOnlyList<T>`,
  and classes, records and structs made of these; see [Send your own types](#send-your-own-types);
- any other type as JSON, with a `JsonContext`;
- one `CancellationToken`;
- one `IProgress<T>`.

Overloads, generic methods, `ref`, `out` and `params` are not supported. The generator reports
`NWUI101` for an invalid contract, `NWUI102` when no worker name is given and `NWUI103` for a
`[WorkerService]` class that implements no contract.

### Send your own types

```csharp
public sealed record Route(int[] Order, double Length);

[WorkerContract(Worker = "MyApp.Worker")]
public interface IRoutes
{
    Task<Route> FindAsync(Route start);
}
```

There is nothing to add to the types. The generator writes code that sends their public properties as
bytes, without names and without System.Text.Json, so neither the app nor the worker downloads a
serializer. The receiver gets a copy:

- A property needs a public getter, and a public setter or `init`, or a constructor parameter of its
  name and type. Computed properties, fields and properties with `[JsonIgnore]` are not sent.
- A value is sent as the type the contract declares: the properties a derived class adds are not sent.
- A type that contains itself, a dictionary, `decimal`, `DateTime`, `Guid`, a tuple, an interface or
  another framework type is error `NWUI101`.
- The app and the worker must be from the same build. When a browser has an older file of one of them,
  the call fails with a `WorkerException` if the contract's types have changed.

For the types this doesn't support, name a `JsonSerializerContext` that lists all the contract's types
with `[JsonSerializable]`: `[WorkerContract(Worker = "MyApp.Worker", JsonContext = typeof(MyJson))]`.
The contract then sends them as JSON, and the serializer is part of both downloads.

## Cancel a call

Cancelling your token cancels the token the worker method received. The worker sees it the next
time it calls `await Worker.YieldAsync(cancellationToken)`. That call also lets the worker's event
loop run about every 8 ms; without it, the cancel message cannot arrive. The worker keeps running
and keeps its state.

`await Task.Yield()` is not a replacement: it does not check the token, and returns to the event
loop only once queued work has run for about 30 ms.

For code that cannot check a token, register with `terminateOnCancel: true`. A cancel then
terminates the worker. Its state is lost, and the next call starts a new one.

## Report progress

Pass `Worker.Progress<T>(Action<T>)` as the `IProgress<T>`. It calls your action as each report
arrives, so the action can set signals directly:

```csharp
var report = Worker.Progress<int>(p => progress.Value = p);
```

Don't use `System.Progress<T>`: it posts through a `SynchronizationContext` instead.

## Stream results

A method that returns `IAsyncEnumerable<T>` streams items as the worker yields them. Read them
with `await foreach`:

```csharp
var n = 0;
await foreach (var p in primes.PrimesAsync(1000))
{
    if (++n == 10) break;
}
```

The stream has back pressure: the worker pauses when the app has not read the items it already
sent. Leaving an `await foreach` early cancels the worker's enumeration.

## Handle errors

An exception in the worker reaches the app as a `WorkerException` with the worker's message. An
`OperationCanceledException` stays an `OperationCanceledException`.

## Deploy workers

Each worker is its own Wasm module in `browser/workers/<name>/`, loaded the first time it is
called. Publish and host the app as usual. The Content Security Policy in
[Security](security.md#content-security-policy) already allows workers: without `worker-src`,
workers fall back to `script-src`.
