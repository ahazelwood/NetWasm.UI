# Server Functions (preview)

Server Functions let the browser and the server share one C# interface for reading and changing
data. On the server, components call your implementation directly. In the browser, the same
interface calls the server over HTTP. A source generator writes the HTTP client, the endpoints, a
guard that authorizes and validates every call, and the codecs that read and write arguments and
results in JSON or MessagePack. Arguments and results are plain classes and records. You write no
`JsonSerializerContext`, no `[MessagePackObject]` or `[Key]`, and no `HttpClient` code, endpoints or
serializer plumbing. Nothing uses reflection.

In short:

```csharp
// Shared project: the contract
public interface IWeatherApi : IServerContract
{
    [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
    Task<WeatherForecast[]> GetForecastAsync(CancellationToken ct);
}

// Server: implement it and map its endpoints
builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());
app.MapServerFunctions();

// Client: get a generated HTTP client
builder.Services.AddServerClient<IWeatherApi>();
```

Components `@inject IWeatherApi Api` and call `await Api.GetForecastAsync(ct)` the same way on both
sides. `dotnet new netwasm-ui-hosted --fullstack` [creates an app](ssr.md#start-from-the-template)
that is set up this way.

A contract has two kinds of operations:

- **Queries** (`[Query]`, HTTP `GET`) read data. Components can share them, a server-rendered page can
  carry their results, and commands can make them load again.
- **Commands** (every other method, HTTP `POST` by default) change data. They take request bodies and
  plain objects as arguments, and are never cached or sent with a page.

Both are served by ASP.NET Core or by a NetWasm wasi:http component.

- Queries and idempotent commands are [retried](#retries-and-idempotency) when the server can't be
  reached, and the server runs an idempotent command once however often it is sent.
- Calls go through [client filters](#client-filters) for headers, logging or mocks.
- A query can [stream](#streaming) its results: it returns `IAsyncEnumerable<T>`, and the browser
  reads each item as the server sends it.

It is a preview (see [Limitations](#limitations-preview)). The design is in
[designs/0004](../designs/0004-server-functions.md).

## Add the packages

| Project | Package | What it gets |
|---|---|---|
| Shared (`net10.0`) | `NwUi.ServerFunctions` | `IServerContract`, `[Query]`, `[Command]`, `[Invalidates]` and the generated `…Operations` metadata |
| Client (`net10.0-netwasm`) | `NwUi.ServerFunctions` | `AddServerClient<T>()` and its generated HTTP client |
| Server (ASP.NET Core) | `NwUi.ServerFunctions.AspNetCore` | `AddServerService<T, TImpl>()`, `MapServerFunctions()` and the generated guard and endpoints |
| Server (NetWasm wasi:http, `net10.0-netwasm`) | `NwUi.ServerFunctions.Server` | `ServerFunctionHost` and the generated guard |

`NwUi.ServerFunctions.Server` is the part of the server that does not depend on a host: the guards,
[server filters](#server-filters), the request checks and the JSON/MessagePack negotiation.
`NwUi.ServerFunctions.AspNetCore` builds on it, so an ASP.NET Core app references only
`NwUi.ServerFunctions.AspNetCore`.

Reference `NwUi.ServerFunctions` directly in the client, not only through the shared project: a
package's source generator does not flow through a project reference. The server packages bring it
to the server. Nothing from the server packages or ASP.NET Core reaches the browser.

To use [commands and shared queries in components](#use-it-in-components), also reference `NwUi.Data`
in the shared project.

To [push invalidations to other browsers](#push-to-other-browsers), reference
`NwUi.ServerFunctions.Realtime` in the shared project and the client, and
`NwUi.ServerFunctions.Realtime.AspNetCore` on the server. Apps that don't reference them are unchanged.

## Declare the contract

In the shared project, declare an interface that inherits `IServerContract`. Nothing in it says how
the data is serialized. From the
[Server Functions tests](../tests/NetWasm.UI.ServerFunctions.Tests/Contracts.cs):

```csharp
using NetWasm.UI.ServerFunctions;

public interface INotesApi : IServerContract
{
    [Query]                                                    // GET /api/fn/notes-api.list?text=…&take=10
    Task<Note[]> ListAsync(NoteFilter filter, CancellationToken cancellationToken);

    [Query(Path = "/api/notes/{id}")]                          // GET /api/notes/1
    ValueTask<Note?> GetAsync(int id, CancellationToken cancellationToken);

    [Invalidates(nameof(ListAsync))]                           // POST /api/fn/notes-api.create, note is the body
    Task<Note> CreateAsync(EditNote note, CancellationToken cancellationToken);

    [Command(Method = ServerMethod.Put, Path = "/api/notes/{id}", Invalidates = [nameof(ListAsync), nameof(GetAsync)])]
    Task<Note> UpdateAsync(int id, EditNote note, CancellationToken cancellationToken);

    [Command(Method = ServerMethod.Delete, Path = "/api/notes/{id}")]
    [Invalidates(nameof(ListAsync), nameof(GetAsync))]
    [Invalidates(typeof(IWeatherApi))]                         // every query of another contract
    ValueTask DeleteAsync(int id, CancellationToken cancellationToken);

    Task ClearAsync(CancellationToken cancellationToken);      // POST /api/fn/notes-api.clear, answers 204
}

public sealed class NoteFilter
{
    public string? Text { get; set; }
    public int Take { get; set; } = 10;
    public NoteKind? Kind { get; set; }
    public DateTime? Since { get; set; }
}

public sealed record EditNote([Required, StringLength(20, MinimumLength = 1)] string Text, NoteKind Kind, int Version, NoteTag[]? Tags = null);
public sealed record Note(int Id, string Text, NoteKind Kind, int Version);
```

Every method:

- returns `Task<T>` or `ValueTask<T>`, where `T` is a [supported type](#result-types). A command may also
  return `Task` or `ValueTask`, which the server answers with `204 No Content`. `ValueTask` saves an
  allocation when a server render calls an implementation that finishes synchronously.
- ends with a `CancellationToken`,
- takes, before it, the [arguments](#arguments) of the operation.

### Queries and commands

Attributes are optional. A method without one is a command: a `POST` with the safest defaults. It is
never retried, cached or sent with a page, and the server applies the
[request checks](#security-csrf-and-request-limits). The kind of an operation never comes from its name.

- `[Query]` makes a method a read (`GET`). Only queries can be shared by components, carry their
  result in a server-rendered page (`Transfer = true`), be [invalidated](#invalidation) or be
  [cached](#caching). Its `Retries` sets how often it is [retried](#retries-and-idempotency).
- `[Command]` changes a command's options: `Method`, `Path`, `Idempotent`, `Retries` and `Invalidates`.

### IDs and routes

Each operation has an ID that is unique in the app. By default it is `{contract}.{method}` in kebab
case, without the interface's `I` prefix and the method's `Async` suffix: `INotesApi.ListAsync` is
`notes-api.list`, and `IQuoteApi.AddAsync` is `quote-api.add`. Give an explicit ID
(`[Query("weather.forecast")]`, `[Command("orders.create")]`) to keep the URL stable when you rename
the contract or the method. An ID is lower-case ASCII letters and digits separated by `.`, `-` or `_`.

IDs no longer need a version (`.v1`). Each operation also has a signature, a hash of its method, route,
arguments and result. The client and the server compare it on every call, so a page that is still
open after a deployment gets `ContractMismatch` instead of misreading data. IDs that end in a version
keep working.

### Keep an operation for open pages

A page that is open during a deployment, or an [older version you keep online](deployment.md#keep-older-versions-online),
goes on calling the operations it was built with. To change one without breaking those pages, leave it as it is and add
a new one with an ID of its own. Remove the old one once the older version has ended:

```csharp
[Query("weather.forecast")]            // pages from before
Task<Forecast[]> GetForecastAsync();

[Query("weather.forecast-by-city")]    // new pages
Task<CityForecast[]> GetForecastByCityAsync(string city);
```

Where you don't keep one, the page can offer the new version:
`catch (ServerFunctionException e) when (e.Error == ServerFunctionError.ContractMismatch) { await AppVersion.CheckAsync(); }`
sets [`AppVersion.UpdateAvailable`](deployment.md#tell-the-user-about-a-new-version) if there is one. To do it in one place for
all calls, use [a client filter](#send-the-apps-version-with-each-call).

### Paths

`Path` is the route, relative to the app's base path. Without it, the route is `/api/fn/{id}`. A
`{name}` segment takes the argument of that name, which must be an `int`, `long`, `bool` or `Guid`.
Two operations can share a path when their methods differ, such as `GET` and `DELETE /api/notes/{id}`.

## Arguments

| Where | Types |
|---|---|
| Path segment (`{id}`) | `int`, `long`, `bool`, `Guid` |
| Query string | Scalars: `int`, `long`, `bool`, `string`, `Guid`, enums, `DateTime`, `DateOnly`, `TimeOnly`, `TimeSpan`, `decimal`, each optionally nullable. Also a plain object whose properties are scalars (flattened, see below) |
| Request body (commands, except `DELETE`) | Any [supported type](#result-types): scalars, records, classes, collections |

**Queries** and `DELETE` commands have no body. Their arguments go in the route or the query string.
An object argument is flattened, one property per query-string key named like its JSON property:
`ListAsync(new NoteFilter { Text = "milk", Kind = NoteKind.Todo })` calls
`/api/fn/notes-api.list?text=milk&take=10&kind=1`. A null value is left out. A property that is an
object or a collection is a build error (`NWUI202`): make the operation a command to send it in the
body. Dates and times use invariant ISO formats (`DateTime` as round-trip `O`), enums are numbers
and `decimal` uses `.` as its decimal separator, so URLs don't depend on culture.

**Commands** send every argument that is not a path segment in the request body, without a wrapper
type:

- In JSON, the body is an object keyed by parameter name, in camelCase:
  `PUT /api/notes/1` with `{"note":{"text":"Oat milk","kind":1,"version":1}}`.
- In MessagePack, it is an array of the arguments in parameter order.

The generated codecs write and read the body in both formats, so a command's arguments are as
flexible as its result.

## Validation

Validation attributes are checked by the generated guard on the server, for HTTP calls and for calls
from a server render, before the implementation runs. They work on arguments and on the properties
(and record constructor parameters) of argument objects, at any depth:

| Attribute | On |
|---|---|
| `[Range(min, max)]` (integer bounds) | `int` and `long` |
| `[Required]` | Strings (not null or empty), objects and nullable values (not null) |
| `[StringLength(max, MinimumLength = min)]` | Strings |
| `[MinLength]`, `[MaxLength]` | Strings and collections |

```csharp
public sealed record NewQuote([Required, StringLength(120, MinimumLength = 3)] string Text);
```

A failed rule is `InvalidArgument` (400), and its message names the argument or the property
(`NewQuote.Text`). Any other validation attribute, such as `[RegularExpression]` or `[EmailAddress]`,
is a build error (`NWUI202`), so a rule is never silently skipped. Check those in the implementation,
and throw `ServerFunctionException(ServerFunctionError.InvalidArgument, "…")`. Use `string?` for an
optional string.

## Commands

A command changes data. From [samples/Ssr](../samples/Ssr/Ssr.App/Quotes.cs):

```csharp
public interface IQuoteApi : IServerContract
{
    [Query("quotes.list.v1", Path = "/api/quotes", Transfer = true)]
    Task<string[]> GetQuotesAsync(CancellationToken ct);

    [Query("quotes.search.v1", Path = "/api/quotes/search", Transfer = true)]
    Task<string[]> SearchAsync([Required, StringLength(40)] string term, CancellationToken ct);

    // No attribute: a command, POST /api/fn/quote-api.add with the quote as the body.
    [Invalidates(nameof(GetQuotesAsync), nameof(SearchAsync))]
    Task AddAsync(NewQuote quote, CancellationToken ct);
}
```

`[Command]` sets:

| Option | Default | Meaning |
|---|---|---|
| `Method` | `ServerMethod.Post` | `Post`, `Put` or `Patch` send a body. `Delete` has none, so its arguments must be path segments or query-string values |
| `Idempotent` | `true` for `Put` and `Delete`, otherwise `false` | Running the command twice has the same effect as once. The browser then sends it with an idempotency key and [retries](#retries-and-idempotency) it, and the server runs it once per key |
| `Retries` | the client's retry filter (2) | How often an idempotent command is retried; `0` turns retries off. A non-idempotent command can't set more than `0` (`NWUI210`) |
| `Path` | `/api/fn/{id}` | The route, as for queries |
| `Invalidates` | none | Queries of the same contract to refetch after success, like `[Invalidates]` |

The method is part of the operation's signature. A command returns its result with status 200, or
`204 No Content` for `Task` and `ValueTask`. The browser sees it as `ServerVoid` in the
[command helpers](#use-it-in-components).

## Result types

The generator writes a JSON and a MessagePack codec for each argument and result type of the
operations it registers. They follow System.Text.Json's defaults, so the JSON is what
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
`[JsonExtensionData]`. For results of those types, register a
[JSON context](#bring-your-own-json-context). Command arguments always use the generated codecs.

Reading is strict and bounded: unknown JSON properties are skipped, a wrong token, a number out of
range or a missing non-nullable value is an error (`InvalidResponse` in the browser, `InvalidArgument`
on the server), and nesting deeper than 64 levels is refused.

## JSON or MessagePack

The browser chooses the format per contract, when it registers the client; JSON is the default:

```csharp
builder.Services.AddServerClient<IWeatherApi>();                          // JSON
builder.Services.AddServerClient<IWeatherApi>(o => o.UseMessagePack());   // MessagePack
```

The server answers each request in the format it asks for (`Accept: application/vnd.msgpack` for
MessagePack, JSON otherwise), from the same endpoint, and reads a command's body in the format of
its `Content-Type`. So a JSON client, `curl` and a MessagePack client can all call it, and switching
the client does not need a server change.

On the server, the format only decides how a server-rendered page carries its results
([transfer state](#send-the-result-with-the-page)). Use the browser's format:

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
  transfer state is fetched again rather than misread. Add properties at the end.
- A `DateTime` is a MessagePack timestamp, which is always UTC: a `Local` value is converted to UTC
  and an `Unspecified` one is taken as UTC when written, and both are read back with
  `DateTimeKind.Utc`. Use `DateTimeOffset` to keep an offset, or `DateOnly` for a day.

The `options => …` must be a lambda written at the call. The generator reads it to know which codecs
to write, so it calls at most one of `UseJson()`, `UseJson(context)` or `UseMessagePack()`, outside
any condition. Anything else is a build error (`NWUI208`). The lambda may also add
[client filters](#client-filters) (`o.UseMessagePack().AddFilter(new AuthHeaderFilter(GetToken))`):
their arguments are evaluated when the app starts, as long as they don't use `o`.

### Bring your own JSON context

To keep an existing `JsonSerializerContext`, or for result types the generated codecs don't support,
give it to both sides. It must declare (`[JsonSerializable]`) every result type of the contract:

```csharp
// Client
builder.Services.AddServerClient<IWeatherApi>(o => o.UseJson(ApiJson.Default));

// Server
builder.Services.AddServerService<IWeatherApi, WeatherStore>(
    options => options.AllowAnonymous().UseJson(ApiJson.Default));
```

The result types are then not checked by the generator, and the client's Wasm has System.Text.Json's
metadata for the context's types instead of generated codecs. A context keeps every type it declares,
so give it only the types the contract returns. Command bodies are still written by the generated
codecs.

## Build errors

| Diagnostic | Cause | Fix |
|---|---|---|
| `NWUI201` | The contract is not a top-level, non-generic, public or internal interface that inherits only `IServerContract`, has a member that is not a method, has overloads, or a method has both `[Query]` and `[Command]` | Keep only operation methods, with distinct names, and one kind each |
| `NWUI202` | A method's signature is not supported: its return type, an argument type, the `CancellationToken`, a validation attribute, an object or collection where only scalars go (query string, `DELETE`, path), or a query-string key used twice | Use the types in [Arguments](#arguments), or make the operation a `POST` command to send the value in the body |
| `NWUI203` | An operation ID is invalid or used twice | Use lower-case `a`–`z`, `0`–`9` separated by `.`, `-`, `_`, or drop the ID to get the default |
| `NWUI204` | A route is invalid, uses an unknown or unsupported argument, or is used twice for the same method | Name an argument of the method in `{…}`, of a path type |
| `NWUI206` | `AddServerClient<T>()`, `AddServerService<T, TImpl>()` or `ServerFunctionHost.Add<T, TImpl>()` names an invalid contract or implementation, registers a contract twice, or clashes with another contract's ID or route | Register each contract once; give each operation one owner |
| `NWUI207` | An argument or result type, or a type inside it, is not a [supported type](#result-types) | Use a supported type, or for results a [JSON context](#bring-your-own-json-context) |
| `NWUI208` | The options of `AddServerClient`, `AddServerService` or `ServerFunctionHost.Add` are not a lambda at the call, choose a format conditionally or more than once, or pass `o` to a method | Write `o => o.UseMessagePack()` at the call; filters may be created by helpers that don't take `o` |
| `NWUI209` | `[Invalidates]` names a method that does not exist, is not a `[Query]` or is a [streaming query](#streaming), a type that is not a contract, no query at all, or is on a query | Name queries with `nameof`; put `[Invalidates]` only on commands |
| `NWUI210` | `Retries` is below `-1`, or above `0` on a command that is not idempotent (a `POST` or `PATCH` without `Idempotent = true`) | Use `0` to turn retries off and a positive count only on queries and idempotent commands; make the command idempotent (`Method = ServerMethod.Put` or `Idempotent = true`) only if running it twice is safe |
| `NWUI211` | A method returns `IAsyncEnumerable<T>` but is not a `[Query]`, or is a streaming query with `Transfer = true` | Stream only from queries, and leave out `Transfer`: a stream is read in the browser, not sent with the page. See [Streaming](#streaming) |
| `NWUI212` | A caching option is invalid: `StaleTime`, `CacheTime` or `MaxAge` is negative, `HttpCache` is not an `HttpCacheMode`, `MaxAge` is set without `HttpCache`, a [stream](#streaming) sets a caching option, or `HttpCache = HttpCacheMode.Public` is on a contract whose `AddServerService` or `ServerFunctionHost.Add` options don't call `AllowAnonymous()`, or call `RequireAuthorization` or `Authorize` | Use zero or positive seconds; use `Private` for data that may be private to the caller. See [Caching](#caching) |
| `NWUI217` | `[BroadcastInvalidations]` is on a query, on a command without `[Invalidates]`, or doesn't name `InvalidationAudience.All`, `User` or `None` | Put it only on commands that invalidate queries, with one of the three audiences. See [Push to other browsers](#push-to-other-browsers) |

`NWUI205` (a result type missing from the contract's JSON context) no longer exists: contracts have no
context.

## Implement it on the server

The server registers each contract's implementation behind a guard: generated code that, for every
call, checks who may call it, validates the arguments, runs the [server filters](#server-filters)
and hides unexpected exceptions from the caller. ASP.NET Core apps register it with
`AddServerService` and map it with `MapServerFunctions()`. A NetWasm wasi:http component, which has
no ASP.NET Core, uses a [`ServerFunctionHost`](#netwasm-wasihttp). Both answer the same URLs with the
same responses and apply the same [request checks](#security-csrf-and-request-limits), so the
browser's client does not change with the host.

### ASP.NET Core

Register the implementation with `AddServerService` and map its endpoints with
`MapServerFunctions()`. With [server-side rendering](ssr.md), add the NetWasm.UI services and map
the root component, as the `--fullstack --ssr` template does:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous());
builder.Services.AddNetWasmUI();

var app = builder.Build();
app.MapServerFunctions();
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapNetWasmUI<AppRoot>();
app.Run();
```

`AddServerService` registers `WeatherStore` as a scoped service, and `IWeatherApi` as a guard in
front of it. Choose who may call the contract, exactly once:

- `options.AllowAnonymous()`: anyone.
- `options.RequireAuthorization()`: the default authorization policy (by default, a signed-in user).
- `options.RequireAuthorization("policy")`: a named policy.
- `options.Authorize(call => …)`: a callback that sees the call's user, operation and request
  headers (see [Authorization without ASP.NET Core](#authorization-without-aspnet-core)). Use
  `call.Operation.IsQuery` to allow reads to more callers than writes.

`MapServerFunctions()` maps one endpoint per operation of each contract registered with
`AddServerService`, with the operation's method, and nothing else: an interface in a referenced
assembly is never exposed on its own. Map the API fallback after it, so that an unknown API path is
a 404 and not the app's page.

#### Server renders call the guard

Server-rendered components get the guard (`IWeatherApi` from the request's services), not
`WeatherStore`. Their calls are authorized and validated like HTTP calls, with the request's user,
and run in the process: one read during a render is one call to `WeatherStore`, with no HTTP
request to itself.

With the `MapNetWasmUI(root, configure)` overload, pass the guard yourself:

```csharp
app.MapNetWasmUI(
    () => new AppRoot(),
    configure: (context, options) => options.Services = new Services()
        .Add(context.RequestServices.GetRequiredService<IWeatherApi>()));
```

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
  200 (or 204), in JSON or MessagePack as the request's `Accept` header asks, or an [error](#handle-errors)
  with its status and a `{"error":"…","message":"…"}` body. A route called with a method none of its
  operations has gets `405` with an `Allow` header that lists the route's methods (`GET, PUT, DELETE`).
  Any other path returns `null`, so the app serves its pages and files. Routes are matched against
  the request's absolute path; the host has no base path.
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

- `Operation` (its `Id`, `Route`, `Method`, `IsQuery`, `Idempotent`, `Invalidates`, `Parameters` and
  `ResultType`), `User`, `IsHttp`, `CancellationToken`, `GetRequestHeader(name)` (in a server render,
  the page request's headers when the host knows them), `Services` (the request's services on
  ASP.NET Core, `null` on `ServerFunctionHost`) and `Items`, a dictionary the filters of one call share.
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

In the client's `Program.cs`:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.Services.AddServerClient<INotesApi>();
```

Components `@inject INotesApi Api` and call `await Api.ListAsync(filter, ct)` or
`await Api.CreateAsync(note, ct)` the same way on both sides.

- Requests go under the app builder's `BaseUri` (the page's base URI in the browser). They are sent
  with the browser's `fetch` (see [Transport](#transport-fetch-in-the-browser)).
- Cancelling the token aborts the request.
- Queries and idempotent commands are [retried](#retries-and-idempotency) by default.
- Add headers or logging with [client filters](#client-filters).

### Transport: fetch in the browser

In the browser, the client sends its requests with NetWasm.Browser's `IFetchClient` (`Fetch.Default`),
which calls the browser's `fetch` directly. `HttpClient` is not in the Wasm unless your own code uses
it: that saves about 890 KB of Wasm, about 194 KB with Brotli
([benchmarks](benchmarks.md#fetch-transport)). `NwUi.ServerFunctions` depends on `NetWasm.Browser`, so
there is nothing to add. On .NET (server rendering, tests), where there is no `fetch`, the client uses
an `HttpClient`.

The client takes the first of these from the app's services:

| Registered | Requests go through | Base URI |
|---|---|---|
| `services.UseServerHttpClient(http)` | that `HttpClient`, in the browser too | its `BaseAddress`, else the app's `BaseUri` |
| An `IFetchClient` (`services.Add<IFetchClient>(…)`) | it | the app's `BaseUri` |
| Nothing (browser) | `Fetch.Default` | the app's `BaseUri` |
| Nothing (.NET) | a registered `HttpClient`, else one the app creates and disposes when it stops | its `BaseAddress`, else the app's `BaseUri` |

What `fetch` does for you, as the browser's `HttpClient` did before:

- **Cookies.** Requests use `credentials: "same-origin"`, so cookie authentication and the
  [realtime](#push-to-other-browsers) connection work on the app's own origin.
- **HTTP cache.** Requests use the default cache mode, so the browser revalidates
  [cached queries](#http-caching) with `If-None-Match` and turns a `304` into the result it kept.
- **Streaming.** Response bodies are read as `fetch` delivers them, so [streams](#streaming) arrive
  item by item.

What is different from `HttpClient`:

- **No timeout of its own.** `HttpClient` gave up after 100 seconds; `fetch` waits until the browser
  or the network gives up. Pass a token from a `CancellationTokenSource` with `CancelAfter` when a
  call needs a deadline. A network failure is still `Unavailable` and is retried.
- **No `HttpMessageHandler`s.** Move what a handler did to a [client filter](#client-filters): it
  sees the operation, can set headers on every try (`context.SetHeader("Authorization", …)`), and
  runs around retries. A handler that can't be a filter keeps working with `UseServerHttpClient`:

```csharp
var builder = NetWasmApp.CreateBuilder();
// Only when the calls must go through HttpClient's handlers: brings HttpClient back into the Wasm.
builder.Services.UseServerHttpClient(new HttpClient(new MyHandler()) { BaseAddress = new Uri(origin + "/") });
builder.Services.AddServerClient<INotesApi>();
```

`UseServerHttpClient` costs nothing in apps that don't call it: the trimmer removes it and
`HttpClient` with it. To send through your own fetch wrapper, or a fake in tests, register an
`IFetchClient`, or construct a client with `new ServerClient(fetch, baseUri)`.

## Retries and idempotency

Networks drop requests, and a server that is restarting answers 502–504 for a moment. The browser
sends a call again when that happens and it is safe to do so: for a query, and for a command that is
idempotent (running it twice has the same effect as once). Other commands are never sent twice, since
the server may already have run them.

### What is retried

On by default, through the built-in `ServerRetryFilter` (a [client filter](#client-filters)):

| Operation | Retried? | Default |
|---|---|---|
| `[Query]` | Yes | 2 retries, 3 tries in all |
| `[Command]` with `Method = Put` or `Delete`, or `Idempotent = true` | Yes, with an idempotency key | 2 retries |
| Any other command (no attribute, `Post`, `Patch`) | Never | – |

A call is retried only when it failed with:

- `Unavailable`: the network failed, the request timed out (`HttpClient.Timeout`, on .NET), or a proxy or
  the server answered 502, 503 or 504, or another 5xx without the `NwUi-Contract` header (a server or
  proxy that is not the server function endpoint).
- `InProgress`: the server is still running the same idempotent command (see below).

It is never retried after `InvalidArgument`, `Unauthenticated`, `Forbidden`, `NotFound`, `Conflict`,
`ContractMismatch`, `Failed` (the implementation threw), `InvalidResponse` or a cancellation of your
token. The last error reaches the caller when the retries are used up.

### Backoff

Retry *n* waits a random time between half and all of `min(MaxDelay, BaseDelay × 2^(n-1))`, so many
browsers that lost the same server don't come back at the same moment. With the defaults
(`BaseDelay` 200 ms, `MaxDelay` 2 s):

| Try | Waits before it |
|---|---|
| 1 | – |
| 2 (retry 1) | 100–200 ms |
| 3 (retry 2) | 200–400 ms |
| more, with `MaxRetries` above 2 | 400–800 ms, 800–1600 ms, then 1–2 s each |

A `Retry-After` header in seconds (with 502–504, or with `InProgress`, which sends `Retry-After: 1`)
replaces the computed wait. One longer than `MaxRetryAfter` (10 s) is not waited for: the error
reaches the caller at once, with the header's value in `ServerFunctionException.RetryAfter`.
Cancelling the call's token stops the wait.

### Change the policy

Per operation, with `Retries` (`-1`, the default, uses the filter's `MaxRetries`):

```csharp
public interface IStockApi : IServerContract
{
    [Query(Retries = 0)]                                    // never retried: show the error at once
    Task<decimal> PriceAsync(string symbol, CancellationToken cancellationToken);

    [Command(Method = ServerMethod.Put, Retries = 5)]       // idempotent, up to 5 retries
    Task SaveWatchAsync(int id, CancellationToken cancellationToken);

    [Command(Idempotent = true, Retries = 0)]               // deduped by key, but never sent twice
    Task NotifyAsync(int id, CancellationToken cancellationToken);
}
```

Per contract, when the browser registers it:

```csharp
builder.Services.AddServerClient<INotesApi>(o => o.UseRetries(new ServerRetryFilter
{
    MaxRetries = 4,
    BaseDelay = TimeSpan.FromMilliseconds(500),
    MaxDelay = TimeSpan.FromSeconds(5),
}));

builder.Services.AddServerClient<IStockApi>(o => o.UseRetries(null));    // no retries for this contract
```

`ServerClient` created by hand (`new ServerClient(http, baseUri)`) uses `ServerRetryFilter.Default`;
pass a filter list (`new ServerClient(http, baseUri, [])`) to choose.

### Idempotency keys

A retried command may already have run: the response, not the request, may be what got lost. So the
browser sends each call of an idempotent command with a new random key, in the
`NwUi-Idempotency-Key` header, and sends the same key with each retry of that call. The server
remembers the keys it has seen and runs the command once per key:

1. **First request with a key.** The server claims the key and runs the command. When the response's
   status is below 500 (a result, or an error such as `Conflict` or `NotFound`), it stores the status,
   content type and body under the key. A 5xx is not stored: the key is released, so a retry runs
   the command again.
2. **The same key again, after the first finished.** The server does not run the command. It sends
   the stored response again, with `NwUi-Idempotent-Replay: true`. So a `PUT` whose response was lost
   gets the result of its first run, not a false `Conflict` from the version it already wrote.
3. **The same key while the first is still running.** The server answers 409 with
   `{"error":"InProgress"}` and `Retry-After: 1`. The browser retries after a second and then gets
   the stored result. `InProgress` is told apart from `Conflict` and `ContractMismatch` by the error
   in the body, so it never looks like either.
4. **The same key with other arguments.** Refused with 400 `InvalidArgument`: a key belongs to one
   request. The server compares a hash of the route values, query string and body.

A key is 1 to 128 printable ASCII characters (`!` to `~`); anything else is 400 `InvalidArgument`. A
request without a key, from `curl` or a hand-written client, runs as before. Queries and
non-idempotent commands ignore the header.

Keys are scoped per user and operation: the store's key is the caller's `NameIdentifier` claim (or,
when there is none, the name of an authenticated user; anonymous callers share one scope), the
operation ID and the key. One user can't replay another user's response by sending their key.

Calls from a server render run in the process, have no key, and are not deduped.

### The idempotency store

The server keeps keys in an `IServerIdempotencyStore`. The default, `InMemoryServerIdempotencyStore`,
keeps them in memory for 10 minutes and at most 10,000 at a time; when it is full, new keys are not
remembered (the command still runs) until old ones expire.

| Host | Default | Change it |
|---|---|---|
| ASP.NET Core | A singleton `InMemoryServerIdempotencyStore`, added by `AddServerService` | `builder.Services.AddSingleton<IServerIdempotencyStore>(new InMemoryServerIdempotencyStore(TimeSpan.FromMinutes(30)))`, registered before or after `AddServerService` |
| `ServerFunctionHost` | `host.IdempotencyStore = new InMemoryServerIdempotencyStore()` | Set `IdempotencyStore` before the first request; `null` turns deduplication off |

The memory store works for **one server instance**. Behind a load balancer, a retry can reach
another instance that has never seen the key and runs the command again. `wasmtime serve` runs a
static `ServerFunctionHost` once per instance (it creates instances as requests come in), so there,
too, the memory store dedupes only retries that reach the same instance. For several instances, use
[Redis](#redis) or [your own store](#your-own-store).

A store that throws from `TryBeginAsync`, for example because it is unreachable, fails the call
(`Failed`) before the command runs. So while a shared store is down, idempotent commands fail;
queries and other commands work.

#### Redis

Add `NwUi.ServerFunctions.Redis` to an ASP.NET Core server, on every instance:

```csharp
builder.Services.AddSingleton<IConnectionMultiplexer>(
    ConnectionMultiplexer.Connect("redis:6379,abortConnect=false"));
builder.Services.AddRedisIdempotencyStore();
```

`AddRedisIdempotencyStore()` uses the `IConnectionMultiplexer` the app has registered, so it can share
one connection with [realtime events](realtime.md#redis). `AddRedisIdempotencyStore("redis:6379")`
opens its own. Call it before or after `AddServerService`.

| Option | Default | |
|---|---|---|
| `TimeToLive` | 10 minutes | How long a response is kept for retries, and how long a running command holds its key. Make it longer than your slowest command |
| `KeyPrefix` | `nwui:` | Starts every key. Give apps that share a Redis server different prefixes |

- **Stored responses are not encrypted.** They hold what the command returned to its user, so treat
  the Redis server as you treat your database. User IDs and client keys are stored as a hash only.
- **Use a Redis that doesn't evict keys early.** With an `allkeys-*` eviction policy, or after a
  failover that lost the latest writes, a retry can run its command again.
- It needs StackExchange.Redis 2.13.26 or later; 3.x works too. Redis Cluster works: each call
  uses one key.

#### Your own store

Implement `IServerIdempotencyStore`, for example on a database table:

```csharp
public interface IServerIdempotencyStore
{
    // Claims the key for this request: ServerIdempotencyClaim.Claimed(token). If another request has it:
    // ServerIdempotencyClaim.Existing(entry), whose Response is null while that request is still running.
    ValueTask<ServerIdempotencyClaim> TryBeginAsync(ServerIdempotencyKey key, long fingerprint, CancellationToken cancellationToken);

    // Stores the response of the request that claimed the key, if token is still the key's claim.
    ValueTask CompleteAsync(ServerIdempotencyKey key, string token, ServerStoredResponse response, CancellationToken cancellationToken);

    // Forgets the key, if token is still its claim: the request failed (5xx) or was cancelled, so a retry runs the command again.
    ValueTask ReleaseAsync(ServerIdempotencyKey key, string token, CancellationToken cancellationToken);
}
```

`IDistributedCache` can't be used for this: it has no way to set a key only if it is missing, or to change
it only if the token matches, so two servers could both run the command.

A store must do four things:

1. **Claim atomically.** Of several requests with a new key, one gets it: `SET key value NX` in Redis,
   an `INSERT` that fails on a duplicate in SQL.
2. **Give each claim its own token**, unique across all servers, such as
   `Guid.NewGuid().ToString("N")`, and store it with the key.
3. **Expire claims**, so a server that crashes mid-request doesn't hold the key forever. Use a time
   longer than your slowest command.
4. **Compare the token and change the key in one atomic step** in `CompleteAsync` and
   `ReleaseAsync`, and do nothing when the token isn't the current one: a Lua script in Redis,
   `UPDATE … WHERE Key = @key AND Token = @token` in SQL.

The token is for a command that outlives its claim. The claim expires, a retry claims the key again,
and then the first request ends. Without the token it would delete or overwrite the retry's claim,
and a third try could run the command once more.

## Client filters

A client filter runs around each call the browser sends, at the level of the operation rather than
of the HTTP request: it sees which operation is called (its ID, whether it is a query, idempotent,
its retries), the idempotency key, and the result or the exception. Use one to add an
authentication header, log or time calls, or answer calls in a test without a server. Retries are
the built-in one, `ServerRetryFilter`.

From [the retry tests](../tests/NetWasm.UI.ServerFunctions.Tests/ServerRetryTests.cs):

```csharp
public sealed class AuthHeaderFilter(Func<string> token) : IServerClientFilter
{
    public Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
    {
        context.SetHeader("Authorization", "Bearer " + token());
        return next(context);
    }
}
```

```csharp
builder.Services.AddServerClient<INotesApi>(o => o.AddFilter(new AuthHeaderFilter(() => tokens.Current)));
```

### Send the app's version with each call

This one tells the server which [version of the app](deployment.md#name-your-versions) calls, for its log, and looks for a new
version when an operation has changed:

```csharp
public sealed class VersionFilter : IServerClientFilter
{
    public async Task SendAsync(ServerRequestContext context, ServerClientDelegate next)
    {
        context.SetHeader("X-App-Version", AppVersion.Name ?? "development");
        try
        {
            await next(context);
        }
        catch (ServerFunctionException e) when (e.Error == ServerFunctionError.ContractMismatch)
        {
            await AppVersion.CheckAsync();      // sets UpdateAvailable, for a notice
            throw;
        }
    }
}
```

The browser sends the header, so don't decide with it what a caller may do. An API on another origin must allow it (CORS).

### What a filter can do

What a filter sees and can do, through `ServerRequestContext`:

- `Operation`, `Path` (relative to the base URI, with the arguments filled in), `IdempotencyKey`
  (`null` unless the operation is an idempotent command), `CancellationToken`, and `Items`, a
  dictionary the filters of one call share.
- `SetHeader(name, value)` sends a header with every following try, replacing an earlier value.
- `await next(context)` runs the following filters and sends the request. Afterwards `Result` holds
  the result (`null` for a command without one). Failures are `ServerFunctionException`s; catch them
  around `next` to log or map them.
- Setting `Result` and returning without calling `next` answers the call without the server: a mock,
  or a cached value. `Result` is an `object`; a value that isn't the operation's result type fails the
  call with `InvalidCastException`. Returning without either fails the call with
  `InvalidOperationException`.
- Calling `next` again retries. `Attempt` is the try's number (0 for the first), which the retry
  filter increases before each retry.

Order: the retry filter runs first, then the filters of `AddFilter` in the order they were added, so
they see (and add headers to) every try. `UseRetries(…)` replaces the retry filter wherever it is
called in the lambda. With `NwUi.Data`, the generated [invalidation](#invalidation) runs outside all of
them, once, after the last try succeeded. Filters belong to the contract's registration: each
`AddServerClient<T>()` has its own, so register the filter on each contract that needs it.

Each call allocates one `ServerRequestContext`, with or without filters (its headers and `Items` only
when used), plus the key of an idempotent command. A contract without filters
(`o => o.UseRetries(null)` and no `AddFilter`) sends it directly, without the pipeline; the default
retry filter allocates nothing else until a call fails. A filter that only passes the call on can
return `next(context)` without `async`, as `AuthHeaderFilter` does.

The retry filter is in the Wasm only when a contract registered in the browser has a query or an
idempotent command with retries: the generator references it only then. A contract whose operations
all have `Retries = 0`, or that only has `POST` commands, leaves it out (about 6,200 bytes raw, 1,600
Brotli). The idempotency key code is in the Wasm only when a contract has an idempotent command.

Filters run only in the browser. A server render calls the implementation in the process, through
the [server filters](#server-filters).

## Use it in components

When the project that declares the contract also references `NwUi.Data`, the generator adds helpers to
each contract, in a static `…Queries` class next to it (`INotesApi` → `NotesApiQueries`). The `Async` suffix is dropped
from their names:

| Helper | For | Returns |
|---|---|---|
| `Api.ListQuery(filter)` | Each `[Query]` | A shared `Query<T>`, read while building a component. See [Shared queries](data.md) |
| `Api.ListRequest(filter)` | Each `[Query]` | The `QueryRequest<T>`, to compose with `Query.Create(() => …)` |
| `Api.CreateCommand()` | Each command | A `Command<TArgs, TResult>` that tracks `Pending`, `Error` and `Result` |

A command helper takes the command's arguments as one value: the argument itself
(`Command<EditNote, Note>`), a tuple for several (`Command<(int id, EditNote note), Note>`), or none
(`Command<ServerVoid>`). A command that returns `Task` has the result `ServerVoid`.

From [samples/Ssr/Ssr.App/Pages/QuotesPage.nwui](../samples/Ssr/Ssr.App/Pages/QuotesPage.nwui):

```razor
<form id="add-quote" @onsubmit="() => _ = AddAsync()">
    <input id="quote-text" @bind="text" />
    <button disabled="@add.Pending">Add</button>
    @if (add.Error != null) {
        <p class="error">@add.Error!.Message</p>
    }
</form>

@using NetWasm.UI.Data
@using NetWasm.UI.ServerFunctions
@inject IQuoteApi Api

@code {
    private Query<string[]> quotes = null!;
    private Command<NewQuote, ServerVoid> add = null!;
    private readonly Signal<string> text = new("");

    partial void OnInit()
    {
        quotes = Api.GetQuotesQuery();
        add = Api.AddCommand();
    }

    private async Task AddAsync()
    {
        if (await add.RunAsync(new NewQuote(text.Value)))
        {
            text.Value = "";
        }
    }
}
```

`RunAsync` returns `true` when the command succeeded. It does not throw: a failed call's
`ServerFunctionException` (or a cancellation) is in `Error`, for the form to show. See
[Commands](data.md#commands) for the details.

## Invalidation

A command usually makes some query results stale. Say which ones on the command, and the browser
loads them again after the command succeeds:

```csharp
// Queries of the same contract, by method name:
[Invalidates(nameof(ListAsync), nameof(GetAsync))]
[Command(Method = ServerMethod.Put, Invalidates = [nameof(ListAsync), nameof(GetAsync)])]   // the same

// A query of another contract:
[Invalidates(typeof(IStockApi), nameof(IStockApi.LevelAsync))]

// Every query of another contract:
[Invalidates(typeof(IWeatherApi))]
```

`[Invalidates]` is repeatable, and all forms can be combined. The generator resolves the names at
build time into operation IDs (`notes-api.list`, `weather.forecast`), which are all the browser
gets: the client does not reference the other contract's proxy or codecs. A name that is not a method
of the contract, or a method that is not a `[Query]`, is a build error (`NWUI209`).

What happens in the browser:

1. The command's call succeeds (status 200 or 204). A failed or cancelled call invalidates nothing.
2. Before the caller's `await` returns, each invalidated operation is invalidated in the app's
   `QueryClient`, with **every** argument: `ListAsync(new NoteFilter())` and
   `ListAsync(new NoteFilter { Kind = NoteKind.Todo })` both load again.
3. Each active shared query of those operations (one that a component on screen reads) loads again.
   Its readers keep showing the current value meanwhile, and a load already running is cancelled and
   started again, so the result can't predate the command.
4. When the new result arrives, the components that read it render again.

It works for calls through the interface (`await Api.CreateAsync(…)`) and through the command helpers
alike. It needs `NwUi.Data` in the shared project and `AddQueries()` in the browser; without them,
`[Invalidates]` changes nothing. Invalidating a contract the browser never registered, or a query
that nobody reads, does nothing. A server render never invalidates: each render reads fresh data.

For anything else, invalidate in code with the `QueryClient` (see [Invalidation](data.md#invalidation)):

```csharp
queries.Invalidate(NotesApiQueries.ListRequest(api, filter).Key);   // one key
queries.Invalidate(NotesApiOperations.ListAsync.Id);                // every key of an operation
```

### Recipe: refresh queries of other contracts

An order changes the stock levels and the dashboard's totals, which other contracts read:

```csharp
public interface IOrdersApi : IServerContract
{
    [Invalidates(nameof(ListAsync))]
    [Invalidates(typeof(IStockApi), nameof(IStockApi.LevelAsync))]
    [Invalidates(typeof(IDashboardApi))]
    Task<OrderDto> CreateAsync(CreateOrder order, CancellationToken ct);

    [Query]
    Task<OrderDto[]> ListAsync(OrderFilter filter, CancellationToken ct);
}
```

The shared project that declares `IOrdersApi` must see `IStockApi` and `IDashboardApi`, since
`typeof` and `nameof` name them. If they live in a project that can't be referenced, invalidate by ID
in code instead: `queries.Invalidate("stock-api.level")`.

### Push to other browsers

`[Invalidates]` refreshes the app that ran the command. With `NwUi.ServerFunctions.Realtime` (and
`NwUi.ServerFunctions.Realtime.AspNetCore` on the server), the server also pushes the invalidated
operation IDs to the other browser apps over the [realtime](realtime.md) connection, so another
user's open list loads again. Only IDs are sent, never data. Setup, the step-by-step behavior and
the per-reader Hold mode for edit forms are in [Push invalidation from the server](data.md#push-invalidation-from-the-server).

```csharp
// Server
builder.Services.AddRealtime(o => o.RequireAuthorization().PartitionBy(http => http.User.FindFirst("tenant")?.Value));
builder.Services.AddServerInvalidation();

// Browser
builder.Services.AddRealtime();
builder.AddServerInvalidation();
```

Every successful command with `[Invalidates]` is pushed to all connections in the caller's partition,
except the caller's own. `[BroadcastInvalidations]` changes that for one command:

| Attribute | Pushed to |
|---|---|
| (none) or `[BroadcastInvalidations(InvalidationAudience.All)]` | Every other connection in the partition |
| `[BroadcastInvalidations(InvalidationAudience.User)]` | The calling user's other connections (tabs, devices) |
| `[BroadcastInvalidations(InvalidationAudience.None)]` | Nobody: only the calling app refreshes |

The push happens after the command succeeded; a failure to publish is logged (category
`NetWasm.UI.ServerFunctions.Realtime`) and doesn't fail the command. Commands that throw push nothing.

Data can also change outside a command: a background job, a webhook, an import. Inject
`IServerInvalidator` and push the operation, or one key built with the generated `…Key` helper (in the
shared project's `…Queries` class, so client and server build the same key):

```csharp
public sealed class OrderImport(IServerInvalidator invalidator)
{
    public async Task RunAsync(string tenant, int changedOrder, CancellationToken ct)
    {
        // ... import ...

        // No request here: name the partition.
        var tenantApps = invalidator.InPartition(tenant);
        await tenantApps.InvalidateAsync(OrdersApiOperations.ListAsync.Id, cancellationToken: ct);
        await tenantApps.InvalidateAsync(OrdersApiQueries.GetKey(changedOrder), cancellationToken: ct);
    }
}
```

In a request (a server filter, an endpoint), `InvalidateAsync` publishes to the request's partition.
Outside one, with partitions configured, use `InPartition(…)` or `to: Audience.Partition(…)`; without
partitions, `Audience.All` reaches every connection. A key carries the query's arguments: push it only
to users who may know them.

## Optimistic concurrency (409 Conflict)

Two users who edit the same record must not overwrite each other's changes silently. Send the version
the client read with the change, and let the implementation refuse it when the stored version has
moved on, with `ServerConflictException`. The browser gets `ServerFunctionError.Conflict` (409),
which is never retried. From the
[test implementation](../tests/NetWasm.UI.ServerFunctions.Tests/Contracts.cs):

```csharp
public Task<Note> UpdateAsync(int id, EditNote note, CancellationToken cancellationToken)
{
    lock (notes)
    {
        if (!notes.TryGetValue(id, out var current))
        {
            throw new ServerFunctionException(ServerFunctionError.NotFound, "No such note.");
        }

        if (current.Version != note.Version)
        {
            throw new ServerConflictException("Someone else changed this note. Reload it to see their changes.");
        }

        var updated = current with { Text = note.Text, Kind = note.Kind, Version = current.Version + 1 };
        notes[id] = updated;
        return Task.FromResult(updated);
    }
}
```

With a database, use its row version (a `rowversion` column or an `xmin` concurrency token) as the
version field, and turn its concurrency exception into `ServerConflictException`. The message is
sent to the client, so keep it free of data the user may not see.

### Recipe: an edit form with a conflict banner

The form edits a copy of the note and sends the version it was loaded with. On a conflict it shows a
banner with the other user's change one click away; `UpdateAsync` invalidates `GetAsync`, so after a
successful save the form's query already holds the new version:

```razor
<section>
    @if (note.Latest != null) {
        <form @onsubmit="() => _ = SaveAsync()">
            <input @bind="text" />
            <button disabled="@save.Pending">Save</button>
        </form>
    }
    @if (save.Error is ServerConflictException) {
        <p class="conflict">
            @save.Error!.Message
            <button @onclick="Reload">Reload</button>
        </p>
    } else if (save.Error != null) {
        <p class="error">@save.Error!.Message</p>
    }
</section>

@using NetWasm.UI.Data
@using NetWasm.UI.ServerFunctions
@inject INotesApi Api

@prop int Id;

@code {
    private Query<Note?> note = null!;
    private Command<(int id, EditNote note), Note> save = null!;
    private readonly Signal<string> text = new("");

    partial void OnInit()
    {
        note = Query.Create(() => Api.GetRequest(Id.Value));
        save = Api.UpdateCommand();
    }

    private async Task SaveAsync()
    {
        if (note.Latest is not { } current)
        {
            return;
        }

        await save.RunAsync((current.Id, new EditNote(text.Value, current.Kind, current.Version)));
    }

    // Load the other user's version; the next save sends its version.
    private void Reload()
    {
        save.Reset();
        note.Refetch();
    }
}
```

This works without any push channel: a conflict is found when the user saves. Copy the loaded text
into `text` when the note loads (for example in an `Effect` on `note.Latest`) if the form should start
with it. To tell the user while they edit, before they save, add `NwUi.ServerFunctions.Realtime` and
hold the form's query: see [Recipe: an edit form that doesn't change under the user](data.md#recipe-an-edit-form-that-doesnt-change-under-the-user).

## Streaming

A `[Query]` that returns `IAsyncEnumerable<T>` is a **streaming query**. The server sends each item as
soon as it is produced, and the browser hands it to your `await foreach` as soon as it arrives,
instead of waiting for the whole list. Use one when:

- the first results are useful before the last ones exist: search results, a long report computed row
  by row, log lines, the progress of a job;
- the full result is too big to build in memory at once on the server, or to wait for;
- each item takes noticeable time (a call to another service, a slow database page).

Keep a normal `Task<T[]>` query when the result is small and fast: it can be shared, transferred with
the page and refetched by `NwUi.Data`, which a stream can't (see [What a stream can't do](#what-a-stream-cant-do)).

### Declare it

The method returns `IAsyncEnumerable<T>` (no `Task`) and takes a `CancellationToken` like every
operation. Arguments follow the rules of any query: scalars, enums and flat objects in the query
string. The item type is any [supported result type](#result-types), and gets a codec like any result.
From [samples/Ssr/Ssr.App/Quotes.cs](../samples/Ssr/Ssr.App/Quotes.cs):

```csharp
public interface IQuoteApi : IServerContract
{
    // GET /api/fn/quotes.stream.v1: the quotes one at a time.
    [Query("quotes.stream.v1")]
    IAsyncEnumerable<string> StreamQuotesAsync(CancellationToken ct);
}
```

### Implement it on the server

Write an async iterator. Mark the token `[EnumeratorCancellation]`, and pass it to everything you
await, so the work stops when the browser stops reading:

```csharp
public sealed class QuoteStore : IQuoteApi
{
    public async IAsyncEnumerable<string> StreamQuotesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var quote in Current())
        {
            await Task.Delay(400, ct);   // stands for real work: a query, a call to another service
            yield return quote;
        }
    }
}
```

Register it like any contract (`AddServerService<IQuoteApi, QuoteStore>()` or
`ServerFunctionHost.Add<IQuoteApi, QuoteStore>()`): nothing else changes. The guard authorizes and
validates the arguments before the iterator starts, and [server filters](#server-filters) run.

### Read it in the browser

`await foreach` over the contract method. Each item arrives as the server sends it. From
[samples/Ssr/Ssr.App/Pages/QuotesPage.nwui](../samples/Ssr/Ssr.App/Pages/QuotesPage.nwui):

```razor
@inject IQuoteApi Api

<button id="stream" @onclick="() => _ = StreamAsync()" disabled="@streaming.Value">Stream the quotes</button>
<p>@status.Value</p>
<ul>
    @foreach (var q in streamed.Value) {
        <li>@q</li>
    }
</ul>

@code {
    private readonly Signal<string[]> streamed = new(new string[0]);
    private readonly Signal<bool> streaming = new(false);
    private readonly Signal<string> status = new("");

    private async Task StreamAsync()
    {
        streamed.Value = new string[0];
        streaming.Value = true;
        status.Value = "Streaming…";
        try
        {
            await foreach (var quote in Api.StreamQuotesAsync(default))
            {
                streamed.Value = [.. streamed.Value, quote];   // the list grows as quotes arrive
            }

            status.Value = "Done";
        }
        catch (ServerFunctionException e)
        {
            status.Value = "Failed: " + e.Message;
        }
        finally
        {
            streaming.Value = false;
        }
    }
}
```

To stop early, `break` out of the loop, or pass a token and cancel it (for example when the component
is disposed): `await foreach (var q in Api.StreamQuotesAsync(token))`. `NwUi.Data` has no stream helper
yet; keep the items in a signal as above.

### What happens, step by step

1. The browser sends `GET` with `Accept: application/x-ndjson` (JSON) or `Accept: application/vnd.msgpack`
   (MessagePack) and the contract signature, and reads the response as it arrives
   (`HttpCompletionOption.ResponseHeadersRead`). A stream has no idempotency key: it is a query.
2. The server checks the signature, authorizes, validates the arguments, runs the server filters and
   waits for the **first item**. Any error up to there is a normal [error response](#handle-errors) with its
   status code (`400`, `403`, `404`, `503`, …), exactly as for any other call.
3. With the first item, the response starts (`200`, `Cache-Control: no-store`,
   `X-Accel-Buffering: no`). From then on the body is a sequence of frames:

   | Frame | JSON (`application/x-ndjson`, one object per line) | MessagePack (a sequence of arrays) |
   |---|---|---|
   | An item | `{"item":…}` | `[0, …]` |
   | An error | `{"error":"Failed","message":"…"}` | `[1, "Failed", "…"]` |
   | The end | `{"end":true}` | `[2]` |

   The server sends what it has written whenever the iterator has to wait for the next item, and at
   least every 16 KB, so items that are ready at once share a network write and a slow item is never
   held back.
4. An exception in the iterator after the first item becomes an error frame: a
   `ServerFunctionException` keeps its error and message, anything else is `Failed` with a fixed
   message (and goes to the server's log, as for other calls). The browser's `await foreach` throws
   `ServerFunctionException` with that error, after the items before it.
5. The end frame ends the loop. A response that stops without it (a crashed server, a proxy that cut
   it off) throws `InvalidResponse` ("ended early") instead of looking like a shorter list. A broken
   connection throws `Unavailable`.
6. Leaving the loop (`break`, an exception in your loop body, or the token) disposes the response,
   which ends the HTTP request. The server's `ct` is canceled when its host notices that the client
   went away (see the host notes below), and the iterator stops at its next `await`.

### Retries

A stream is retried like any query (by the [retry filter](#retries-and-idempotency), with the same
backoff and `Retries` setting), **but only before its first item arrives**: an unreachable server,
`502`/`503`/`504`, or a connection that broke before any item. Once an item has reached your
`await foreach`, the call is never sent again, because the items you already have would come twice. A
connection lost after that throws `Unavailable` and it is up to the app to call again (for example
from the last item it has).

That follows from where the filters sit. [Client filters](#client-filters) run around the call until
the first item has arrived: `await next(context)` returns then, with `context.HasResult` set to
`true` (also for an empty stream, once its end has arrived), and the items after it are read by your
loop, outside the filters. So no filter can send the call again once items have reached you. A
filter that wants to know whether a stream has started checks `context.Operation.IsStream &&
context.HasResult` after `next` returns. `context.Operation.IsStream` tells a filter that `Result` is the
live item stream (an `IAsyncEnumerable<T>` that can be read once and owns the HTTP response) rather
than a value: a filter must not cache, buffer or replay it.

### On the server

- **Server filters** run once per call, before the first item: `await next()` returns when the
  implementation has returned its `IAsyncEnumerable`, not when the last item is sent. A filter that
  times calls measures the start of the stream.
- **During server rendering**, a component that calls the stream gets the implementation's items in
  the process, through the guard (authorization runs on the first `MoveNextAsync`), with no HTTP and
  no frames. A stream is never [transferred with the page](#send-the-result-with-the-page): call it
  from the browser after hydration, as the sample's button does.
- **ASP.NET Core** writes each batch with `Response.BodyWriter.FlushAsync` and turns off response
  buffering for the call (`IHttpResponseBodyFeature.DisableBuffering`), which also stops the response
  compression middleware from holding items back. `ct` is `HttpContext.RequestAborted`.
- **NetWasm wasi:http** (`ServerFunctionHost`) answers a stream with a response whose body is written
  while `Handle` has already returned: `TryHandleAsync` returns as soon as the first item is ready,
  and the rest follows through `wasmtime serve`. Keep `using var _ = request;` in `Handle` as for any
  call: the arguments are read before the response starts. If `wasmtime` drops the response body
  (the client went away), `ct` is canceled; otherwise the iterator finishes and its remaining items
  are discarded. The response holds at most 64 KB that the client has not read yet; the iterator
  waits beyond that.
- **Proxies.** `X-Accel-Buffering: no` tells nginx not to buffer the response. Other proxies or CDNs
  in front of the app may buffer responses until they end, which turns a stream into one late
  response (still correct, just not incremental): turn buffering off for `/api/fn/` there.

### In the browser

The client reads `fetch` response bodies as they arrive, so items reach `await foreach`
as the server sends them, with no JavaScript of your own. This was checked in Chromium, Firefox and
WebKit (Safari): with the server writing a line every 700 ms, Chromium handed the app chunks at
about 45, 741, 1,451 and 2,155 ms. A NetWasm.UI browser test checks it end to end on both hosts.

### What a stream can't do

These are build errors (`NWUI211`), or the rules of `[Invalidates]` (`NWUI209`):

- A **command** can't stream: only a `[Query]` may return `IAsyncEnumerable<T>`.
- A stream can't set `Transfer = true`: there is no single result to send with the page.
- `[Invalidates]` can't name a stream: it has no shared result to load again.
- The method must take a `CancellationToken` (`NWUI202` otherwise), as every operation does.

## Caching

Two caches can keep a query's result, and they are set on the same `[Query]`:

- **The client cache** (`StaleTime`, `CacheTime`) keeps the *result* in the browser's memory, in
  `NwUi.Data`, after the last component that read it is gone. Coming back to a page shows it at once.
- **HTTP caching** (`HttpCache`, `MaxAge`) lets the browser's HTTP cache, and with `Public` a CDN or
  proxy, keep the *response*, and lets the server answer `304 Not Modified` when it has not changed.

Both are off by default: every result is loaded again when needed, and every response says
`Cache-Control: no-store`. An app that sets none of these options is the same size as before.

```csharp
public interface ICatalogApi : IServerContract
{
    // Kept in the browser for 5 minutes after the last reader; no request within 30 seconds.
    [Query(StaleTime = 30, CacheTime = 300)]
    Task<Product[]> ListAsync(string category, CancellationToken cancellationToken);

    // Same for everyone: browsers and CDNs may keep it for a minute.
    [Query(HttpCache = HttpCacheMode.Public, MaxAge = 60)]
    Task<Price[]> PricesAsync(CancellationToken cancellationToken);

    // Per user: only the user's browser may keep it, and it asks the server each time (cheap 304s).
    [Query(HttpCache = HttpCacheMode.Private, StaleTime = 10, CacheTime = 120)]
    Task<Order[]> MyOrdersAsync(CancellationToken cancellationToken);
}
```

| Option | Unit | Default | Meaning |
|---|---|---|---|
| `StaleTime` | seconds | `0` | How long a loaded result is fresh: a reader that comes back within it gets the kept result without a request |
| `CacheTime` | seconds | `0` | How long a result is kept in the browser after its last reader left. `0` drops it at once |
| `HttpCache` | `HttpCacheMode` | `None` | `Private` or `Public`: send `Cache-Control` and an `ETag` instead of `no-store` |
| `MaxAge` | seconds | `0` | The `max-age` of the response. Needs `HttpCache` |

All are build errors (`NWUI212`) when negative, and on a [stream](#streaming).

### The client cache

`StaleTime` and `CacheTime` go into every `XQuery(...)` and `XRequest(...)` of the operation, as a
`QueryCache` the generator creates once. How the timers, stale-while-revalidate, invalidation and
`QueryClient.Clear()` work is described in [Shared queries: Caching](data.md#caching). In short:

1. The last component that reads `ListQuery("tea")` is removed: the result is kept for 300 seconds.
2. A component reads it again within 30 seconds of its load: it shows the result, with no request.
3. Later than that: it shows the result at once and loads it again in the background.
4. After 300 seconds without a reader, it is dropped.

Override it for one read by copying the request:

```csharp
// Always load this one: no cache.
orders = Query.Create(Api.MyOrdersRequest() with { Cache = null });
```

Server renders ignore the client cache. Call `QueryClient.Clear()` (get it with `Inject<QueryClient>()`)
when the user signs in or out, so no kept result of another user is shown.

### HTTP caching

With `HttpCache`, a successful query response carries:

- `Cache-Control: private, max-age=N` or `public, max-age=N`. Without `MaxAge` it is `max-age=0`: a
  cache may keep the response but must ask the server before using it.
- `ETag: "…"`, a strong tag: a 128-bit hash of the encoded body. The same result gives the same tag;
  JSON and MessagePack responses have different tags.
- `Vary: Accept`, as every Server Functions response does: the format depends on the `Accept` header,
  so a cache must not give a MessagePack response to a JSON client.

A request with a matching `If-None-Match` (the tag, `W/` and the tag, one of a list, or `*`) gets
`304 Not Modified` with the same `ETag` and `Cache-Control` and no body. Both hosts do this, ASP.NET
Core and `ServerFunctionHost`. The query still runs: the tag is a hash of its result. A `304` saves
encoding work on the client, the transfer and the download, not the database call.

Errors, [streams](#streaming) and commands always send `no-store`, with or without these options.

**Private or Public.** Use `Private` for anything that may depend on who asks: the user's orders, a
price with the user's discount, a list filtered by permissions. Only the user's browser keeps it.
Use `Public` only for data that is the same for every caller, such as a public price list or a
product catalog: a CDN or a proxy may then keep it and give it to other users. So `Public` is allowed
only on a contract that anyone may call: its options must call `AllowAnonymous()`, and must not call
`RequireAuthorization` or `Authorize`. The build reports `NWUI212` otherwise, and when the options are
a helper the generator can't read, `AddServerService` and `ServerFunctionHost.Add` throw at startup.
Even on an anonymous contract, a `Public` query must not read cookies, the user or the request to
shape its result. See [Security](security.md#caching).

**What the browser does.** The client calls `fetch` with the default cache mode, so it uses the browser's
HTTP cache. Within `max-age` the browser answers from its cache without a request. After it, the
browser sends `If-None-Match` itself; when the server answers `304`, the browser gives the client a
`200` with the body it kept. So the generated client never sees a `304`, and you don't need to do
anything: there is no HTTP cache in the Wasm. (Code that sends its own `If-None-Match` gets the
`304` as is.) On the server, a [server render](#send-the-result-with-the-page) calls the
implementation in the process, so no HTTP caching applies.

**Combining them.** The client cache decides *when* to load again; HTTP caching makes that load cheap.
With `Private` and no `MaxAge`, every load asks the server, and an unchanged result costs a `304`
with no body. Set `MaxAge` only when a result that old is fine for every reader: invalidation reloads
through `fetch`, and the browser may answer that from its HTTP cache within `MaxAge`, so a command's
`[Invalidates]` can show the old result again until `MaxAge` ends.

### Before this release

Queries of anonymous contracts sent no `Cache-Control` header, so a browser could apply its own
heuristics. Now every query without `HttpCache` sends `Cache-Control: no-store`. To let browsers keep
such a result, opt in:

```csharp
// Before: no Cache-Control on GET /api/fn/catalog-api.prices.
[Query]
Task<Price[]> PricesAsync(CancellationToken cancellationToken);

// Now: no-store, unless you ask for caching.
[Query(HttpCache = HttpCacheMode.Public, MaxAge = 60)]
Task<Price[]> PricesAsync(CancellationToken cancellationToken);
```

## Send the result with the page

Calls are not cached or transferred unless you ask for it. `Transfer = true` on a `[Query]` allows
a successful result to be sent with a server-rendered page, so the browser does not call the server
again while it hydrates. It does not grant access. Commands are never transferred.

When the shared project also references `NwUi.Data`, a [shared query](data.md) shares the read
between components and transfers it:

```csharp
forecasts = Api.GetForecastQuery();
```

- The result is transferred under the operation's ID, signature and format
  (`json:weather.forecast@…`), with the codec of the format the server registered.
- JSON is sent as is; MessagePack as base64.
- The browser reads it only when its own format and contract match, and fetches otherwise.

Without `NwUi.Data`, a [keyed resource](ssr.md#data-keyed-resources) can transfer a result with a
serializer of its own, as the hosted `--ssr` template does with its `ApiJson`:

```csharp
forecasts = Resource.Create(key, Api.GetForecastAsync, serialize, deserialize);
```

## Security: CSRF and request limits

Browsers send cookies with cross-site requests, so a command that a cookie authorizes must not be
callable by a form on another site (cross-site request forgery). Both hosts check every command
before it reads the body or authorizes the caller:

- **`NwUi-Contract` header required.** A command without it is refused with 400 `InvalidArgument`.
  The generated client always sends it. A browser can't add a custom header to a cross-site request
  without a CORS preflight, which your server refuses unless you allow that origin.
- **JSON or MessagePack only.** A body must be `application/json` or `application/vnd.msgpack`.
  Anything else, including the `application/x-www-form-urlencoded`, `multipart/form-data` and
  `text/plain` bodies a plain HTML form can send, is refused with 415 `InvalidArgument`.
- **Size limit.** A body larger than `MaxRequestBodySize` (1 MiB by default) is refused with 413
  `InvalidArgument`. Set it per contract:
  `AddServerService<INotesApi, NotesApi>(o => o.AllowAnonymous().MaxRequestBodySize = 64 * 1024)`.
- **No caching by default.** Command, stream and error responses carry `Cache-Control: no-store`, as
  does every query that does not opt in to [HTTP caching](#http-caching).

Queries are `GET`s without side effects, so they need none of this, but their results can still be
read only by callers the contract authorizes. Calls from a server render run in the process and are
not HTTP requests, so the checks don't apply to them; authorization and validation do.

Still your job:

- Authorize every contract (`RequireAuthorization` or `Authorize`), and check in the implementation
  that the caller may change the record it names: an ID in a URL is user input.
- Allow cross-origin calls (CORS) only from origins you trust, without `AllowAnyOrigin` for
  cookie-authenticated APIs.
- Handle [conflicts](#optimistic-concurrency-409-conflict) on edits that can race.

See also [Security](security.md).

## Handle errors

Failures are `ServerFunctionException`s with an `Error`. They are the same in a server render and
in the browser:

| `Error` | HTTP status | When |
|---|---:|---|
| `InvalidArgument` | 400, 413, 415 | An argument is missing, malformed or fails its validation attribute; a command without the `NwUi-Contract` header (400), with a body that is too large (413) or with another content type (415) |
| `Unauthenticated` | 401 | The contract requires authorization and nobody is signed in |
| `Forbidden` | 403 | The signed-in user does not satisfy the policy or the `Authorize` callback |
| `NotFound` | 404 | The implementation threw `new ServerFunctionException(ServerFunctionError.NotFound, "…")` |
| `Conflict` | 409 | The implementation threw `ServerConflictException`: the data changed since the client read it. The browser throws a `ServerConflictException` too. Never retried |
| `ContractMismatch` | 409 | The client and the server have different versions of the operation, or the server does not have it |
| `InProgress` | 409 | The server is still running an idempotent command with the same [idempotency key](#idempotency-keys). Sent with `Retry-After: 1`; the retry filter retries it |
| `Failed` | 500 | The implementation threw anything else. The exception is logged; the caller sees a fixed message. Never retried |
| `Unavailable` | 502–504, other 5xx without `NwUi-Contract` | The server could not be reached, timed out, or a proxy answered. Retried for queries and idempotent commands; `RetryAfter` holds a `Retry-After` header |
| `InvalidResponse` | – | The response is not a server function result: not in the requested format, malformed, too deeply nested, or empty for a non-nullable result |

The error's kind travels in the response body (`{"error":"Conflict","message":"…"}`), so the three
409s are told apart. A 409 without a known error is `ContractMismatch`.

On `ServerFunctionHost`, a route called with a method none of its operations has answers
`405 Method Not Allowed` with an `Allow` header. On ASP.NET Core, endpoint routing answers it (405,
or the `MapFallback` endpoint if the app has one).

- Cancellation stays an `OperationCanceledException`.
- The implementation's exception messages and stack traces are never sent to the browser or into
  the page, except the message of a `ServerFunctionException` it throws on purpose.
- Each response has an `NwUi-Contract` header with the operation's signature, and the generated
  client sends its own. After a deployment changes an operation, a page that is still open gets
  `ContractMismatch` ("Reload the page") instead of reading unrelated data. Queries called without
  the header, by `curl` or an existing `HttpClient`, are served as before; commands always need it.

## Migrating from 0.24

- **Rebuild contract projects.** The generated code calls a new `ServerOperation<T>` constructor, so a
  contract library built with 0.24 fails with a `MissingMethodException` until it is built again.
- **`MemoryServerIdempotencyStore` is `InMemoryServerIdempotencyStore`**, like `InMemoryRealtimeBus`.
- **A custom `IServerIdempotencyStore`** returns a `ServerIdempotencyClaim` from `TryBeginAsync` and
  gets its token back in `CompleteAsync` and `ReleaseAsync`. See
  [what a store must do](#the-idempotency-store).
- **`ServerCallContext.Items` has `string` keys.** Replace an `object` key with a string that is
  unique to your filter, such as `"MyApp.Tenant"`.

## Migrating from 0.22

- **A method without an attribute is a command (`POST`).** It used to be a build error (`NWUI201`), so
  existing contracts that compile are unchanged: every method there has `[Query]`.
- **Versioned IDs are optional.** `[Query("weather.forecast.v1")]` keeps its URL. New operations can
  drop the ID (`[Query]`) or the version (`[Query("weather.forecast")]`). Changing an existing ID
  changes its URL and its transfer key, so keep it while old pages may still be open.
- **More argument types.** Queries take `Guid`, enums, dates, times, `decimal` and objects flattened
  into the query string; path segments take `Guid`.
- `NwUi.Data`'s `QueryRequest<T>` and `QueryKey` changed; see the [changelog](../CHANGELOG.md) and
  [Shared queries](data.md).
- **Queries and `PUT`/`DELETE` commands are retried.** A call that failed with `Unavailable` (network
  error, timeout, 502–504) used to reach the caller at once; it is now retried twice, 100–400 ms
  apart, and reaches the caller only if all three tries fail. Keep the old behavior per contract with
  `AddServerClient<T>(o => o.UseRetries(null))`, or per operation with `Retries = 0`. A
  `new ServerClient(http, baseUri)` retries too; `new ServerClient(http, baseUri, [])` doesn't.
- **`PUT` and `DELETE` commands carry an idempotency key**, and the server stores their responses
  for 10 minutes to replay them. A command marked `Put`/`Delete` that is not safe to run twice (it
  appends, sends mail) should be a `Post` instead.
- **`ServerClient.OnCommandSucceeded` is gone.** Code that ran after a successful command is a
  [client filter](#client-filters) now: `await next(context);` and then your code, for
  `!context.Operation.IsQuery`. `ServerClient.Register(services, create, initialize)` became
  `Register(services, create)` and `Register(services, create, options, filter)`; both are called by
  generated code, not by apps.

## Migrating a hand-written API

The [hosted `--ssr` template](ssr.md#start-from-the-template) has a hand-written `IWeatherApi`: an
endpoint, an `HttpWeatherApi` client and a manual server registration. To move it to Server
Functions, and keep the URL and the JSON for pages that are already open:

1. Add `NwUi.ServerFunctions` to the shared and client projects, and `NwUi.ServerFunctions.AspNetCore`
   to the server.
2. Make `IWeatherApi` inherit `IServerContract`, and add
   `[Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]` to its method.
   The generated codec writes the same JSON as `ApiJson`, which the page's keyed resource keeps
   using.
3. In the server:
   - register `AddServerService<IWeatherApi, WeatherStore>(options => options.AllowAnonymous())`,
   - replace `app.MapGet("/api/weatherforecast", …)` with `app.MapServerFunctions()`,
   - give the server render `context.RequestServices.GetRequiredService<IWeatherApi>()` instead of
     `new WeatherStore()`.
4. In the client, replace the `HttpWeatherApi` registration with
   `builder.Services.AddServerClient<IWeatherApi>()`, and delete `HttpWeatherApi`.

Hand-written `POST` endpoints become commands the same way: keep their URL with `Path` and their
method with `Method`. Their body changes to the [command body](#arguments) (an object keyed by
parameter name), so update other callers.

Other hand-written endpoints can stay next to the generated ones; give each route one owner.
`dotnet new netwasm-ui-hosted --fullstack [--ssr]` [creates an app](ssr.md#start-from-the-template)
that already uses Server Functions and a shared query for its weather page. The benchmark below
applies exactly these steps to the generated template.

## Cost

Measured with `SsrBench weather --variant functions` and `--variant functions-msgpack` (the migration
above, applied to the template's `--ssr` Weather app) against the hand-written version
(`--variant manual`), from the same packages: the same page, URL, response and transferred state.
Sizes are in bytes.

| Client, per load | Hand-written | Server Functions (JSON) | Server Functions (MessagePack) |
|---|---:|---:|---:|
| .wasm raw / Brotli 11 | 1,904,042 / 437,360 | 1,949,564 / 448,408 | 1,937,945 / 445,738 |
| Difference | | +45,522 / +11,048 | +33,903 / +8,378 |
| .wasm + .mjs + .js raw / Brotli 11 | 2,226,785 / 510,718 | 2,272,307 / 521,766 | 2,260,688 / 519,099 |

Retries and client filters added 9,811 bytes raw (2,112 Brotli) with JSON and 3,581 (1,492 Brotli)
with MessagePack, which already links some of the same framework code. Of that, about 6,200 raw (1,600
Brotli) is the retry filter: its backoff, jitter and `Retry-After` handling and the timer behind
`Task.Delay`. The rest is the filter pipeline, the request context and the `InProgress` and
`Retry-After` errors. The Weather contract has one query, so the retry filter is linked; it has no
idempotent command, so the key code is not. Calls that succeed on the first try cost one context
object each.

Streaming adds nothing to this app, which has no streaming query: its client `.wasm` is
byte-for-byte the same as before streaming existed, with JSON, MessagePack and `NwUi.Data` queries.
A stream has its own send method, frame reader and proxy, and only generated stream code references
them, so the trimmer drops all of it when no contract streams.

An app that does stream pays for that code once. `--variant functions-stream` adds one streaming
query (`IAsyncEnumerable<WeatherForecast>`, read with `await foreach` on the page) to the JSON
variant: 2,017,531 / 461,771 bytes, which is **+67,967 raw / +13,375 Brotli**. Most of that is the
stream's send path and iterator (`StreamAsync`, the header-first request, handing the response to the
reader), the frame reader (NDJSON here; a MessagePack app links the MessagePack frame reader
instead) and `IAsyncEnumerable` itself (async iterator state machines, `ConfigureAwait` and
`WithCancellation` wrappers). Further streaming queries add only their proxy method and item codec.

HTTP caching is server code only (headers, ETag and `304`), so it adds nothing to the client. The
[client cache](data.md#caching) lives in `NwUi.Data`, and only apps that set a cache link it. An app
with `NwUi.Data` queries and no cache grows by 424 bytes raw / 127 Brotli (`--variant queries`:
1,612,386 / 379,447), for a few null checks in the shared entry. Setting `StaleTime`/`CacheTime` on a
query links the cache (policy, clock and timers): 4,724 raw / 927 Brotli more (`--variant
queries-cache`). Apps without `NwUi.Data`, like the variants above, are byte-identical.

Commands, object arguments and invalidation added about 3,000 bytes raw (1,155 Brotli with JSON, 739
with MessagePack) to this app, which uses none of them: the shared send path now writes bodies.

The difference is the shared transport (status and error mapping, the contract check, the error
reader, the command path) and the generated codecs. It does not grow much per operation: each one adds
its proxy method, and each argument or result type adds its codec once. Commands and their body
writers are only in the Wasm of apps whose contracts have commands. The first interaction, hydration
and requests are unchanged: the page makes no API request until Refresh.

The server packages never reach the browser, so `ServerFunctionHost`, the request checks, the
validation and the filters add nothing to the client.

### Keep a JSON context small

The generated codecs carry no System.Text.Json metadata, and the client only keeps the codec for the
format it asks for, so `UseMessagePack()` leaves the JSON reader out.

With `UseJson(MyJsonContext.Default)`, the context's metadata is back: System.Text.Json's generated
context keeps the metadata of every type it declares, even ones the client never reads. So declare
only the types a contract returns in that context.

## Limitations (preview)

- A [stream](#streaming) is retried only before its first item, and a lost connection after that is
  not resumed: call again. Commands can't stream, and `NwUi.Data` has no stream helper yet.
- The default idempotency store is in memory, so commands are deduped per server instance only. Use
  [Redis](#redis) or your own shared store for several instances.
- `Retry-After` is read in seconds; the HTTP-date form is ignored (the computed backoff is used).
- The client cache has no size limit: keep `CacheTime` short for keys with many values. HTTP caching
  has no `Last-Modified`, `s-maxage` or `stale-while-revalidate`, and the ETag is computed after the
  query ran: a `304` saves sending the body, not running the query.
  - [Pushed invalidations](#push-to-other-browsers) are sent by ASP.NET Core servers only (not by
    `ServerFunctionHost`), at most once: an app that was disconnected reloads all its queries when it
    reconnects.
- `DELETE` commands have no body: their arguments are path segments or query-string values.
- Objects in the query string (queries and `DELETE`) are flattened one level, with scalar properties
  only. Send nested objects and collections in a command's body.
- Path segments are `int`, `long`, `bool` or `Guid`.
- Validation supports `[Range]`, `[Required]`, `[StringLength]`, `[MinLength]` and `[MaxLength]`.
- Results in MessagePack are positional: see [JSON or MessagePack](#json-or-messagepack).
- `ServerFunctionHost` has no ASP.NET Core authorization policies, no base path and no dependency
  injection: authorize with `Authorize(…)` and a principal the app provides, and create
  implementations with their constructor or a factory.
- One registration (`AddServerService` or `ServerFunctionHost.Add`) per contract, and one owner per
  operation ID and route (per method) in the app.
