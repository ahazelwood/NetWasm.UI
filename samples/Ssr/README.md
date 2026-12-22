# samples/Ssr: server rendering and hydration

One NetWasm.UI app (`Ssr.App`: a home page, a counter, a quotes page with data and a form with bound
controls), rendered on the server per request and hydrated in the browser by `Ssr.Client`. Two
servers render it:

| Project | Server |
|---|---|
| `Ssr.AspNetCore` | ASP.NET Core with `MapNetWasmUI(() => new AppRoot(), ...)` from NwUi.AspNetCore. |
| `Ssr.Wasi` | A NetWasm wasi:http component (`NetWasmWorld=service`) that calls `ServerRenderer` and serves the client's files, embedded in the component. |

The quotes come from a [Server Functions](../../docs/server-functions.md) contract, `IQuoteApi`
in `Ssr.App/Quotes.cs`. Both servers implement it with `QuoteStore`: ASP.NET Core with
`AddServerService` and `MapServerFunctions()`, the wasi:http component with a `ServerFunctionHost`
(`Ssr.Wasi/ServiceExports.cs`, plus a small server filter in `SlowCallLog.cs`). Both serve
`GET /api/quotes` and `GET /api/quotes/search?term=…` in JSON or MessagePack, as the request's
`Accept` header asks. The browser app calls them through the generated client when you navigate
to the quotes page. A server-rendered page calls the guarded service in the process and carries
the quotes in the page, so the browser makes no request.

## Run

```sh
# ASP.NET Core
dotnet run --project samples/Ssr/Ssr.AspNetCore

# NetWasm under wasmtime (https://wasmtime.dev)
dotnet publish samples/Ssr/Ssr.Wasi -c Release -o artifacts/ssr-wasi
wasmtime serve -Sp3 -Scli --addr 127.0.0.1:8080 artifacts/ssr-wasi/Ssr.Wasi.wasm
```

Open `/quotes` with JavaScript off to see the server's HTML, or with the network panel open to
see that hydration loads no data. The E2E tests (`tests/NetWasm.UI.E2E/SsrTests.cs`) run the same
checks against both servers. See [Server-side rendering](../../docs/ssr.md).