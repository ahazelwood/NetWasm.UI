# Services and dependency injection

NetWasm.UI has a small, reflection-free form of dependency injection built on the same scope tree
as [context](reactivity.md#context-and-stores). You register services by type, and any component
below the registration resolves them with `Inject<T>()` or the `@inject` template directive.

There is no runtime container, no reflection and no assembly scanning. Constructors are wired by
the source generator at compile time. That keeps it trim-safe and small in Wasm, and it means
lifetimes follow the component tree.

## App-wide services

Register them on the builder in `Program.cs`, as in ASP.NET Core:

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

Then use them in any component while it builds:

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

In a `.nwui` template, declare the service with `@inject Type Name`. The field is set before
`OnInit` runs, so you can use it there and in the markup:

```razor
<p>@forecast.Value</p>

@inject IWeatherApi Api

@code {
    private Resource<string> forecast = null!;

    partial void OnInit() => forecast = Resource.Create(ct => Api.GetForecastAsync(ct));
}
```

### One app, several roots: `NetWasmApp.CreateBuilder`

App services are created once per app, and every root and page sees the same instances. So an
app that mounts several roots (a page and a header badge, say) shares state through them:

```csharp
var builder = NetWasmApp.CreateBuilder();
builder.Services.AddSingleton<CartStore>();    // one per app, constructor injected, disposed on Stop

var app = builder.Build();
app.Mount<AppRoot>("#app");
app.Mount<CartBadge>("#badge");

// Later, for example before a live reload:
app.Stop();                                    // unmounts both roots and disposes CartStore
```

- `AddSingleton<T>()` and `AddSingleton<TService, TImpl>()` are rewritten by the source
  generator: constructor parameters are injected from the app services, without reflection.
- Instances passed to `Add` belong to you and are never disposed.
- `Mount` adopts prerendered markup when the element has the hydration marker, and renders
  fresh otherwise. `NetWasmApp.Run<AppRoot>()` mounts one root with no services or routing.
- A subtree can still `Provide` its own instance; that overrides the app service for that
  subtree only, and singletons never see it.
- One app runs per Wasm instance. A stopped app cannot mount again: build a new one, which gets
  new singletons. Extensions use `builder.BaseUri`, `OnStart` and `OnStop`.

### Constructor injection

A component can also take its services as constructor parameters:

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

In a `.nwui` template, `<Forecast />` compiles to `new Forecast(Inject<IWeatherApi>())`. The
parent resolves each parameter while it builds, from the parent's scope. This also works for a
template's code-behind (`public partial class Forecast(IWeatherApi api)` next to
`Forecast.nwui`). In C#, pass the service yourself: `new Forecast(Inject<IWeatherApi>())`,
also inside a `Route` lambda.

The template generator injects a component's constructor only when it is the component's single
public or internal constructor and it has parameters. With a parameterless constructor, or several
constructors, the tag uses `new Forecast { ... }` as before. `ref`, `out` and `params` parameters
are not injected. A generic component's constructor is not injected either: use `@inject`, or
`Inject<T>()` in `Build`.

## Auto-wired services

`AddSingleton<TService, TImplementation>()` on the builder registers a class whose constructor
parameters are themselves services. `AddSingleton<T>()` does the same with `T` as both key and
implementation:

```csharp
public sealed class WeatherApi(HttpClient http, IClock clock) : IWeatherApi { ... }

builder.Services
    .Add(new HttpClient { BaseAddress = new Uri(origin) })
    .AddSingleton<IClock>(() => new SystemClock())
    .AddSingleton<IWeatherApi, WeatherApi>()   // IWeatherApi -> new WeatherApi(Inject<HttpClient>(), Inject<IClock>())
    .AddSingleton<ForecastCache>();            // ForecastCache -> new ForecastCache(...)
```

