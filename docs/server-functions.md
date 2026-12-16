# Server Functions (preview)

`NwUi.ServerFunctions` turns a shared C# interface into typed reads: server-rendered components call
the implementation directly, and the browser calls the same interface over HTTP. A source generator
writes the HTTP proxy, the endpoints and the guard that authorizes and validates every call; there is
no reflection and no hand-written `HttpClient` code, endpoint or JSON plumbing to keep in sync.

It is a preview: reads only (HTTP `GET`), with `int`, `long`, `bool` and `string` arguments. Writes,
retries and automatic service discovery are not part of it. The design is in
[designs/0004](../designs/0004-server-functions.md).

## Packages

| Project | Package | What it gets |
|---|---|---|
| Shared (`net10.0`) | `NwUi.ServerFunctions` | `[ServerContract]`, `[Query]` and the generated `…Operations` metadata |
| Client (`net10.0-netwasm`) | `NwUi.ServerFunctions` | `AddServerClient<T>()` and its generated proxy |
| Server (ASP.NET Core) | `NwUi.ServerFunctions.AspNetCore` | `AddServerService<T, TImpl>()`, `MapServerFunctions()` and the generated guard and endpoints |

Reference `NwUi.ServerFunctions` directly in the client, not only through the shared project: a
package's source generator does not flow through a project reference. `NwUi.ServerFunctions.AspNetCore`
brings it to the server. Nothing from ASP.NET Core reaches the browser.

## Declare the contract

In the shared project, mark the interface and name the `JsonSerializerContext` that declares its
result types:

```csharp
using NetWasm.UI.ServerFunctions;

[ServerContract(typeof(ApiJson))]
public interface IWeatherApi
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);

    [Query("weather.day.v1", Path = "/api/weather/{day}")]
    Task<WeatherForecast?> GetDayAsync([Range(0, 13)] int day, CancellationToken ct);

    [Query("weather.search.v1")]
    Task<WeatherForecast[]> SearchAsync([Required, StringLength(40)] string summary, CancellationToken ct);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WeatherForecast[]))]
[JsonSerializable(typeof(WeatherForecast))]
public sealed partial class ApiJson : JsonSerializerContext;
```

Every method:

- returns `Task<T>`, where `T` is declared with `[JsonSerializable]` in the contract's context,
- ends with a `CancellationToken`,
- takes, before it, only `int`, `long`, `bool` (each optionally nullable) and `string` arguments,
- has a `[Query]` with a unique, versioned ID: lower-case letters and digits separated by `.`, `-` or
  `_`, ending in a version (`weather.forecast.v1`). Change the version when the arguments or the
  result change incompatibly.

`Path` is the route, relative to the app's base path. A `{name}` segment takes the argument of that
name (`int`, `long` or `bool`); the other arguments go in the query string. Without `Path`, the route
is `/api/fn/{id}`. Arguments can be validated with `[Range]` (on numbers), and `[Required]`,
`[StringLength]`, `[MinLength]` and `[MaxLength]` (on strings); other validation attributes are a build
error, so a rule is never silently skipped. Use `string?` for an optional string.

Contract errors are reported at build time:

| Diagnostic | Cause |
|---|---|
| `NWUI201` | The contract is not a top-level, non-generic, public or internal interface without base interfaces, or has a member that is not a `[Query]` method |
| `NWUI202` | A method's signature is not supported: return type, argument types, the `CancellationToken`, a validation attribute |
| `NWUI203` | An operation ID is invalid or used twice |
| `NWUI204` | A route is invalid, uses an unknown or unsupported argument, or is used twice |
| `NWUI205` | The contract names no `JsonSerializerContext`, or it does not declare a result type |
| `NWUI206` | `AddServerClient<T>()` or `AddServerService<T, TImpl>()` names an invalid contract or implementation, registers a contract twice, or clashes with another contract's ID or route |

## Implement it on the server

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());

var app = builder.Build();
app.MapServerFunctions();
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (context, options) => options.Services = new Services()
        .Add(context.RequestServices.GetRequiredService<IWeatherApi>()));
app.Run();
```

`AddServerService` registers `WeatherStore` as a scoped service and `IWeatherApi` as a guard in front
of it. Choose who may call the contract, exactly once:

- `options.AllowAnonymous()`: anyone.
- `options.RequireAuthorization()`: the default authorization policy (by default, a signed-in user).
- `options.RequireAuthorization("policy")`: a named policy.

`MapServerFunctions()` maps one `GET` endpoint per operation of each contract registered with
`AddServerService`, and nothing else: an interface in a referenced assembly is never exposed on its
own. Map the API fallback after it, so an unknown API path is a 404 and not the app's page.

Server-rendered components get the guard (`IWeatherApi` from `RequestServices`), not `WeatherStore`.
Their calls are then authorized and validated like HTTP calls, with the request's user, and run in
the process: one read during a render is one call to `WeatherStore`, with no HTTP request to itself.

## Call it from the browser

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.Services.AddServerClient<IWeatherApi>();
```

Components `@inject IWeatherApi Api` and call `await Api.GetForecastAsync(ct)` the same way on both
sides. Requests go under the app builder's `BaseUri` (the page's base URI in the browser), with an
`HttpClient` registered in the app's services if there is one (its `BaseAddress`, when set, replaces
the base URI), or else one the app creates and disposes when it stops. Cancelling the token cancels
the request.

