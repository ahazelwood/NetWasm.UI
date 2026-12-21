# Server Functions (preview)

`NwUi.ServerFunctions` turns a shared C# interface into typed reads: server-rendered components call
the implementation directly, and the browser calls the same interface over HTTP. A source generator
writes the HTTP proxy, the endpoints, the guard that authorizes and validates every call, and the
codecs that read and write the results in JSON or MessagePack. Results are plain classes and records:
no `JsonSerializerContext`, no `[MessagePackObject]` or `[Key]`, no reflection, and no hand-written
`HttpClient` code, endpoint or serializer plumbing to keep in sync.

It is a preview: reads only (HTTP `GET`), with `int`, `long`, `bool` and `string` arguments, served
by ASP.NET Core or by a NetWasm wasi:http component. Writes, retries and automatic service discovery
are not part of it. The design is in
[designs/0004](../designs/0004-server-functions.md).

## Packages

| Project | Package | What it gets |
|---|---|---|
| Shared (`net10.0`) | `NwUi.ServerFunctions` | `IServerContract`, `[Query]` and the generated `…Operations` metadata |
| Client (`net10.0-netwasm`) | `NwUi.ServerFunctions` | `AddServerClient<T>()` and its generated proxy |
| Server (ASP.NET Core) | `NwUi.ServerFunctions.AspNetCore` | `AddServerService<T, TImpl>()`, `MapServerFunctions()` and the generated guard and endpoints |
| Server (NetWasm wasi:http, `net10.0-netwasm`) | `NwUi.ServerFunctions.Server` | `ServerFunctionHost` and the generated guard |

