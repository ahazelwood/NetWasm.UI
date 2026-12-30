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
- the other integer types, `char`, `decimal`, dates and times, `Guid`, enums, `T?`, arrays, lists,
  dictionaries, and classes, records and structs made of these; see
  [Send your own types](#send-your-own-types);
- any other type as JSON; see [Send other types as JSON](#send-other-types-as-json);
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
serializer. The same types work as parameters, results, `IProgress<T>` values and stream items. The
receiver gets a copy.

| Type | Sent without a `JsonContext` |
|---|---|
| `bool`, `char`, integers from `sbyte` to `ulong`, `float`, `double`, `string` | Yes |
| `decimal`, `Guid`, `TimeSpan`, `DateOnly`, `TimeOnly` | Yes; `netstandard2.1` has no `DateOnly` and `TimeOnly`, so their contracts project targets `net10.0-netwasm` |
| `DateTime`, `DateTimeOffset` | Yes, with the `Kind` or the offset; the clock time is never converted |
| Enums | Yes, as their number |
| `T?` of a value type sent this way | Yes |
| One-dimensional arrays, `List<T>`, `IList<T>`, `IReadOnlyList<T>` | Yes; an interface arrives as a `List<T>` |
| `Dictionary<TKey, TValue>`, `IDictionary<TKey, TValue>`, `IReadOnlyDictionary<TKey, TValue>` | Yes; an interface arrives as a `Dictionary`, and a custom comparer is not sent |
| Your classes, records and structs, also generic or nested ones | Yes, their public properties |
| A type that contains itself, such as a tree node | No |
| Tuples, other collections, multi-dimensional arrays, other framework types | No |
| Your own collections, and classes derived from a framework type, such as `class Tags : List<string>` | No |
| Interfaces and abstract classes | No |

A type that can't be sent is error `NWUI101`, which names the type and the reason. For your own types:

- A property needs a public getter, and a public setter or `init`, or a constructor parameter of its
  name (in any case) and type. Computed properties, fields and properties with `[JsonIgnore]` are not
  sent. A member that only `[JsonInclude]` or a `[JsonConstructor]` lets JSON set is error `NWUI101`.
- The type needs a public constructor without parameters, or exactly one whose parameters are all
  such properties, as a record has.
- `null` stays `null`, for strings, arrays, lists, dictionaries and objects.
- A value is sent as the type the contract declares: the properties a derived class adds are not sent.
- An object that is referenced twice arrives as two objects.

### Send other types as JSON

For types the table excludes, name a `JsonSerializerContext` that lists the contract's types:

```csharp
public sealed record Folder(string Name, List<Folder> Children);

[WorkerContract(Worker = "MyApp.Worker", JsonContext = typeof(FolderJson))]
public interface IFolders
{
    Task<Folder> SortAsync(Folder root);
}

[JsonSerializable(typeof(Folder))]
public sealed partial class FolderJson : JsonSerializerContext;
```

The contract then sends every type that isn't passed directly as JSON, and System.Text.Json's
serializer is part of the app and of the worker. A `JsonContext` counts for its own contract only:
a worker whose contracts don't name one stays without the serializer.

### Move a contract from JSON to bytes

A contract with a `JsonContext` keeps working as it is. If the table has all its types, removing the
`JsonContext` makes both downloads smaller, when nothing else in them uses the serializer: the two
[samples](#samples) are less than half their former size.

1. Remove `JsonContext` from `[WorkerContract]`, and the context class.
2. Remove the contracts project's `System.Text.Json` package reference if nothing else needs it.
3. Build. An `NWUI101` names each type that still needs JSON.

`[JsonIgnore]` keeps its meaning. With a `Condition` other than `Always`, the property is sent. Other
JSON attributes, such as `[JsonPropertyName]` and `[JsonConverter]`, and the context's options no longer
have an effect. Keep the `JsonContext` for a type with `[JsonDerivedType]`: as bytes, a derived object
arrives as the type the contract declares, without a diagnostic.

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

A `WorkerException` with the message "A value between the app and a worker can't be read: they may be
from different builds" means that the app and the worker don't have the same version of the contract's
types. Usually a browser or a proxy kept an old file of one of them; see [Deploy workers](#deploy-workers).
An `await foreach` throws it after the items that could be read. For a progress value, the call throws it
once the worker has stopped. In both cases the worker's token is cancelled.

## Deploy workers

Each worker is its own Wasm module in `browser/workers/<name>/`, loaded the first time it is
called. Publish and host the app as usual. The Content Security Policy in
[Security](security.md#content-security-policy) already allows workers: without `worker-src`,
workers fall back to `script-src`.

Deploy the app and its workers from the same build. With [versioned files](deployment.md#versioned-files), workers
are in the version's folder, so an app never gets a worker of another build. Without them, the file names don't change between
builds, so have browsers revalidate the workers' files as well as the app's; see [Caching](deployment.md#caching).
