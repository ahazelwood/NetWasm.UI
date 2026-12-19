# Publishing and size

## Release build

```powershell
dotnet publish -c Release
# → bin/Release/net10.0-netwasm/publish/
```

`Release` uses `NetWasmOptimization=Oz` (smallest output). The dev server builds `Debug` with `O0`
for fast incremental rebuilds, so its Wasm is several times larger; run it with `--release` to see
production sizes.

## What to deploy

Deploy your content files (`index.html`, `app.mjs`, CSS, images) and the whole `browser/`
folder. The `*.dll` and `*.pdb` files in the publish root are build artifacts and are never
downloaded. `deployment.json` lists every artifact the runtime may load, with its SHA-256.

A first visit downloads these files:

- `index.html` and `app.mjs`;
- `browser/<App>.mjs`;
- `netwasm.page.mjs` and the `netwasm.runtime.*.mjs` chunks (NetWasm's JS host, with `dom.mjs`
  bundled in);
- `deployment.json`;
- the raw adapter;
- `<App>.wasm`;
- the JSON sidecars (`interop.json`, `runtime-layout.json`) and the type symbols
  (`<App>.wasm.type-symbols`).

## Startup preloading

Without hints, the browser discovers these files one import level at a time: `app.mjs` →
`<App>.mjs` → `netwasm.page.mjs` → the runtime chunks → `deployment.json`, and only then the
Wasm. That is about seven round-trips before the largest file starts downloading. Compiling and
instantiating the Wasm takes only a few milliseconds by comparison.

So `NwUi.Browser` rewrites the published `index.html` after `dotnet publish`. Before `</head>` it
adds `<link rel="modulepreload">` for every module in `browser/`, and
`<link rel="preload" as="fetch" crossorigin>` for `deployment.json`, the Wasm, the raw adapter,
the JSON sidecars and the type symbols (`<App>.wasm.type-symbols`). Everything then downloads in
parallel from the first response:

```html
  <!-- nwui:preload -->
  <link rel="preload" as="fetch" crossorigin href="/browser/deployment.json" />
  <link rel="preload" as="fetch" crossorigin href="/browser/MyApp.wasm" />
  ...
  <link rel="modulepreload" href="/browser/netwasm.runtime.page.BV4DeFLi.mjs" />
  <!-- /nwui:preload -->
```

The pieces of an app built with code splitting (`<App>.<piece>.lazy.wasm`) get no link: they load when first
used, or with `PreloadLazy`/`PreloadLazyOn` (see [Lazy routes and views](code-splitting.md)).

The block is regenerated on every publish, because the runtime chunk names are content-hashed.
Links start with `/`, or are relative when the page has a `<base href>`.

Measured with `samples/Counter` in Chromium, served with Brotli (156 KB in total), with a cold
cache. The table shows the median of 7 runs, as the time to first render, with the time the
Wasm request started in parentheses:

| Network | Without preload | With preload |
|---|---:|---:|
| Local server | 137 ms (Wasm at 60 ms) | 88 ms (Wasm at 10 ms) |
| Broadband: 40 ms RTT, 20 Mbit/s | 703 ms (Wasm at 550 ms) | **315 ms** (Wasm at 61 ms) |
| 4G: 80 ms RTT, 9 Mbit/s, CPU ×2 | 1,187 ms (Wasm at 903 ms) | **558 ms** (Wasm at 108 ms) |