For services that live with a subtree instead of the app, `AddLazy<TService, TImplementation>()`
and `AddLazy<T>()` on a `Services` passed to `Provide` work the same way (see
[Scoped services](#scoped-services)).

The NetWasm.UI source generator rewrites each call at compile time, using a
[C# interceptor](https://github.com/dotnet/roslyn/blob/main/docs/features/interceptors.md), into
the factory you would otherwise write by hand:

```csharp
services.AddLazy<IWeatherApi>(static () => new WeatherApi(Inject<HttpClient>(), Inject<IClock>()));
```

So it behaves exactly like registering that factory yourself: one instance (per app for
`AddSingleton`, per providing scope for `AddLazy`), created on the first `Inject`, and disposed
with the app or the scope. A missing dependency throws on that first `Inject`, like a missing
service anywhere else.

Rules, checked at build time (error `NWUI010`):

- The implementation must be a non-abstract class that the calling project can see (public or
  internal, not a private nested type).
- It must have exactly one public or internal constructor. With several, register a factory.
- Constructor parameters cannot be `ref`, `out`, `in` or `params`. Every other parameter is
  resolved with `Inject<T>()` of its declared type, so register a primitive, `string` or option
  object with a factory instead.
- The type arguments must be concrete at the call site. Inside a generic method,
  `AddLazy<T>()` with `T` a type parameter is an error.

The NwUi package sets `InterceptorsNamespaces` for you. If you reference the generator some other
way, add `<InterceptorsNamespaces>$(InterceptorsNamespaces);NetWasm.UI.Generated</InterceptorsNamespaces>`
to the project. If the call is not rewritten, it throws `InvalidOperationException` at run time.

### Why not reflection or `DynamicallyAccessedMembers`?

`Microsoft.Extensions.DependencyInjection` finds constructors with reflection at run time.
`[DynamicallyAccessedMembers]` only tells the trimmer to keep those constructors so the
reflection still works after trimming. NetWasm compiles ahead of time without runtime reflection,
so there is nothing for that attribute to protect. Here the constructor is chosen when you build,
the generated code is an ordinary `new`, and a type that cannot be built is a compile error
instead of a run-time failure.

## Using Microsoft.Extensions.DependencyInjection

Some libraries register their services on an `IServiceCollection` (`AddHttpClient`, `AddLogging`,
`AddOptions`). NetWasm.UI does not include that container. It only accepts any
`System.IServiceProvider` through `Services.AddServiceProvider`, so apps that don't use one pay
nothing for it. To use Microsoft's container, reference
`NetWasm.Microsoft.Extensions.DependencyInjection` (the release that matches your NetWasm.Sdk). It
provides `ServiceCollection`, `AddSingleton`, `AddScoped` and `BuildServiceProvider`, and its source
generator writes the constructor calls at build time, so `AddSingleton<IService, Service>()` works
without reflection. Then hand the container to `AddServiceProvider`:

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

`Inject<T>()` and `@inject` work as before. When no registration of `T` exists at a level, they
ask that level's provider for `typeof(T)`. If the provider returns null, the lookup continues
further up. So the nearest level still wins, and at a single level a registration by type wins
over the provider. The provider passed in belongs to you and is never disposed.

For scoped services, give each page or subtree its own container scope.
`AddServiceProvider(factory)` creates the provider on the first lookup in each providing scope and
disposes it with that scope, like `AddLazy`:

```csharp
protected override Node Build()
{
    Provide(new Services().AddServiceProvider(() => container.CreateScope().ServiceProvider));
    return Div(new EditForm());   // each EditForm page gets its own PageState, disposed with it
}
```

Adding `NetWasm.Microsoft.Extensions.DependencyInjection` to the app costs download size. In a
small test app, the Wasm grew from 45 KB with `Services` alone to 96 KB with the package and a
container (Brotli, Release). `AddServiceProvider` itself adds almost nothing. Reference the package
when you need libraries that build on `IServiceCollection`, and use `Services` alone otherwise.
Note that a container scope does not dispose services that implement only `IAsyncDisposable`.

## Keys and lookup

- A service is registered under exactly the type argument. `Add(new WeatherApi())` registers
  `WeatherApi`, not `IWeatherApi`, so write `Add<IWeatherApi>(...)` when consumers inject the
  interface.
- Lookups walk up the scope tree, so the nearest registration wins. They work in routed pages
  and inside `When`/`Each` branches.
- `Inject<T>()` throws if nothing is registered. `TryInject<T>(out var value)` returns `false`
  instead, for optional services.

## Scoped services

`Provide(services)` registers services for the current component and everything it builds after
the call. `Provide(services, () => subtree)` registers them for one subtree only. Both override
registrations further up:

```csharp
protected override Node Build()
{
    Provide(new Services().Add<ILogger>(new PrefixLogger("[admin]")));
    return Div(new AdminMenu(), new AdminPage());
}
```

## Lifetimes

| You want | Register | Lives until |
|---|---|---|
| One instance for the whole app, shared by all its roots | `builder.Services.AddSingleton<T>()` or `AddSingleton<T>(factory)` | `app.Stop()` |
| An instance you created and own | `builder.Services.Add<T>(instance)` | never disposed |
| One instance per subtree (for example per page) | `AddLazy<T>(factory)` or `AddLazy<TService, TImpl>()` in `Provide(...)` | the providing component or branch is removed |
| A new instance on every resolve | `Add<Func<T>>(() => new T())`, then `Inject<Func<T>>()()` | — |

- `AddLazy` runs the factory on the first `Inject` in each providing scope. The same `Services`
  object can be provided in several places, and each place gets its own instance.
- A lazy instance that implements `IDisposable` is disposed when its providing scope is disposed,
  after the components that used it.
- Instances passed to `Add` belong to you and are never disposed.
- A factory runs in the providing scope, so it can `Inject` services registered at that level or
  above, but not ones a consumer provides further down. A factory that injects its own type
  throws "Circular service dependency".

## Rules and pitfalls

- Call `Inject` while building (in `Build`, `OnInit` or a branch builder), in a reactive lambda or
  effect created there, in an event handler or in `OnMount`. Each looks from the scope it was
  created in. Inside a `Computed` or after an `await` there is no scope, so `Inject` throws: keep
  the result in a local or field and use that.
- Services are plain objects. Put `Signal`s in them for state that the UI should follow.
- `Context<T>` is still the right tool when you want a default value or several values of the
  same type under different keys.
