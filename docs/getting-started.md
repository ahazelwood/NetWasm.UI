# Getting started

Create a NetWasm.UI app, run it, and make your first change. It takes about five minutes.

## Prerequisites

- .NET SDK 10.0.303 or later ([download](https://dotnet.microsoft.com/download)). .NET 11 works too and is needed for C# 15.
- A browser listed in [Compatibility](compatibility.md#browsers).

The NetWasm SDK is pinned in the template's `global.json`
(`"msbuild-sdks": { "NetWasm.Sdk": "0.17.0" }`). It downloads its tooling on the first restore;
there is no workload to install.

## 1. Create and run the app

```shell
dotnet new install NwUi.Templates
dotnet new netwasm-ui -o MyApp
cd MyApp
dotnet nwui-dev
```

Open http://localhost:8765/. You see a home page and a counter.

This is a browser-only app. For an app with an ASP.NET Core or wasi:http server, or to add a
client to an app you already have, see [Set up an app](setup.md).

## 2. Make a change

Open `Pages/CounterPage.nwui` and change the button text:

```razor
<button id="increment" @onclick="() => count.Value++">Add one</button>
```

Save. The dev server rebuilds and reloads the page in about 3 seconds, and the count keeps its
value.

## 3. How the app fits together

**`Program.cs`** starts the app. It reads like an ASP.NET Core or Blazor `Program.cs`:

```csharp
[JSExport("start")]                     // wwwroot/app.mjs calls this
public static void Start()
{
    var builder = NetWasmApp.CreateBuilder();
    // builder.Services.AddSingleton<CartStore>();   // app-wide services
    builder.AddRouting();

    var app = builder.Build();
    app.Mount<App>("#app");             // render App into <div id="app">
}
```

**`App.cs`** is the root component: the layout and the routes, in C#:

```csharp
protected override Node Build() =>
    Div(
        Nav(NavLink("/", "active", "Home"), NavLink("/counter", "active", "Counter")),
        Main(
            Routes(
                NotFound,
                Route("/", () => new HomePage().Render()),
                Route("/counter", () => new CounterPage().Render()))));
```

**`Pages/CounterPage.nwui`** is a page written as a template. `count` is a signal: when it
changes, only the text that reads it updates.

```razor
<p>Count: <strong>@count</strong></p>
<button @onclick="() => count.Value++">Click me</button>

@code {
    private readonly Signal<int> count = new(0);
}
```

| File | What it is |
|---|---|
| `MyApp.csproj` | A NetWasm page app that references `NwUi.Browser`. |
| `global.json` | Pins the NetWasm SDK. |
| `.config/dotnet-tools.json` | The `nwui-dev` dev server. |
| `Program.cs` | The entry point: services, routing and the root component. |
| `App.cs` | The root component: navigation and routes. |
| `Pages/*.nwui` | The pages, as templates. |
| `wwwroot/` | `index.html`, `app.mjs` and `app.css`. Published to the site root. |
| `AGENTS.md` | Instructions for AI coding agents. See [AI coding assistants](ai-assistants.md). |

## 4. Publish

```shell
dotnet publish -c Release -o publish
```

`publish/` is a static site: upload it without `*.dll` and `*.pdb` to any host that serves
`.wasm` files. See [Publishing and size](deployment.md) for hosting, caching and size.

## Developing

```shell
dotnet nwui-dev            # in the app folder; or: dotnet nwui-dev path/to/MyApp
```

The dev server does the following:

- publishes the app;
- serves it with the right MIME types, Brotli/gzip and a fallback to `index.html` for deep
  links;
- watches `.cs`, `.nwui` and asset files;
- reloads the browser after each rebuild;
- shows build errors as an overlay in the page.

`dotnet nwui-dev --help` lists its options, such as `--port`, `--release` and `--no-watch`.

Install it outside the template with `dotnet tool install NwUi.DevServer`.

`dotnet run` from the NetWasm SDK also serves the app, but it has no deep-link fallback, so a
reload on `/counter` returns 404.

| Option | Meaning |
|---|---|
| `--port <n>` | Port (default 8765) |
| `-O O0\|O1\|Oz` | NetWasm optimization (default `O0`: only changed methods are recompiled) |
| `--release` | Same as `-c Release -O Oz`: production sizes |
| `-c Debug\|Release` | Configuration (default `Debug`) |
| `--no-watch` | Serve only |
| `--no-publish` | Skip the initial publish |
| `-w <dir>` | Watch root (default: the nearest folder containing `.git` or `global.json`) |

There is no hot reload. NetWasm compiles ahead of time, so there is no runtime to patch. A
rebuild after a one-line change takes about 3 s from save to reloaded page; see
[CONTRIBUTING.md](../CONTRIBUTING.md#rebuild-time) for where the time goes.

The reload keeps your state:

- `Signal<int>`, `Signal<bool>` and `Signal<string>` values (also inside `Computed` inputs,
  components and services);
- text fields, checkboxes and selects, the focused element and the cursor position;
- the scroll position.

Signals are matched by the order they are created in and by their initial value. A signal whose
initial value changed in the edit, or that is created in a different order (for example after
you navigated elsewhere), starts fresh. Lists and other object values are not kept. Pressing F5
always starts clean.

State is kept only in `Debug` builds: the source generator then adds a module initializer that
connects to the dev server. `--release` and production builds do not include it. Set
`<NetWasmUIDevState>false</NetWasmUIDevState>` to turn it off, or `true` to force it on.

## Next

- [Components and the C# API](components.md) or [Templates (`.nwui`)](templates.md) to build UI.
- [Reactivity](reactivity.md) for state.
- [Libraries and packages](libraries.md) to use NuGet packages or your own component libraries.
- [Publishing and size](deployment.md) when you are ready to ship.
- [AI coding assistants](ai-assistants.md) to give your coding agent the current docs.