`NwUi.ServerFunctions.Server` is the part of the server that does not depend on a host: the guards,
[server filters](#server-filters) and the JSON/MessagePack negotiation. `NwUi.ServerFunctions.AspNetCore`
builds on it, so an ASP.NET Core app references only `NwUi.ServerFunctions.AspNetCore`.

Reference `NwUi.ServerFunctions` directly in the client, not only through the shared project: a
package's source generator does not flow through a project reference. The server packages bring it
to the server. Nothing from the server packages or ASP.NET Core reaches the browser.

## Declare the contract

In the shared project, declare an interface that inherits `IServerContract`. Its results are plain
types; nothing says how they are serialized:

```csharp
using NetWasm.UI.ServerFunctions;

public interface IWeatherApi : IServerContract
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);

    [Query("weather.day.v1", Path = "/api/weather/{day}")]
    Task<WeatherForecast?> GetDayAsync([Range(0, 13)] int day, CancellationToken ct);

    [Query("weather.search.v1")]
    Task<WeatherForecast[]> SearchAsync([Required, StringLength(40)] string summary, CancellationToken ct);
}

public sealed class WeatherForecast
{
    public DateOnly Date { get; set; }
    public int TemperatureC { get; set; }
    public string? Summary { get; set; }
}
```

Every method:

- returns `Task<T>`, where `T` is a [supported result type](#result-types),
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

The contract only inherits `IServerContract`: the format is chosen where the contract is registered,
in each app's `Program.cs` ([JSON or MessagePack](#json-or-messagepack)), so the same shared project
serves both.

## Result types

The generator writes a JSON and a MessagePack codec for each result type when the contract is
registered. They follow System.Text.Json's defaults, so the JSON is what
`JsonSerializer.Serialize(value, JsonSerializerDefaults.Web)` would write, and existing clients that
read it keep working:

| Type | Supported |
|---|---|
| Numbers | `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal` |
| Text and binary | `string`, `byte[]` (base64 in JSON, binary in MessagePack) |
| Identity, dates and times | `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` |
| Enums | As their number, like System.Text.Json without a converter |
| Nullable | `T?` of any supported value type; reference types may be `null` |
| Collections | `T[]`, `List<T>`, `IList<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>` |
| Dictionaries | `Dictionary<string, T>`, `IDictionary<string, T>`, `IReadOnlyDictionary<string, T>` |
| Your types | Classes, records and structs with public properties, including properties inherited from a base class |

Your types are read like System.Text.Json reads them:

- Public properties with a getter are written, with camelCase names. Get-only properties that no
  constructor sets are written but not read.
- A type is created with its `[JsonConstructor]`, else its public parameterless constructor, else its
  only public constructor; each parameter must match a property of the same type (ignoring case),
  as in a positional record. Missing values take the parameter's default.
- `init` and `required` properties are supported.
- `[JsonPropertyName]`, `[JsonIgnore]` and `[JsonPropertyOrder]` are respected, in both formats.

Not supported, as a build error (`NWUI207`) that names the property: `char`, multi-dimensional
arrays, dictionaries without `string` keys, other framework types, interfaces, abstract classes and
polymorphic types (`[JsonPolymorphic]`, `[JsonDerivedType]`), `[JsonConverter]` and
`[JsonExtensionData]`. For those, register a [JSON context](#bring-your-own-json-context).

Reading is strict and bounded: unknown JSON properties are skipped, a wrong token, a number out of
range or a missing non-nullable result is an `InvalidResponse`, and nesting deeper than 64 levels is
refused.

## JSON or MessagePack

The browser chooses the format per contract, when it registers the client; JSON is the default:

```csharp
builder.Services.AddServerClient<IWeatherApi>();                          // JSON
builder.Services.AddServerClient<IWeatherApi>(o => o.UseMessagePack());   // MessagePack
```

The server answers each request in the format it asks for (`Accept: application/vnd.msgpack` for
MessagePack, JSON otherwise), from the same endpoint. So a JSON client, `curl` and a MessagePack
client can all call it, and switching the client does not need a server change.

On the server, the format only decides how a server-rendered page carries its results
([transfer state](#transferring-data-with-the-page)). Use the browser's format:

```csharp
builder.Services.AddServerService<IWeatherApi, WeatherStore>(
    options => options.AllowAnonymous().UseMessagePack());
```

If the formats differ, nothing breaks: the browser ignores the page's results and fetches them once.

Which to choose:

- **JSON** is readable in the browser's developer tools and by any client. Start here.
- **MessagePack** is smaller and faster to read, especially for numbers, dates and lists of objects.
  Objects are arrays of values in property order, without names.

The codecs are generated from the same types either way, and only the codecs of the format the app
uses are kept in its Wasm.

Two MessagePack details:

- Properties are matched by position. Reordering, inserting or removing a property changes the
  operation's signature: a page still open from before the deployment gets `ContractMismatch`, and its
  transfer state is fetched again rather than misread. Add properties at the end, or change the
  operation's version.
- A `DateTime` is a MessagePack timestamp, which is always UTC: a `Local` value is converted to UTC
  and an `Unspecified` one is taken as UTC when written, and both are read back with
  `DateTimeKind.Utc`. Use `DateTimeOffset` to keep an offset, or `DateOnly` for a day.

The `options => …` must be a lambda written at the call. The generator reads it to know which codecs
to write, so it calls at most one of `UseJson()`, `UseJson(context)` or `UseMessagePack()`, outside
any condition. Anything else is a build error (`NWUI208`).

### Bring your own JSON context

To keep an existing `JsonSerializerContext`, or for types the generated codecs don't support, give it
to both sides. It must declare (`[JsonSerializable]`) every result type of the contract:

```csharp
// Client
builder.Services.AddServerClient<IWeatherApi>(o => o.UseJson(ApiJson.Default));

// Server
builder.Services.AddServerService<IWeatherApi, WeatherStore>(
    options => options.AllowAnonymous().UseJson(ApiJson.Default));
```

The result types are then not checked by the generator, and the client's Wasm has System.Text.Json's
metadata for the context's types instead of generated codecs. A context keeps every type it declares,
so give it only the types the contract returns.

## Build errors

| Diagnostic | Cause |
|---|---|
| `NWUI201` | The contract is not a top-level, non-generic, public or internal interface that inherits only `IServerContract`, or has a member that is not a `[Query]` method |
| `NWUI202` | A method's signature is not supported: return type, argument types, the `CancellationToken`, a validation attribute |
| `NWUI203` | An operation ID is invalid or used twice |
| `NWUI204` | A route is invalid, uses an unknown or unsupported argument, or is used twice |
| `NWUI206` | `AddServerClient<T>()`, `AddServerService<T, TImpl>()` or `ServerFunctionHost.Add<T, TImpl>()` names an invalid contract or implementation, registers a contract twice, or clashes with another contract's ID or route |
| `NWUI207` | A result type, or a type inside it, is not a [supported result type](#result-types) |
| `NWUI208` | The options of `AddServerClient`, `AddServerService` or `ServerFunctionHost.Add` are not a lambda at the call, or choose a format conditionally or more than once |

`NWUI205` (a result type missing from the contract's JSON context) no longer exists: contracts have no
context.

## Implement it on the server

The server registers each contract's implementation behind a guard: generated code that, for every
call, checks who may call it, validates the arguments, runs the [server filters](#server-filters)
and hides unexpected exceptions from the caller. ASP.NET Core apps register it with
`AddServerService` and map it with `MapServerFunctions()`. A NetWasm wasi:http component, which has
no ASP.NET Core, uses a [`ServerFunctionHost`](#netwasm-wasihttp). Both answer the same URLs with the
same responses, so the browser's client does not change with the host.

### ASP.NET Core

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
- `options.Authorize(call => …)`: a callback that sees the call's user, operation and request
  headers (see [Authorization without ASP.NET Core](#authorization-without-aspnet-core)).

`MapServerFunctions()` maps one `GET` endpoint per operation of each contract registered with
`AddServerService`, and nothing else: an interface in a referenced assembly is never exposed on its
own. Map the API fallback after it, so an unknown API path is a 404 and not the app's page.

Server-rendered components get the guard (`IWeatherApi` from `RequestServices`), not `WeatherStore`.
Their calls are then authorized and validated like HTTP calls, with the request's user, and run in
the process: one read during a render is one call to `WeatherStore`, with no HTTP request to itself.

### NetWasm wasi:http

A NetWasm service component (`NetWasmWorld=service`, run with `wasmtime serve`) has one entry point,
`Handle(HttpRequestMessage)`. Register the contracts once, in a static `ServerFunctionHost`, and let
it answer their routes before the app serves its pages and files. From
[samples/Ssr/Ssr.Wasi/ServiceExports.cs](../samples/Ssr/Ssr.Wasi/ServiceExports.cs):

```csharp
private static readonly ServerFunctionHost Functions = new ServerFunctionHost()
    .AddFilter(new SlowCallLog(TimeSpan.FromMilliseconds(500)))
    .Add<IQuoteApi, QuoteStore>(options => options.AllowAnonymous());

public static async partial Task<HttpResponseMessage> Handle(HttpRequestMessage request)
{
    // Dispose the request, even without a body: an unconsumed request body keeps the wasi:http task running, so
    // wasmtime serve never frees the instance and stops serving after about 250 requests.
    using var _ = request;
    if (await Functions.TryHandleAsync(request) is { } response)
    {
        return response;
    }

    var path = request.RequestUri!.AbsolutePath;
    if (path.StartsWith("/api/", StringComparison.Ordinal))
    {
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    // … the client's files, then the server-rendered page:
    var result = await ServerRenderer.RenderAsync(
        () => new AppRoot(),
        new ServerRenderOptions
        {
            Path = request.RequestUri.PathAndQuery,
            // The same guarded IQuoteApi as over HTTP, called in the process: no request to itself.
            Services = Functions.AddTo(new Services(), request),
        });
    return Text(HttpStatusCode.OK, ServerRenderer.InjectIntoPage(Page(), result), "text/html");
}
```

The project references `NwUi.ServerFunctions.Server` (it brings `NwUi.ServerFunctions` and its
generator) and the shared contract project. `dotnet new netwasm-ui-hosted --fullstack --server netwasm`
[creates such an app](ssr.md#start-from-the-template).

How it behaves:

- `Add<TService, TImpl>(configure)` registers `TImpl` behind the guard and creates one with its
  parameterless constructor for each call. `Add<TService, TImpl>(() => store, configure)` takes a
  factory instead: return one shared instance for a singleton. The host never disposes
  implementations. Like `AddServerService`, each call is rewritten at compile time; there is no
  reflection.
- Register every contract and global filter before the first request. Registering later, or a
  contract, ID or route twice, throws `InvalidOperationException`.
- `TryHandleAsync(request)` answers the routes of the registered operations: the result with status
  200, in JSON or MessagePack as the request's `Accept` header asks, or an [error](#errors) with its
  status and a `{"error":"…","message":"…"}` body. Another method than `GET` gets `405` with
  `Allow: GET`. Any other path returns `null`, so the app serves its pages and files. Routes are
  matched against the request's absolute path; the host has no base path.
- The caller owns the request and must dispose it (`using var _ = request;`), as above. A wasi:http
  task whose request is never disposed does not finish, and `wasmtime serve` stops answering after
  about 250 requests.
- `AddTo(services, request, user)` adds every registered contract's guard to the page's `Services`, so
  components that `@inject IQuoteApi` call it in the process during the server render, with the same
  authorization, validation and filters as HTTP calls. With `Transfer = true` the result comes with
  the page, as on ASP.NET Core.
- An implementation's unexpected exception reaches the caller as `Failed` with a fixed message, and
  goes to `OnFailure`, or to standard error (which `wasmtime serve` prints) when it is not set.

#### Authorization without ASP.NET Core

wasi:http has no authentication middleware, so the host knows a caller only from the
`ClaimsPrincipal` the app gives it: `TryHandleAsync(request, user)` and `AddTo(services, request, user)`.
Without one, the caller is anonymous. Choose who may call each contract:

- `options.AllowAnonymous()`: anyone.
- `options.RequireAuthorization()`: a signed-in caller (`user.Identity.IsAuthenticated`).
- `options.Authorize(call => …)`: your rule, for example roles from the principal or a header. From
  [the host tests](../tests/NetWasm.UI.ServerFunctions.Tests/ServerFunctionHostTests.cs):

  ```csharp
  host.Add<IOrdersApi, OrdersApi>(() => new OrdersApi(calls), static o => o.Authorize(static call => call.User.IsInRole("staff")));
  ```

  It runs before the arguments are read. A denied call is `Unauthenticated` (401) when the user is
  not signed in, otherwise `Forbidden` (403).

`RequireAuthorization("policy")` names an ASP.NET Core policy, which the host does not have: it throws
at registration rather than letting every call through.

## Server filters

A server filter runs around the calls of a contract, or of every contract, after the caller was
authorized and the arguments were validated. Use one for logging, metrics, timing or mapping
exceptions, instead of repeating that code in each implementation. Filters run on HTTP calls and on
in-process calls from a server render alike, and on both hosts.

From [samples/Ssr/Ssr.Wasi/SlowCallLog.cs](../samples/Ssr/Ssr.Wasi/SlowCallLog.cs):

```csharp
public sealed class SlowCallLog(TimeSpan threshold) : IServerFunctionFilter
{
    public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
    {
        var started = Stopwatch.GetTimestamp();
        await next(context);
        var elapsed = Stopwatch.GetElapsedTime(started);
        if (elapsed >= threshold)
        {
            Console.Error.WriteLine($"{context.Operation.Id} took {elapsed.TotalMilliseconds:0} ms ({(context.IsHttp ? "HTTP" : "server render")}).");
        }
    }
}
```

Register a filter:

| For | ASP.NET Core | `ServerFunctionHost` |
|---|---|---|
| Every contract | `builder.Services.AddServerFunctionFilter(filter)` | `host.AddFilter(filter)` |
| One contract | `AddServerService<T, TImpl>(o => o.AllowAnonymous().AddFilter(filter))` | `host.Add<T, TImpl>(o => o.AllowAnonymous().AddFilter(filter))` |

What a filter sees and can do, through `ServerCallContext`:

- `Operation` (its `Id`, `Route`, `Parameters` and `ResultType`), `User`, `IsHttp`, `CancellationToken`,
  `GetRequestHeader(name)` (in a server render, the page request's headers when the host knows
  them), `Services` (the request's services on ASP.NET Core, `null` on `ServerFunctionHost`) and
  `Items`, a dictionary the filters of one call share.
- `await next(context)` runs the next filter and, at the end, the implementation. Afterwards
  `context.Result` holds the result, which the filter may replace with another value of the result
  type.
- A filter that sets `context.Result` and does not call `next` answers the call itself: the
  implementation does not run. A filter that does neither fails the call (`Failed`), so a forgotten
  `next` is not a silent empty result.
- To map an exception, catch it around `next` and throw a `ServerFunctionException`. From the host
  tests:

  ```csharp
  try
  {
      await next(context);
  }
  catch (InvalidOperationException e)
  {
      throw new ServerFunctionException(ServerFunctionError.NotFound, e.GetType().Name);
  }
  ```

  Any other exception that leaves the filters is logged and reaches the caller as `Failed`.

Order: global filters run outside a contract's filters, each in the order they were added, so the
first global filter sees the whole call. One filter instance serves every call, at the same time on
ASP.NET Core: keep per-call state in locals or `Items`, not in fields.

Filters do not run for calls that were refused (unauthorized, invalid arguments, unknown
operation): those never reach the implementation, so log them from the host if you need them.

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
sent with a server-rendered page; it does not grant access.

When the contract project also references `NwUi.Data`, the generator adds query helpers:
`forecasts = Api.GetForecastQuery();` shares the read between components and transfers it under
the operation's ID, signature and format (`json:weather.forecast.v1@…`), with the codec of the
format the server registered. JSON is sent as is; MessagePack as base64. The browser reads it only
when its own format and contract match, and fetches otherwise. See [Shared queries](data.md).

Without `NwUi.Data`, a keyed resource can transfer a result with a serializer of its own
(`Resource.Create(key, Api.GetForecastAsync, serialize, deserialize)`), as the hosted `--ssr` template
does with its `ApiJson`.

## Errors

Failures are `ServerFunctionException`s with an `Error`, the same in a server render and in the
browser:

| `Error` | HTTP status | When |
|---|---:|---|
| `InvalidArgument` | 400 | An argument is missing, malformed or fails its validation attribute |
| `Unauthenticated` | 401 | The contract requires authorization and nobody is signed in |
| `Forbidden` | 403 | The signed-in user does not satisfy the policy or the `Authorize` callback |
| `NotFound` | 404 | The implementation threw `new ServerFunctionException(ServerFunctionError.NotFound, "…")` |
| `ContractMismatch` | 409 | The client and the server have different versions of the operation, or the server does not have it |
| `Failed` | 500 | The implementation threw anything else. The exception is logged; the caller sees a fixed message |
| `Unavailable` | 503 | The server could not be reached, timed out or answered 502–504 |
| `InvalidResponse` | – | The response is not a server function result: not in the requested format, malformed, too deeply nested, or empty for a non-nullable result |

On `ServerFunctionHost`, a server function route called with another method than `GET` answers
`405 Method Not Allowed` with `Allow: GET`. On ASP.NET Core, endpoint routing answers it (405, or the
`MapFallback` endpoint if the app has one).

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
2. Make `IWeatherApi` inherit `IServerContract` and add
   `[Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]` to its method. The
   generated codec writes the same JSON as `ApiJson`, which the page's keyed resource keeps using.
3. In the server, register `AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous())`,
   replace `app.MapGet("/api/weatherforecast", …)` with `app.MapServerFunctions()`, and give the
   server render `context.RequestServices.GetRequiredService<IWeatherApi>()` instead of `new WeatherStore()`.
4. In the client, replace the `HttpWeatherApi` registration with `builder.Services.AddServerClient<IWeatherApi>()`
   and delete `HttpWeatherApi`.

Other hand-written endpoints can stay next to the generated ones; give each route one owner. The
benchmark below applies exactly these steps to the generated template.

## Cost

Measured with `SsrBench weather --variant functions` and `--variant functions-msgpack` (the migration
above, applied to the template's `--ssr` Weather app) against the hand-written version
(`--variant manual`), from the same packages: the same page, URL, response and transferred state.

| Client | .wasm raw | .wasm Brotli | .wasm + .mjs + .js Brotli |
|---|---:|---:|---:|
| Hand-written `HttpWeatherApi` | 1,904,042 | 437,360 | 510,719 |
| Server Functions, JSON | 1,936,745 | 445,141 | 518,497 |
| Server Functions, MessagePack | 1,931,359 | 443,507 | 516,849 |
| Difference, JSON | +32,703 | +7,781 | +7,778 |
| Difference, MessagePack | +27,317 | +6,147 | +6,130 |

The difference is the shared transport (status and error mapping, the contract check, the error
reader) and the generated codecs. It does not grow much per operation: each one adds its proxy
method, and each result type adds its reader once. The first interaction, hydration and requests are
unchanged: the page makes no API request until Refresh.

The generated codecs carry no System.Text.Json metadata, and the client only keeps the codec for the
format it asks for, so `UseMessagePack()` leaves the JSON reader out. With `UseJson(MyJsonContext.Default)`
the context's metadata is back: System.Text.Json's generated context keeps the metadata of every type
it declares, even ones the client never reads. Declare only the types a contract returns in that
context.

The server packages never reach the browser, so `ServerFunctionHost` and the filters add nothing to the
client.

## Limitations (preview)

- Reads only: no `POST`, request bodies, complex arguments, streaming or retries.
- Results in MessagePack are positional: see [JSON or MessagePack](#json-or-messagepack).
- `ServerFunctionHost` has no ASP.NET Core authorization policies, no base path and no dependency
  injection: authorize with `Authorize(…)` and a principal the app provides, and create
  implementations with their constructor or a factory.
- One registration (`AddServerService` or `ServerFunctionHost.Add`) per contract, and one owner per
  operation ID and route in the app.
