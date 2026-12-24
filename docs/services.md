# Services and dependency injection

Register a service once, then get it in any component with `Inject<T>()` or `@inject`. This is
dependency injection like in ASP.NET Core, but without reflection: the source generator writes the
constructor calls at build time, so it is trim-safe and small in Wasm.

## Register a service

Register app-wide services on the builder in `Program.cs`:

```csharp
using NetWasm.UI.Browser;

var builder = NetWasmApp.CreateBuilder();
builder.Services
    .AddSingleton<IWeatherApi, WeatherApi>()   // created on first Inject, constructor injected
    .AddSingleton<IClock>(() => new SystemClock())
    .Add(new HttpClient());                    // an existing instance, registered as HttpClient
builder.AddRouting();

var app = builder.Build();
app.Mount<App>("#app");
```

| Call | Registers |
|---|---|
| `AddSingleton<TService, TImpl>()` | One `TImpl` per app, injected as `TService`. Its constructor parameters are injected too (see [Auto-wired services](#auto-wired-services)). |
| `AddSingleton<T>()` | The same, with `T` as both service and implementation. |
| `AddSingleton<T>(factory)` | One instance per app, created by your factory. |
| `Add<T>(instance)` | An instance you created. You own it: it is never disposed. |

Singletons are created on the first `Inject` and disposed on `app.Stop()`. All
[lifetimes](#lifetimes) are listed below. For where `Program.cs` lives in each hosting setup, see
[Set up an app](setup.md#the-client).

## Use a service in a component

Call `Inject<T>()` while the component builds:

```csharp
public sealed class Forecast : Component
{
    protected override Node Build()
    {
        var api = Inject<IWeatherApi>();
        var data = Resource.Create(ct => api.GetForecastAsync(ct));
        return P(Text(() => data.Value ?? "Loading…"));
    }
}
```

In a `.nwui` template, write `@inject Type Name`. The field is set before `OnInit` runs, so you can
use it there and in the markup:

```razor
<p>@forecast.Value</p>

@inject IWeatherApi Api

@code {
    private Resource<string> forecast = null!;

    partial void OnInit() => forecast = Resource.Create(ct => Api.GetForecastAsync(ct));
}
```

For an optional service, `TryInject<T>(out var value)` returns `false` instead of throwing when
nothing is registered.

## Constructor injection

A component can take its services as constructor parameters:

```csharp
public sealed class Forecast(IWeatherApi api) : Component
{
    protected override Node Build()
    {
        var data = Resource.Create(ct => api.GetForecastAsync(ct));
        return P(Text(() => data.Value ?? "Loading…"));
    }
}
```

- **In a `.nwui` template**, `<Forecast />` compiles to `new Forecast(Inject<IWeatherApi>())`. The
  parent resolves each parameter from its own scope while it builds. This also works for a
  template's code-behind (`public partial class Forecast(IWeatherApi api)` next to
  `Forecast.nwui`).
- **In C#**, pass the service yourself: `new Forecast(Inject<IWeatherApi>())`, also inside a
  `Route` lambda.

The template generator injects the constructor only when it is the component's single public or
internal constructor and it has parameters. With a parameterless constructor, or several
constructors, the tag compiles to `new Forecast { ... }` as before. `ref`, `out` and `params`
parameters are not injected. A generic component's constructor is not injected either: use
`@inject`, or `Inject<T>()` in `Build`.

## Auto-wired services

A service can take other services in its constructor. `AddSingleton<TService, TImpl>()` and
`AddSingleton<T>()` inject them for you:

```csharp
public sealed class WeatherApi(HttpClient http, IClock clock) : IWeatherApi { ... }

builder.Services
    .Add(new HttpClient { BaseAddress = new Uri(origin) })
    .AddSingleton<IClock>(() => new SystemClock())
    .AddSingleton<IWeatherApi, WeatherApi>()   // new WeatherApi(Inject<HttpClient>(), Inject<IClock>())
    .AddSingleton<ForecastCache>();            // new ForecastCache(...)
```

For services that live with a subtree instead of the app, `AddLazy<TService, TImpl>()` and
`AddLazy<T>()` on a `Services` passed to `Provide` work the same way (see
[Scoped services](#scoped-services)).

### How it works

The source generator rewrites each call at compile time, with a
[C# interceptor](https://github.com/dotnet/roslyn/blob/main/docs/features/interceptors.md), into
the factory you would otherwise write by hand:

```csharp
services.AddLazy<IWeatherApi>(static () => new WeatherApi(Inject<HttpClient>(), Inject<IClock>()));
```

So it behaves exactly like that factory: one instance (per app for `AddSingleton`, per providing
scope for `AddLazy`), created on the first `Inject` and disposed with the app or the scope. A
missing dependency throws on that first `Inject`, like a missing service anywhere else.

### Rules

These are checked at build time (error `NWUI010`):

- The implementation must be a non-abstract class that the calling project can see (public or
  internal, not a private nested type).
- It must have exactly one public or internal constructor. With several, register a factory.
- Constructor parameters cannot be `ref`, `out`, `in` or `params`. Every other parameter is
  resolved with `Inject<T>()` of its declared type. For a primitive, a `string` or an options
  object, register a factory instead.
- The type arguments must be concrete at the call site. Inside a generic method, `AddLazy<T>()`
  with `T` a type parameter is an error.

The NwUi package sets `InterceptorsNamespaces` for you. If you reference the generator some other
way, add `<InterceptorsNamespaces>$(InterceptorsNamespaces);NetWasm.UI.Generated</InterceptorsNamespaces>`
to the project. If a call is not rewritten, it throws `InvalidOperationException` at run time.

## Scoped services

To give one part of the app its own services, call `Provide` in a component. The services apply
to that component and everything it builds after the call, and override registrations further up:

```csharp
protected override Node Build()
{
    Provide(new Services().Add<ILogger>(new PrefixLogger("[admin]")));
    return Div(new AdminMenu(), new AdminPage());
}
```

`Provide(services, () => subtree)` registers them for that one subtree only.

For one instance per subtree (for example one per page), use `AddLazy`. It runs the factory on the
first `Inject` in each providing scope and disposes the instance with that scope:

```csharp
Provide(new Services().AddLazy<PageState>());
```

A subtree can also `Provide` its own instance of an app service. That overrides the app service for
that subtree only; singletons never see it.

## Lifetimes

| You want | Register | Lives until |
|---|---|---|
| One instance for the whole app, shared by all its roots | `builder.Services.AddSingleton<T>()` or `AddSingleton<T>(factory)` | `app.Stop()` |
| An instance you created and own | `builder.Services.Add<T>(instance)` | never disposed |
| One instance per subtree (for example per page) | `AddLazy<T>(factory)` or `AddLazy<TService, TImpl>()` in `Provide(...)` | the providing component or branch is removed |
| A new instance on every resolve | `Add<Func<T>>(() => new T())`, then `Inject<Func<T>>()()` | — |

- The same `Services` object can be provided in several places. Each place gets its own lazy
  instance.
- A lazy instance that implements `IDisposable` is disposed when its providing scope is disposed,
  after the components that used it.
- A factory runs in the providing scope. It can `Inject` services registered at that level or
  above, but not ones a consumer provides further down. A factory that injects its own type throws
  "Circular service dependency".

## How services are found

- A service is registered under exactly its type argument. `Add(new WeatherApi())` registers
  `WeatherApi`, not `IWeatherApi`. Write `Add<IWeatherApi>(...)` when consumers inject the
  interface.
- A lookup starts where `Inject` is called and walks up through the parent components (the scope
  tree that [context](reactivity.md#context-and-stores) also uses), so the nearest registration
  wins. App services are at the top. Lookups work in routed pages and inside `When`/`Each`
  branches.
- `Inject<T>()` throws if nothing is registered. `TryInject<T>(out var value)` returns `false`.

## One app, several roots: `NetWasmApp.CreateBuilder`

An app can mount several roots, for example a page and a header badge. They all see the same app
services, so they share state through them:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.Services.AddSingleton<CartStore>();    // one per app, disposed on Stop

var app = builder.Build();
app.Mount<AppRoot>("#app");
app.Mount<CartBadge>("#badge");

// Later, for example before a live reload:
app.Stop();                                    // unmounts both roots and disposes CartStore
```

- `Mount` adopts prerendered markup when the element has the hydration marker, and renders fresh
  otherwise. `NetWasmApp.Run<AppRoot>()` mounts one root with no services or routing.
- One app runs per Wasm instance. A stopped app cannot mount again: build a new one, which gets
  new singletons.
- Extensions use `builder.BaseUri`, `builder.OnStart` and `builder.OnStop`.

## Using Microsoft.Extensions.DependencyInjection

Some libraries register their services on an `IServiceCollection` (`AddHttpClient`, `AddLogging`,
`AddOptions`). NetWasm.UI does not include that container, but it accepts any
`System.IServiceProvider` through `AddServiceProvider`. Apps that don't use one pay nothing for it.

Reference `NetWasm.Microsoft.Extensions.DependencyInjection` (the release that matches your
NetWasm.Sdk). It provides `ServiceCollection`, `AddSingleton`, `AddScoped` and
`BuildServiceProvider`. Its source generator writes the constructor calls at build time, so
`AddSingleton<IService, Service>()` works without reflection. Build the container and hand it to
the app:

```csharp
using Microsoft.Extensions.DependencyInjection;

var container = new ServiceCollection()
    .AddSingleton<IClock, SystemClock>()
    .AddSingleton<WeatherApi>()
    .AddScoped<PageState>()
    .BuildServiceProvider();

var builder = NetWasmApp.CreateBuilder();
builder.Services.AddServiceProvider(container);
```

`Inject<T>()` and `@inject` work as before. When a level has no registration of `T`, they ask that
level's provider for `typeof(T)`. If the provider returns null, the lookup continues further up.
So the nearest level still wins, and within one level a registration by type wins over the
provider. The provider you pass in belongs to you and is never disposed.

**Scoped services.** Give each page or subtree its own container scope.
`AddServiceProvider(factory)` creates the provider on the first lookup in each providing scope and
disposes it with that scope, like `AddLazy`:

```csharp
protected override Node Build()
{
    Provide(new Services().AddServiceProvider(() => container.CreateScope().ServiceProvider));
    return Div(new EditForm());   // each EditForm page gets its own PageState, disposed with it
}
```

A container scope does not dispose services that implement only `IAsyncDisposable`.

**Size.** In a small test app, the Wasm grew from 45 KB with `Services` alone to 96 KB with the
package and a container (Brotli, Release). `AddServiceProvider` itself adds almost nothing. Use the
package when you need libraries built on `IServiceCollection`, and `Services` alone otherwise.

## Rules and pitfalls

- Call `Inject` while building (in `Build`, `OnInit` or a branch builder), in a reactive lambda or
  effect created there, in an event handler or in `OnMount`. Each looks from the scope it was
  created in. Inside a `Computed` or after an `await` there is no scope, so `Inject` throws: keep
  the result in a local or field and use that.
- Services are plain objects. Put `Signal`s in them for state the UI should follow.
- Use [`Context<T>`](reactivity.md#context-and-stores) instead when you want a default value, or
  several values of the same type under different keys.

## Why not reflection or `DynamicallyAccessedMembers`?

`Microsoft.Extensions.DependencyInjection` normally finds constructors with reflection at run time.
`[DynamicallyAccessedMembers]` only tells the trimmer to keep those constructors so the reflection
still works after trimming. NetWasm compiles ahead of time without runtime reflection, so there is
nothing for that attribute to protect. Here the constructor is chosen at build time, the generated
code is an ordinary `new`, and a type that cannot be built is a compile error instead of a run-time
failure.
