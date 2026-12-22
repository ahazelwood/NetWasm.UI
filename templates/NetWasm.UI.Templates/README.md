# NwUi.Templates

`dotnet new` templates for [NetWasm.UI](https://github.com/matengo/NetWasm.UI).

```shell
dotnet new install NwUi.Templates
dotnet new netwasm-ui -o MyApp
cd MyApp
dotnet tool restore
dotnet nwui-dev        # http://localhost:8765, rebuild + reload on save
```

`dotnet run` also works (NetWasm.Sdk's built-in server on http://localhost:5080), but it has no
SPA fallback: reloading a deep link such as `/counter` returns 404 there.

## With a server

```shell
dotnet new netwasm-ui-hosted -o MyApp
cd MyApp
dotnet watch --project MyApp.Server --no-hot-reload   # or: dotnet run --project MyApp.Server
```

This template needs the .NET 11 SDK. It creates three projects:

- `MyApp.Client`: the NetWasm.UI app, with Home, Counter and Weather pages.
- `MyApp.Server`: ASP.NET Core with the `/api/weatherforecast` API. It serves the client on the
  same origin, prerenders each route and live-reloads in development.
- `MyApp.Shared`: types shared by both projects.

Options:

- `--fullstack` (preview): the weather page reads a Server Functions contract
  (`IWeatherApi` in `MyApp.Shared`) through a shared query. The server implements it
  (`WeatherStore`) and maps its endpoint with `MapServerFunctions()`; the client gets a generated
  HTTP client from `AddServerClient<IWeatherApi>()`. On its own the app renders in the browser,
  which loads the data from the API. With `--ssr` the server renders the page with its data, so
  hydration makes no API request. With `--server netwasm` the component serves the contract with
  a `ServerFunctionHost` (NwUi.ServerFunctions.Server) instead of `MapServerFunctions()`. See
  [server-side rendering](https://github.com/matengo/NetWasm.UI/blob/main/docs/ssr.md#start-from-the-template).
- `--ssr` (preview): the server renders every page per request, with its data, and the client
  hydrates it. The pages and `AppRoot` move to `MyApp.Shared`, which both sides reference. Without
  it, the client prerenders its routes at publish time.
- `--server netwasm`: the server is a NetWasm wasi:http component instead of ASP.NET Core, with the
  client embedded in it. It has no live reload. Run it with
  [wasmtime](https://wasmtime.dev):

  ```shell
  dotnet publish MyApp.Server -c Release -o publish
  wasmtime serve -Sp3 -Scli --addr 127.0.0.1:5180 publish/MyApp.Server.wasm
  ```

## Component library

```shell
dotnet new netwasm-ui-lib -o MyUi
cd MyUi
dotnet test
dotnet pack MyUi -c Release
```

It creates two projects:

- `MyUi`: a `netstandard2.1` library with a headless `Disclosure` component. Apps reference it
  as a project or as the package `dotnet pack` builds.
- `MyUi.Tests`: xUnit tests that render the component with `NwUi.Testing`, without a browser.

See [Building a component library](https://github.com/matengo/NetWasm.UI/blob/main/docs/component-library-tutorial.md).