The higher the latency, the bigger the gain, because each import level costs one round-trip.
Once the waterfall is gone, the download size is the limit, so serve Brotli (see
[Hosting](#hosting)).

| Property | Default | Meaning |
|---|---|---|
| `NetWasmUIPreload` | `true` | Set to `false` to leave `index.html` untouched. |
| `NetWasmUIPreloadHtml` | `$(PublishDir)index.html` | The page to rewrite. Skipped if it does not exist. |
| `NetWasmUIPreloadUrlPrefix` | `/`, or empty with `<base href>` | Prefix for the link URLs. |

## Prerendering

Preloading shortens the wait, but the page is still empty until the Wasm has run. With
prerendering, `dotnet publish` runs the published app once per listed route, in Node against
an in-memory DOM, and writes the rendered HTML into the mount element. The browser shows that
content from the first response. When the app starts, it replaces the markup with its own live
DOM, or, with `NetWasmUIHydrate`, adopts it (see below):

Prerendering is static: one HTML file per route, made at publish time. To render each request with
its own data, and to have the client adopt the server's markup instead of replacing it, use
[server-side rendering](ssr.md).

```xml
<PropertyGroup>
  <NetWasmUIPrerender>true</NetWasmUIPrerender>
  <!-- Optional: a bare copy of the page for the SPA fallback (see below). -->
  <NetWasmUIPrerenderShell>404.html</NetWasmUIPrerenderShell>
</PropertyGroup>
<ItemGroup>
  <!-- "/" is always rendered into index.html; /about is written to about.html. -->
  <NetWasmUIPrerenderRoute Include="/about;/blog" />
  <NetWasmUIPrerenderRoute Include="/docs" Output="docs/index.html" />
</ItemGroup>
```

```html
<div id="app" data-nwui-prerender><!--nwui:prerender--><main>…</main><!--/nwui:prerender--></div>
```

`/about` is written to `about.html`, because GitHub Pages, Netlify and Cloudflare Pages serve
`/about` from that file. If the app sets `document.title` while it renders (a route title or a
`PageTitle`, see [Titles and meta](routing.md#titles-and-meta)), that title goes into the page's
`<title>` as well; otherwise `index.html`'s stays. The page then keeps `index.html`'s title in a
`<meta name="nwui-title">` after it, so the app can restore it on a page without a title, and a
second publish starts again from the original.

When the app starts, it replaces the snapshot in one step, without a blank frame. Links work as
plain links before the app starts, but event handlers do nothing until then, and the replacement
loses focus and anything typed into the page. Set `NetWasmUIHydrate` to `true` to *hydrate* the
snapshot instead: the app adopts the prerendered nodes instead of building them again, as with
[server-side rendering](ssr.md#hydration), so focus and typed text survive startup. Prerendering
then also writes `nwui.hydrate.js` (about 1 KB Brotli) next to the pages, and they load it. It's a
file, not an inline script, so a Content Security Policy with `script-src 'self'` allows it.
Without the property, nothing more is written or loaded. Keep in mind:

- **Render from initial state.** The snapshot is taken once rendering stops, after at most 3 s.
  Only file reads relative to the page succeed. Anything from `localStorage`, the user,
  or a remote API shows its initial or loading state.
- **Browser APIs are absent.** `document` is a stub (`title`, `baseURI`), and there is no
  `window`. Guard custom `[JSImport]` modules that use them. A route that throws is reported as a
  build warning, and its page is left as it was.
- **Unlisted paths get the bare page**, if the host serves `NetWasmUIPrerenderShell` (e.g.
  `404.html`) for unknown paths. Without a shell, they get `index.html`, so the home page
  shows briefly before the router renders the deep link.
- **Hide loading screens with CSS.** Use `body:has(#app > *) .loading { display: none; }`.
- **Nodes that differ are replaced** when hydrating. If the first client render differs from the snapshot (for
  example data from `localStorage`), those nodes are replaced, and the console shows a warning.

It needs Node with Wasm exception handling. By default, the build uses the Node that NetWasm
bundles, and falls back to `node` on the `PATH` (22 or later).

| Property | Default | Meaning |
|---|---|---|
| `NetWasmUIPrerender` | `false` | Set to `true` to prerender. |
| `NetWasmUIPrerenderRoute` items | | Extra routes. `Output` metadata picks the file. |
| `NetWasmUIPrerenderRoutes` | | The same as a `;`-separated property, e.g. `-p:NetWasmUIPrerenderRoutes="/about%3B/blog"`. |
| `NetWasmUIPrerenderHtml` | `index.html` | The page to render into (in the publish folder). |
| `NetWasmUIPrerenderBasePath` | from `<base href>`, else `/` | The path the site is served under, for the rendered links. |
| `NetWasmUIHydrate` | `false` | Set to `true` to hydrate the prerendered pages instead of replacing them. Adds `nwui.hydrate.js`. |
| `NetWasmUIPrerenderShell` | | Also writes the page without prerendered content to this file. |
| `NetWasmUIPrerenderExport` | `start` | The `[JSExport]` that starts the app. |
| `NetWasmUIPrerenderModule` | `browser/<App>.mjs` | The app module. |
| `NetWasmUIPrerenderNode` | NetWasm's Node, else `node` | The Node executable. |
| `NetWasmUIPrerenderOption` items | | For packages: `<NetWasmUIPrerenderOption Include="name" Value="…" />` passes a setting to the package's own code while pages prerender. See [Contributions from packages](architecture.md#contributions-from-packages). |

The mount element must be an empty element selected by `#id`, as in `BrowserApp.Start(root, "#app")`.

### Why Node and not .NET?

The core library also builds for regular .NET (`net10.0`), so the first screen could be rendered
by CoreCLR. The unit tests already do that against a fake DOM. The build runs the published
Wasm in Node instead, for these reasons:

- **The snapshot comes from the shipped code.** Node runs the files that the browser
  downloads. That includes the NetWasm-compiled and trimmed Wasm, the generated JavaScript glue,
  and the app's own `[JSImport]` modules. A CoreCLR render would test a second build, and its BCL,
  trimming and globalization can differ.
- **No change to the app.** A .NET render would need the app to multi-target `net10.0-netwasm`
  and `net11.0`. Every `[JSImport]` (history, storage, custom modules) would have to be stubbed or
  guarded, because CoreCLR has no JavaScript host.
- **No extra dependency.** NetWasm already ships Node for its own tooling, and the targets use
  it (`NetWasmRunNodeCommand`). Nothing more needs to be installed.

A .NET renderer would have these advantages:

- **No Node step.** It would probably be faster, because no Wasm is compiled and no process is
  started per route.
- **Server-side rendering.** The same renderer could run inside ASP.NET Core and render per
  request, not just at publish time. This is the main reason to build one.
- **Plain .NET exceptions.** Errors in an app's render would come with managed stack traces.

It would cost two builds per app, a C# HTML serializer (the counterpart of `serialize` in
`prerender.mjs`), and possible differences between the two runtimes. So publish-time
prerendering stays in Node. If server-side rendering is added later, it will get a C# renderer of
its own. [Hydration](#current-limits) works the same way with either approach, because it only
depends on the HTML that reaches the browser.

### Current limits

- Between first paint and the end of startup, the page is static.
- The snapshot is taken once, at publish time. For per-request HTML with data, use
  [server-side rendering](ssr.md).

## Size

This is the whole demo app in Release with NetWasm.Sdk 0.14.2 and NetWasmGC. It has a counter,
todos, the router with nested routes, an async form and `/components`:

| Artifact | Raw | Brotli | Gzip |
|---|---:|---:|---:|
| `Counter.wasm` | 346 KB | 88 KB | 108 KB |
| NetWasm JS host (`netwasm.page.mjs`, runtime chunks, adapter) | 211 KB | 48 KB | 55 KB |
| **Whole page** | **556 KB** | **135 KB** | **163 KB** |

The same code gave a 426 KB raw / 92 KB Brotli `Counter.wasm` with NetWasm.Sdk 0.13.0,
616 KB / 108 KB with 0.11.1, and 592 KB / 101 KB with 0.10.7.

About 15–20 KB of the Wasm is the `async`/`Task` machinery that the form's async submit pulls
in. An app without `async` is correspondingly smaller. See [Benchmarks](benchmarks.md) for a
comparison with SolidJS, React and Blazor.

To measure your own app:

```shell
node tools/size-report/size-report.mjs bin/Release/net10.0-netwasm/publish --name MyApp
```

### Size budget

CI publishes `samples/Counter` with `Oz` and fails when its raw or Brotli size exceeds the limits in
[`size-budget.json`](../size-budget.json). If a pull request grows the app on purpose, raise the
budget in the same pull request and say why. `--write-budget` writes the current sizes plus 1 %,
rounded up to whole KiB.

## Hosting

Any static file host works if it does three things:

1. **MIME types**: `.wasm` as `application/wasm`, `.mjs` as `text/javascript`, `.json` as
   `application/json`. Browsers refuse modules served with the wrong type.
2. **Compression**: serve Brotli (or at least gzip). Without it the page is about 5× larger.
   Pre-compress at deploy time (`brotli -q 11`) if the host does not compress on the fly.
3. **SPA fallback**: return `index.html` for extension-less paths that are not files, so deep
   links like `/todos/3` work. Asset URLs in `index.html` and `app.mjs` must be absolute
   (`/app.mjs`, `/browser/App.mjs`), or relative to a `<base href>`.

To serve the app under a sub-path, see [base path](routing.md#hosting-and-base-path). Also send
a Content Security Policy; see [Security](security.md#content-security-policy) for one that
works.

Examples:

```nginx
# nginx
types { application/wasm wasm; text/javascript mjs; }
brotli_static on;   # or gzip_static on;
location / { try_files $uri /index.html; }
```

```csharp
// ASP.NET Core: serve the publish folder
var app = WebApplication.Create(args);
var types = new FileExtensionContentTypeProvider();
types.Mappings[".mjs"] = "text/javascript";
types.Mappings[".wasm"] = "application/wasm";
app.UseResponseCompression();      // after builder.Services.AddResponseCompression(o => o.EnableForHttps = true)
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = types });
app.MapFallbackToFile("index.html");
app.Run();
```

`tools/DevServer` (`nwui-dev`) is a working Kestrel reference with compression, MIME types and
fallback. It is a development server; do not use it in production.

### ASP.NET Core with an API on the same origin

To serve the app from an ASP.NET Core server that also has your API, reference `NwUi.AspNetCore`
from the server and point it at the client project:

```xml
<!-- Server.csproj (Microsoft.NET.Sdk.Web) -->
<PropertyGroup>
  <NetWasmUIClientProject>..\Client\Client.csproj</NetWasmUIClientProject>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="NwUi.AspNetCore" Version="x.y.z" />
</ItemGroup>
```

```csharp
var app = WebApplication.Create(args);
if (app.Environment.IsDevelopment())
    app.UseNetWasmUIDevServer();   // live reload: a client change rebuilds it and reloads the browser
app.MapGet("/api/hello", () => "Hello");
app.MapNetWasmUI();               // client files, MIME types and a page for every other path
app.Run();
```

- Every server build publishes the client into `client/` next to the server, and
  `dotnet publish` includes it. Set `NetWasmUIClientFolder` to use another folder name. Debug
  builds use `NetWasmOptimization=O0` for the client, like `nwui-dev`, so rebuilds stay fast;
  set `NetWasmUIClientOptimization` to change it. `NetWasmUIRestoreClient=false` skips restoring the
  client.
- `MapNetWasmUI` serves the client files and answers other extension-less paths with the
  [prerendered](#prerendering) page for the route (`counter.html` for `/counter`), then
  `shell.html`, `404.html` or `index.html`. Map your API before it.
- `UseNetWasmUIDevServer` watches the client and its project references, republishes on change
  and reloads the browser, keeping signal and form state, like `nwui-dev`. Build errors show in
  the error overlay. It needs `dotnet run` (or `dotnet watch --no-hot-reload`) from source.
  A client with `NetWasmUIPrerender` prerenders on every rebuild, which adds a few seconds. The
  server builds the client in its own configuration (`Debug` under `dotnet run` and
  `dotnet watch`), so to prerender only release builds, condition the property in the client
  project:

  ```xml
  <NetWasmUIPrerender Condition="'$(Configuration)' == 'Release'">true</NetWasmUIPrerender>
  ```

  Debug builds then serve the pages without prerendered content, so check prerendering with a
  release build before you deploy.

[`samples/Hosted`](../samples/Hosted/) is a complete example: Blazor-template-style pages, a
weather API, a shared class library and prerendering.

### GitHub Pages

Pages serves files from a sub-path (`https://<user>.github.io/<repo>/`), gzips on the fly and
has no SPA fallback, only a custom `404.html`. So, after publishing:

1. Set `<base href="/<repo>/" />` in `index.html` and keep every asset URL relative.
2. Copy `index.html` to `404.html`: an unknown path then loads the app, and the router renders
   it (the response status is still 404). With [prerendering](#prerendering), set
   `NetWasmUIPrerenderShell` to `404.html` instead, and set `NetWasmUIPrerenderBasePath` to
   `/<repo>/` and the `<base href>` in every page.
3. Add an empty `.nojekyll` and upload the folder without `*.dll` and `*.pdb`.

[`.github/workflows/pages.yml`](../.github/workflows/pages.yml) did this for the project
website before it moved to [netui.dev](https://netui.dev/), a statically generated site on Azure
Static Web Apps (see [`site/README.md`](../site/README.md)).

## Caching

NetWasm's runtime chunks have hashed names (`netwasm.runtime.<hash>.mjs`), but the app's own
files have **stable names** (`browser/App.wasm`, `browser/App.mjs`), so a long
`Cache-Control: max-age` would keep old code after a deploy. Until fingerprinted output is
supported, use `Cache-Control: no-cache` with ETags: browsers revalidate (cheap 304s) and only
download what changed. The hashed `netwasm.runtime.*.mjs` chunks can be served with
`Cache-Control: public, max-age=31536000, immutable`.

Browsers recompile the Wasm on every visit. The NetWasm runtime verifies each artifact's SHA-256
before it calls `WebAssembly.compile`, so the browser's compiled-code cache (which needs
`WebAssembly.compileStreaming`) does not apply. For `samples/Counter` the compile takes about
6 ms, so this costs little.

`browser/deployment.json` contains a `buildFingerprint`. A planned opt-in publish step will move
`browser/` to `v/<fingerprint>/` so hosts can use `Cache-Control: immutable`.

## Keeping the Wasm small

NetWasm compiles a closed world ahead of time, so code size follows what is *reachable*:

- **Avoid `$"…{x}"` with non-string holes in hot paths of library code.** NetWasm's
  interpolation handler goes through `StringBuilder.FormatValue`, which reaches
  `double`/`float`/`decimal` formatting (~60 KB raw). `"width: " + n.ToString() + "%"` costs
  almost nothing.
- **Interface calls make every implementation reachable.** `((IFormattable)x).ToString(…)` pulls
  in all number formatting. `TemplateRuntime.Str<T>` uses `typeof(T)` checks instead, which fold
  away per instantiation.
- **Generic code is not shared.** Each `For<T, TKey>` used to carry its own `Dictionary`,
  `HashSet` and diff (~30 KB raw each); the diff now lives in a non-generic `KeyedList` over boxed
  keys.
- **Avoid culture-aware and case-insensitive string APIs.** `ToLowerInvariant`,
  `char.IsWhiteSpace`/`IsLetter` and any `IndexOf(string, …, StringComparison)` (its switch
  includes the `OrdinalIgnoreCase` path) pull in Unicode casing/category tables. A first version
  of the `Template` scanner grew the benchmark Wasm by ~110 KB raw; ASCII loops brought that down
  to ~12 KB.
- **Prefer `NetWasm.UI.Routing.Url.Encode/Decode`** over `Uri.EscapeDataString`/
  `UnescapeDataString` (~40 KB raw).
- **`event`s with `+=`** pull in multicast delegates; the framework keeps handlers in a `List`.
- **One UTF-8 encoder, not two.** NetWasm.UI reads and writes UTF-8 with a small encoder of its own, which
  keeps `Encoding.UTF8` (about 7 KB Brotli) out of an app that doesn't use it. An app that does use it, often
  through `HttpClient`, `System.Text.Json` or `StreamReader`, can set
  `<NetWasmUIUseSystemUtf8>true</NetWasmUIUseSystemUtf8>`: NetWasm.UI then uses `Encoding.UTF8` as well, so the
  module has one encoder instead of two (514 B less Brotli in the Fetch sample). The compiler folds the
  switch, so the encoder not chosen isn't compiled. If you aren't sure whether your app uses `Encoding.UTF8`,
  publish both ways and keep the smaller. A project that references NetWasm.UI as a project, not as the NwUi
  package, sets the item the property adds instead:
  `<RuntimeHostConfigurationOption Include="NetWasm.UI.UseSystemUtf8" Value="true" Trim="true" />`.

These changes took the demo's `Counter.wasm` from 645 KB (102 KB Brotli) to 463 KB (77 KB Brotli).

To find what is big, look at `bin/Release/net10.0-netwasm/<App>.core.wasm` (before `wasm-opt`, with a
name section) and run `wasm-opt <core.wasm> --print-call-graph` (from the `netwasm.hosttools`
package).