## Transferring data with the page

Calls are not cached or transferred implicitly. `Transfer = true` allows a successful result to be
sent with a server-rendered page; it does not grant access. The generated
`WeatherApiOperations.GetForecastAsync` (a `ServerOperation<WeatherForecast[]>`) has the ID, the
JSON codec (`Serialize`, `Deserialize`) and the transfer policy, so a keyed resource can use them:

```csharp
forecasts = Resource.Create(
    WeatherApiOperations.GetForecastAsync.Id, Api.GetForecastAsync,
    WeatherApiOperations.GetForecastAsync.Serialize, WeatherApiOperations.GetForecastAsync.Deserialize);
```

When the contract project also references `NwUi.Data`, the generator adds query helpers instead:
`forecasts = Api.GetForecastQuery();` shares the read between components and transfers it under
the operation's ID and signature. See [Shared queries](data.md).

## Errors

Failures are `ServerFunctionException`s with an `Error`, the same in a server render and in the
browser:

| `Error` | HTTP status | When |
|---|---:|---|
| `InvalidArgument` | 400 | An argument is missing, malformed or fails its validation attribute |
| `Unauthenticated` | 401 | The contract requires authorization and nobody is signed in |
| `Forbidden` | 403 | The signed-in user does not satisfy the policy |
| `NotFound` | 404 | The implementation threw `new ServerFunctionException(ServerFunctionError.NotFound, "…")` |
| `ContractMismatch` | 409 | The client and the server have different versions of the operation, or the server does not have it |
| `Failed` | 500 | The implementation threw anything else. The exception is logged; the caller sees a fixed message |
| `Unavailable` | 503 | The server could not be reached, timed out or answered 502–504 |
| `InvalidResponse` | – | The response is not a server function result: not JSON, malformed, or empty for a non-nullable result |

Cancellation stays an `OperationCanceledException`. The implementation's exception messages and
stack traces are never sent to the browser or into the page. Each response has an `NwUi-Contract`
header with the operation's signature, and the proxy sends its own: after a deployment changes an
operation, a page that is still open gets `ContractMismatch` ("Reload the page") instead of reading
unrelated data. Clients without the header, such as `curl` or an existing `HttpClient`, are served
as before.

## Migrating a hand-written API

`dotnet new netwasm-ui-hosted --fullstack [--ssr]` [creates an app](ssr.md#start-from-the-template) that
already uses Server Functions and a shared query for its weather page.

The [hosted `--ssr` template](ssr.md#start-from-the-template) has a hand-written `IWeatherApi`: an
endpoint, a `HttpWeatherApi` client and a manual server registration. To move it to Server Functions,
keeping the URL and the JSON for pages that are already open:

1. Add `NwUi.ServerFunctions` to the shared and client projects and `NwUi.ServerFunctions.AspNetCore` to
   the server.
2. Add `[ServerContract(typeof(ApiJson))]` to `IWeatherApi` and
   `[Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]` to its method.
3. In the server, register `AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous())`,
   replace `app.MapGet("/api/weatherforecast", …)` with `app.MapServerFunctions()`, and give the
   server render `context.RequestServices.GetRequiredService<IWeatherApi>()` instead of `new WeatherStore()`.
4. In the client, replace the `HttpWeatherApi` registration with `builder.Services.AddServerClient<IWeatherApi>()`
   and delete `HttpWeatherApi`.

Other hand-written endpoints can stay next to the generated ones; give each route one owner. The
benchmark below applies exactly these steps to the generated template.

## Cost

Measured with `SsrBench weather --variant functions` (the migration above, applied to the template's
`--ssr` Weather app) against the hand-written version, from the same packages: the same page, URL,
response and transferred state.

| Client | .wasm raw | .wasm Brotli | .wasm + .mjs + .js Brotli |
|---|---:|---:|---:|
| Hand-written `HttpWeatherApi` | 1,856,466 | 434,963 | 506,226 |
| Server Functions | 1,879,456 | 440,115 | 511,375 |
| Difference | +22,990 | +5,152 | +5,149 |

The difference is the shared transport: status and error mapping, the contract check and the JSON
error reader. It does not grow much per operation; each one adds its generated proxy method. The
first interaction, hydration and requests are unchanged: the page makes no API request until Refresh.

Each operation reads its result's metadata from the context's typed property
(`ApiJson.Default.WeatherForecastArray`), not with `GetTypeInfo(Type)`. That saves about 1.3 KB raw
in the client, but System.Text.Json's generated context still keeps the metadata of every type it
declares: a second contract the client never registers, with five more `[JsonSerializable]` types in
the same `ApiJson`, adds 482 KB raw (42 KB Brotli). With its own JSON context, the same contract adds
nothing to the client. Declare only the types a contract returns in its context, and give a contract
the client doesn't call its own context.

## Limitations (preview)

- Reads only: no `POST`, request bodies, complex arguments, streaming or retries.
- ASP.NET Core only on the server; the NetWasm wasi:http server is not supported yet.
- One `AddServerService` per contract, and one owner per operation ID and route in the app.
