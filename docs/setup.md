# Set up an app

Pick the setup that matches where your app will run. Each one starts from a template or a few
lines of code, and every setup uses the same client: a NetWasm.UI app that starts with
`NetWasmApp.CreateBuilder()`.

| You want | Setup | Start with |
|---|---|---|
| A browser app on any static host (Azure Static Web Apps, GitHub Pages, a CDN) | [Client only](#client-only) | `dotnet new netwasm-ui` |
| A browser app plus your API, served by one ASP.NET Core app | [ASP.NET Core server](#aspnet-core-server) | `dotnet new netwasm-ui-hosted` |
| Pages rendered on the server per request, then hydrated | [ASP.NET Core server](#aspnet-core-server) with `--ssr` | `dotnet new netwasm-ui-hosted --ssr` |
| The whole stack in WebAssembly, on `wasmtime serve`, Spin or wasmCloud | [wasi:http server](#wasihttp-server) | `dotnet new netwasm-ui-hosted --server netwasm` |
| A NetWasm.UI client in an ASP.NET Core app you already have | [Existing ASP.NET Core app](#existing-aspnet-core-app) | `dotnet new netwasm-ui` + a few lines in `Program.cs` |
| A widget inside a page you don't own (CMS, another framework) | [Embedding](embedding.md) | `Mount<T>("")` with a custom DOM host |

All setups need the .NET SDK and the NetWasm SDK pin in `global.json`; see
[Getting started](getting-started.md#prerequisites). Install the templates once:

```shell
dotnet new install NwUi.Templates
```

## The client

Every setup has the same client project. Its `Program.cs` builds the app, like an ASP.NET Core
or Blazor `Program.cs`:

```csharp
using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Browser;

namespace MyApp;

public static partial class Program
{
    [JSExport("start")]                          // wwwroot/app.mjs calls this
    public static void Start()
    {
        var builder = NetWasmApp.CreateBuilder();
        builder.Services.AddSingleton<CartStore>();   // app-wide services
        builder.AddRouting();                         // browser history and <Routes>

        var app = builder.Build();
        app.Mount<App>("#app");                       // render App into <div id="app">
    }
}
```

| Call | What it does |
|---|---|
| `NetWasmApp.CreateBuilder()` | Creates the app. Reads the base path from `<base href>`. |
| `builder.Services.AddSingleton<T>()` | One `T` per app, constructor injected, disposed on `app.Stop()`. See [Services](services.md). |
| `builder.Services.Add<T>(instance)` | An instance you created, such as an `HttpClient`. Never disposed. |
| `builder.AddRouting()` | The browser router. Leave it out when the app has no routes. See [Routing](routing.md). |
| `builder.AddQueries()` | Shared queries (`NwUi.Data`). See [Shared queries](data.md). |
| `builder.Services.AddServerClient<T>()` | A generated Server Functions client. See [Server Functions](server-functions.md). |
| `app.Mount<T>(selector)` | Renders `T` into the element. Hydrates server-rendered or prerendered markup. |
| `app.Stop()` | Unmounts everything and disposes the singletons. |

A page with one component, no services and no routes can call `NetWasmApp.Run<App>()` instead.
Each call only adds code when you use it: `AddRouting()` costs about 4 KB (Brotli), and an app
without it has no router in its Wasm.

Older code and samples start with `BrowserApp.Start(new App(), services, "#app")`. It still works
and always installs routing. It is the way to start an app with [Web Workers](workers.md) until the
builder takes them; otherwise use the builder.

## Client only

The app is a folder of static files. Any host that serves `.wasm` and `.mjs` with the right MIME
types works.

```shell
dotnet new netwasm-ui -o MyApp
cd MyApp
dotnet nwui-dev                       # http://localhost:8765/, rebuilds and reloads on save
```

```
MyApp/
  MyApp.csproj          NetWasm page app, references NwUi.Browser
  Program.cs            the builder above
  App.cs                root component: navigation and routes
  Pages/*.nwui          pages, as templates
  wwwroot/              index.html, app.mjs, app.css
```

Publish and upload the folder:

```shell
dotnet publish -c Release -o publish
```

Upload `publish/` without `*.dll` and `*.pdb`. The host must return `index.html` for deep links
such as `/counter`. [Hosting](deployment.md#hosting) has the settings for nginx, ASP.NET Core and
GitHub Pages.

## ASP.NET Core server

One ASP.NET Core app serves your API and the client on the same origin, so there is no CORS and
no second deployment.

```shell
dotnet new netwasm-ui-hosted -o MyApp
cd MyApp
dotnet run --project MyApp.Server     # live reload for client changes
```

```
MyApp/
  MyApp.Client/   the client: Program.cs, AppRoot, pages, wwwroot
  MyApp.Server/   ASP.NET Core (net11.0): the API and the client's host
  MyApp.Shared/   types both sides use, such as WeatherForecast
```

The server's project file points at the client. Every server build publishes the client into
`client/` next to the server, and `dotnet publish` includes it:

```xml
<PropertyGroup>
  <NetWasmUIClientProject>..\MyApp.Client\MyApp.Client.csproj</NetWasmUIClientProject>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="NwUi.AspNetCore" Version="0.22.0" />
</ItemGroup>
```

The server's `Program.cs` maps the API first, then the client:

```csharp
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseNetWasmUIDevServer();      // live reload: rebuilds the client and reloads the browser
}

app.MapGet("/api/weatherforecast", () => ...);
app.MapFallback("/api/{**path}", () => Results.NotFound());   // unknown API paths are not pages

app.MapNetWasmUI();                   // client files, and index.html for every other path
app.Run();
```

Choose a variant with the template options:

| Option | What changes |
|---|---|
| (none) | The browser renders the pages. Routes are prerendered at publish time, so the first paint has content. |
| `--ssr` | The server renders every page per request, with its data; the browser hydrates it. The pages move to `MyApp.Shared`. See [Server-side rendering](ssr.md). |
| `--fullstack` | The API is a [Server Functions](server-functions.md) contract and the page reads it through a [shared query](data.md). No hand-written HTTP code. |
| `--fullstack --ssr` | Both: server-rendered pages that read the contract directly on the server and over HTTP in the browser. |

To publish, run `dotnet publish MyApp.Server -c Release` and deploy the output like any ASP.NET
Core app (App Service, Container Apps, a container on any host). Details:
[ASP.NET Core with an API on the same origin](deployment.md#aspnet-core-with-an-api-on-the-same-origin).

## wasi:http server

The server is a NetWasm component too: a `wasi:http` handler compiled to WebAssembly. It starts in
milliseconds and runs on any wasi:http host.

```shell
dotnet new netwasm-ui-hosted -o MyApp --server netwasm          # add --ssr to render on the server
cd MyApp
dotnet publish MyApp.Server -c Release -o publish
wasmtime serve -Sp3 -Scli --addr 127.0.0.1:5180 publish/MyApp.Server.wasm
```

Open http://127.0.0.1:5180/. You need [wasmtime](https://wasmtime.dev/) on the `PATH`. There is
no live reload: publish again after a change.

The server project builds a component and embeds the client's files in it:

```xml
<Project Sdk="NetWasm.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-netwasm</TargetFramework>
    <OutputType>Component</OutputType>
    <NetWasmWorld>service</NetWasmWorld>
    <NetWasmUIClientProject>..\MyApp.Client\MyApp.Client.csproj</NetWasmUIClientProject>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NwUi.Server" Version="0.22.0" />
  </ItemGroup>
</Project>
```

`ServiceExports.Handle` answers every request. The template's version serves the API, then the
embedded client files (resources named `client/<path>`), then a page. In outline:

```csharp
public static partial class ServiceExports
{
    public static partial Task<HttpResponseMessage> Handle(HttpRequestMessage request)
    {
        using var _ = request;        // required: an undisposed request keeps the instance busy
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/weatherforecast") return Task.FromResult(Json(Forecast()));
        if (HasExtension(path)) return Task.FromResult(File(path));      // client/<path>
        return Task.FromResult(Page(path));                              // counter.html, shell.html or index.html
    }
}
```

With `--ssr`, `Page` calls `ServerRenderer.RenderAsync` instead. See
[NetWasm servers under wasmtime serve](ssr.md#netwasm-servers-under-wasmtime-serve).
`--fullstack` is not available here: Server Functions need ASP.NET Core.

## Existing ASP.NET Core app

Add a NetWasm.UI client to an app you already have, such as an MVC, Razor Pages or Web API app.

**1. Create the client next to the server project.**

```shell
dotnet new netwasm-ui -o MyApp.Client
```

The template writes a `global.json` into `MyApp.Client/`. Move its `msbuild-sdks` entry to the
`global.json` at the solution root (create one if there is none), so that the server build
finds the NetWasm SDK too:

```json
{
  "msbuild-sdks": { "NetWasm.Sdk": "0.17.0" }
}
```

**2. Point the server at the client.** In the server's project file:

```xml
<PropertyGroup>
  <NetWasmUIClientProject>..\MyApp.Client\MyApp.Client.csproj</NetWasmUIClientProject>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="NwUi.AspNetCore" Version="0.22.0" />
</ItemGroup>
```

**3. Serve the client.** Choose where it lives.

*The client owns every path your app doesn't handle.* Add two lines to `Program.cs`; your
controllers, pages and APIs keep their routes, because `MapNetWasmUI` is a fallback:

```csharp
if (app.Environment.IsDevelopment())
{
    app.UseNetWasmUIDevServer();      // live reload
}

app.MapRazorPages();                  // your existing endpoints
app.MapControllers();
app.MapNetWasmUI();                   // last: client files and every other page
```

*The client lives under a path, such as `/app/`, next to your pages.* Serve the published client
folder there, and return its `index.html` for the client's routes:

```csharp
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

var client = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "client"));
var types = new FileExtensionContentTypeProvider();
types.Mappings[".mjs"] = "text/javascript";
types.Mappings[".wasm"] = "application/wasm";
app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = "/app",
    FileProvider = client,
    ContentTypeProvider = types,
});

app.MapRazorPages();                  // your existing endpoints
app.MapFallbackToFile("/app/{**path:nonfile}", "index.html", new StaticFileOptions { FileProvider = client });
```

Then make the client's URLs relative to that path. In `MyApp.Client/wwwroot/index.html`, add
`<base href="/app/" />` and drop the leading `/` from the asset URLs; in `app.mjs`, import
`./browser/MyApp.Client.mjs`. `AddRouting()` reads the base path from `<base href>`, so links
such as `Link("/counter", ...)` go to `/app/counter`. Live reload needs `MapNetWasmUI`; under a
path, rebuild the server to pick up client changes.

## By hand

To add NetWasm.UI to an existing NetWasm project, you need the same pieces as the
[client only](#client-only) template.

**`MyApp.csproj`**

```xml
<Project Sdk="NetWasm.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-netwasm</TargetFramework>
    <OutputType>JsModule</OutputType>
    <NetWasmJavaScriptHosts>page</NetWasmJavaScriptHosts>
    <RootNamespace>MyApp</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NwUi.Browser" Version="0.22.0" />
  </ItemGroup>
  <ItemGroup>
    <Content Include="wwwroot\**" CopyToPublishDirectory="PreserveNewest" Link="%(RecursiveDir)%(Filename)%(Extension)" />
  </ItemGroup>
</Project>
```

- `NwUi.Browser` adds the `nwui.dom` JavaScript module to the app. Set
  `<NetWasmUIAddDomModule>false</NetWasmUIAddDomModule>` to supply your own module, for example
  a custom `createDomHost` (see [Embedding](embedding.md)).
- `NetWasm.UI` feeds every `*.nwui` file to the template compiler. Set
  `<NetWasmUIEnableTemplates>false</NetWasmUIEnableTemplates>` to turn that off.

**`Program.cs`**: the builder from [The client](#the-client).

**`App.cs`**: the root component.

```csharp
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace MyApp;

public sealed class App : Component
{
    private readonly Signal<int> count = new(0);

    protected override Node Build() =>
        Main(
            H1("Hello NetWasm.UI"),
            Button(OnClick(() => count.Value++), "Clicked ", Text(count), " times"));
}
```

**`wwwroot/index.html`** and **`wwwroot/app.mjs`**: the page, and the module that starts the
app. Use absolute URLs (or a `<base href>`) so that deep links such as `/todos/3` still find the
assets:

```html
<!doctype html>
<html lang="en">
<head><meta charset="utf-8" /><title>MyApp</title></head>
<body>
  <div id="app"></div>
  <script type="module" src="/app.mjs"></script>
</body>
</html>
```

```js
import { open } from "/browser/MyApp.mjs";

const app = await open();
app.start();
```
