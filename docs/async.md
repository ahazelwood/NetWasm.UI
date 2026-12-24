# Async data and Suspense

Load data with `async` code and show it as it arrives. `Resource<T>` turns a task into reactive
state, and `Suspense` shows a placeholder until the data is there. `samples/Fetch` is the complete
example.

NetWasm compiles `async`/`await` and `Task`. Calls to the browser's `fetch` go through
NetWasm.Browser's `IFetchClient` or through `HttpClient`.

## Load data with Resource

Create the resource in `OnInit` and read it in the markup:

```razor
<ul>
    @foreach (var user in users.Value ?? []) {
        <li>@user.Name</li>
    }
</ul>

@inject Api Api

@code {
    private Resource<User[]> users = null!;

    partial void OnInit() => users = Resource.Create(Api.GetUsersAsync);
}
```

`Resource.Create(ct => …)` starts the load once, when the component is built. Every member of the
resource is a tracked read, so the list updates when the load finishes.

| Member | Meaning |
|---|---|
| `State` | `Unresolved`, `Pending`, `Ready`, `Refreshing` or `Errored` |
| `Value` | The loaded value. When the load failed, it throws a `ResourceException` with the same message and the original error as `InnerException`, so the error reaches the nearest `ErrorBoundary`. |
| `Latest` | The last successful value. It never throws, and it keeps the old value while a reload runs. |
| `Loading` | True while a load runs |
| `Error` | The exception from the last load, or `null` |
| `Refetch()` | Loads again |
| `Mutate(value)` | Sets the value locally (an optimistic update) and cancels a running load |

To show loading and error states inline, read `Loading`, `Error` and `Latest`:

```razor
<p>@(details.Loading ? "Loading…" : details.Error is { } e ? "Failed: " + e.Message : details.Latest?.Bio)</p>
```

## Load again when a value changes

Pass a source function first. The resource loads again whenever the source changes, and loads
nothing while it is `null`:

```csharp
partial void OnInit() =>
    details = Resource.Create(() => selected.Value == 0 ? (int?)null : selected.Value,
                              (id, ct) => Api.GetDetailsAsync(id, ct));
```

## Cancel loads

Pass the `CancellationToken` on to the request. The resource cancels it:

- when the component is removed. The resource belongs to the scope it is created in, usually
  `OnInit` or `Build`;
- when the source changes during a load. The result of that load is ignored.

## Show a placeholder with Suspense

`Suspense` shows its fallback until every resource created inside it has finished its first load.
Then it inserts the content in one step:

```razor
<ErrorBoundary>
    <div>
    <Suspense>
        <UserList />
        <template slot="Fallback"><p>Loading users…</p></template>
    </Suspense>
    </div>
    <template slot="Fallback" context="error">
        <p>Could not load: @error.Message <button @onclick="() => error.Reset()">Retry</button></p>
    </template>
</ErrorBoundary>
```

In C#: `Suspense(() => new UserList().Render(), () => P("Loading…"))`.

- Create the resource inside the content, for example in the child's `OnInit`. A resource created
  outside does not hold the fallback.
- Later reloads keep the content on screen. Use `Loading` to show progress inline.
- A failed load shows up when the content reads `Value`. Wrap `Suspense` in an `ErrorBoundary`, as
  shown above, to show the error and offer a retry. See [Error handling](error-handling.md).
- `OnMount` callbacks inside the content run while it is still detached. For focus or measurement,
  use an effect on the resource instead.

## Fetch and JSON

Register an API class over `IFetchClient` with an absolute base URI, as `samples/Fetch` does:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.Services.Add(new Api(NetWasm.Browser.Fetch.Default, origin + "/"));

var app = builder.Build();
app.Mount<UsersPage>("#app");
```

`origin` is `location.origin`, which the sample's `app.mjs` passes to its `start` export. `Api`
sends the request, reads the body with `ReadAsStringAsync(ct)` and deserializes it with
`System.Text.Json`:

```csharp
public sealed class Api(IFetchClient fetch, string baseUri)
{
    public async Task<User[]> GetUsersAsync(CancellationToken ct)
    {
        using var response = await fetch.SendAsync(FetchRequest.Get(baseUri + "api/users.json"), ct);
        response.EnsureSuccessStatusCode();
        var json = await response.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize(json, ApiJson.Default.UserArray) ?? [];
    }
}
```

- `IFetchClient` comes from the `NetWasm.Browser` package and calls `fetch` directly. It is much
  smaller than `HttpClient`: an app that uses it and no `HttpClient` saves about 200 KB with Brotli.
- Use `HttpClient` when you need its message handlers. `HttpClient` and `System.Text.Json` are part
  of NetWasm's framework; no package reference is needed. See [Libraries and packages](libraries.md).
- Use a source-generated `JsonSerializerContext`: NetWasm has no reflection-based serializer.
- To share one load between components, or to hand server-rendered data to the browser, see
  [Shared queries](data.md).

## Size

Async adds to the Wasm module:

- The first use of `async`/`Task` adds about 15–20 KB with Brotli: the task machinery is compiled
  in.
- `fetch` (NetWasm.Browser) and `System.Text.Json` together make `samples/Fetch` a 182 KB Wasm
  module (Brotli, `Oz`), against 94 KB for the Counter. With `HttpClient` it was 435 KB
  (NetWasm.Sdk 0.14.2).

When size matters, prefer a small hand-written API layer to large generic clients. See
[Publishing and size](deployment.md).
