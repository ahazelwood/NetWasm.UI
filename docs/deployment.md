# Publishing and size

This page covers what `dotnet publish` produces, what to upload, how the first visit is made fast
(preloading and prerendering), how to configure a host, and how to keep the Wasm small. To create
or host an app with a server, see [Set up an app](setup.md).

## Publish a release build

```powershell
dotnet publish -c Release
# → bin/Release/net10.0-netwasm/publish/
```

`Release` uses `NetWasmOptimization=Oz`, the smallest output. The dev server builds `Debug` with
`O0` for fast incremental rebuilds, so its Wasm is several times larger. Run it with `--release` to
see production sizes.

## What to deploy

Deploy your content files (`index.html`, `app.mjs`, CSS, images) and the whole `browser/` folder, or, with
[versioned files](#versioned-files), `v/`, `nwui.version.txt` and `nwui.recover.js`.
The `*.dll` and `*.pdb` files in the publish root are build artifacts and are never downloaded.
`deployment.json` lists every artifact the runtime may load, with its SHA-256.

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

Preloading is on by default: after `dotnet publish`, `NwUi.Browser` adds preload links to the
published `index.html`, so the browser downloads every file of the first visit in parallel. On a
broadband connection, the first render of `samples/Counter` comes in about half the time.

Before `</head>`, it adds `<link rel="modulepreload">` for every module the page loads at startup, and
`<link rel="preload" as="fetch" crossorigin>` for `deployment.json`, the Wasm, the raw adapter,
the JSON sidecars and the type symbols (`<App>.wasm.type-symbols`):

```html
  <!-- nwui:preload -->
  <link rel="preload" as="fetch" crossorigin href="/browser/deployment.json" />
  <link rel="preload" as="fetch" crossorigin href="/browser/MyApp.wasm" />
  ...
  <link rel="modulepreload" href="/browser/netwasm.runtime.page.BV4DeFLi.mjs" />
  <!-- /nwui:preload -->
```

The pieces of an app built with code splitting (`<App>.<piece>.lazy.wasm`) get no link. They load
when first used, or with `PreloadLazy`/`PreloadLazyOn` (see [Lazy routes and views](code-splitting.md)).
Nor do the runtime modules that only run in Web Workers or load when first needed.

The block is regenerated on every publish, because the runtime chunk names are content-hashed. With
`NetWasmUIPreload` set to `false`, the next publish to the same folder removes it.
Links start with `/`, or are relative when the page has a `<base href>`.

| Property | Default | Meaning |
|---|---|---|
| `NetWasmUIPreload` | `true` | Set to `false` to leave `index.html` untouched. |
| `NetWasmUIPreloadHtml` | `$(PublishDir)index.html` | The page to rewrite. Skipped if it does not exist. |
| `NetWasmUIPreloadUrlPrefix` | `/`, or empty with `<base href>` | Prefix for the link URLs. |

### Why it helps

Without hints, the browser discovers the files one import level at a time: `app.mjs` →
`<App>.mjs` → `netwasm.page.mjs` → the runtime chunks → `deployment.json`, and only then the Wasm.
That is about seven round-trips before the largest file starts downloading. Compiling and
instantiating the Wasm takes only a few milliseconds by comparison.

Measured with `samples/Counter` in Chromium, served with Brotli (156 KB in total), with a cold
cache. The table shows the median of 7 runs, as the time to first render, with the time the Wasm
request started in parentheses:

| Network | Without preload | With preload |
|---|---:|---:|
| Local server | 137 ms (Wasm at 60 ms) | 88 ms (Wasm at 10 ms) |
| Broadband: 40 ms RTT, 20 Mbit/s | 703 ms (Wasm at 550 ms) | **315 ms** (Wasm at 61 ms) |
| 4G: 80 ms RTT, 9 Mbit/s, CPU ×2 | 1,187 ms (Wasm at 903 ms) | **558 ms** (Wasm at 108 ms) |

Safari doesn't use the files preloaded with `as="fetch"`, among them the Wasm, and may download them twice
([a WebKit bug](https://bugs.webkit.org/show_bug.cgi?id=236009)). It then also warns that they weren't used. The app works
all the same. If most of your visitors use Safari, measure with `NetWasmUIPreload` set to `false`.

The higher the latency, the bigger the gain, because each import level costs one round-trip. Once
the waterfall is gone, the download size is the limit, so serve Brotli (see [Hosting](#hosting)).

## Prerendering

With prerendering, the browser shows the page's content from the first response, before the Wasm
has run. Turn it on in the app's project file and list the routes:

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

`dotnet publish` then runs the published app once per route, in Node against an in-memory DOM, and
writes the rendered HTML into the mount element:

```html
<div id="app" data-nwui-prerender><!--nwui:prerender--><main>…</main><!--/nwui:prerender--></div>
```

When the app starts, it replaces that markup with its own live DOM, in one step and without a blank
frame. With `NetWasmUIHydrate`, it adopts the markup instead (see
[Hydrate prerendered pages](#hydrate-prerendered-pages)).

Prerendering is static: one HTML file per route, made at publish time. To render each request with
its own data, use [server-side rendering](ssr.md).

### Output files and titles

- `/about` is written to `about.html`, because GitHub Pages, Netlify and Cloudflare Pages serve
  `/about` from that file. Set `Output` on the route item to pick another file.
- If the app sets `document.title` while it renders (a route title or a `PageTitle`, see
  [Titles and meta](routing.md#titles-and-meta)), that title goes into the page's `<title>` as
  well; otherwise `index.html`'s title stays. The page keeps `index.html`'s title in a
  `<meta name="nwui-title">` after it, so the app can restore it on a page without a title, and a
  second publish starts again from the original.

### Hydrate prerendered pages

Before the app starts, links work as plain links, but event handlers do nothing. By default, the
app then replaces the prerendered markup, which loses focus and anything typed into the page.

Set `NetWasmUIHydrate` to `true` to *hydrate* the markup instead: the app adopts the prerendered
nodes rather than building them again, as with [server-side rendering](ssr.md#hydration), so focus
and typed text survive startup.

```xml
<NetWasmUIHydrate>true</NetWasmUIHydrate>
```

Prerendering then also writes `nwui.hydrate.js` (about 1 KB Brotli) next to the pages, and they
load it. It's a file, not an inline script, so a Content Security Policy with `script-src 'self'`
allows it. Without the property, nothing more is written or loaded.

If the first client render differs from the snapshot (for example with data from `localStorage`),
those nodes are replaced, and the console shows a warning.

### What a prerendered page can show

- **Render from initial state.** The snapshot is taken once rendering stops, after at most 3 s.
  Only file reads relative to the page succeed. Anything from `localStorage`, the user, or a remote
  API shows its initial or loading state.
- **Browser APIs are absent.** `document` is a stub (`title`, `baseURI`), and there is no
  `window`. Guard custom `[JSImport]` modules that use them. A route that throws is reported as a
  build warning, and its page is left as it was.
- **Times are in UTC**, for `UserTime` and in JavaScript modules, whatever the build machine's time
  zone is. The app shows the user's time when it starts.
- **Unlisted paths get the bare page**, if the host serves `NetWasmUIPrerenderShell` (e.g.
  `404.html`) for unknown paths. Without a shell, they get `index.html`, so the home page shows
  briefly before the router renders the deep link.
- **Hide loading screens with CSS.** Use `body:has(#app > *) .loading { display: none; }`.

The mount element must be an empty element selected by `#id`, as in `app.Mount<App>("#app")`.

Prerendering needs Node with Wasm exception handling. By default, the build uses the Node that
NetWasm bundles, and falls back to `node` on the `PATH` (22 or later).

### Prerendering properties

| Property | Default | Meaning |
|---|---|---|
| `NetWasmUIPrerender` | `false` | Set to `true` to prerender. Turned off again, the next publish to the same folder removes the content from the pages; the page of another route stays, without it. |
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

### Why Node and not .NET?

The core library also builds for regular .NET (`net10.0`), so the first screen could be rendered by
CoreCLR. The unit tests already do that against a fake DOM. The build runs the published Wasm in
Node instead, for these reasons:

- **The snapshot comes from the shipped code.** Node runs the files that the browser downloads.
  That includes the NetWasm-compiled and trimmed Wasm, the generated JavaScript glue, and the app's
  own `[JSImport]` modules. A CoreCLR render would test a second build, and its BCL, trimming and
  globalization can differ.
- **No change to the app.** A .NET render would need the app to multi-target `net10.0-netwasm`
  and `net11.0`. Every `[JSImport]` (history, storage, custom modules) would have to be stubbed or
  guarded, because CoreCLR has no JavaScript host.
- **No extra dependency.** NetWasm already ships Node for its own tooling, and the targets use it
  (`NetWasmRunNodeCommand`). Nothing more needs to be installed.

A .NET renderer would have these advantages:

- **No Node step.** It would probably be faster, because no Wasm is compiled and no process is
  started per route.
- **Per-request rendering.** The same renderer can run inside a server and render each request.
  [Server-side rendering](ssr.md) does this, with its own C# renderer.
- **Plain .NET exceptions.** Errors in an app's render would come with managed stack traces.

It would cost two builds per app, a C# HTML serializer (the counterpart of `serialize` in
`prerender.mjs`), and possible differences between the two runtimes. So publish-time prerendering
stays in Node. [Hydration](#hydrate-prerendered-pages) works the same way with either approach,
because it only depends on the HTML that reaches the browser.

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

About 15–20 KB of the Wasm is the `async`/`Task` machinery that the form's async submit pulls in.
An app without `async` is correspondingly smaller. See [Benchmarks](benchmarks.md) for a comparison
with SolidJS, React and Blazor.

### Measure your app's size

```shell
node tools/size-report/size-report.mjs bin/Release/net10.0-netwasm/publish --name MyApp
```

To see what makes the Wasm big, see [Keeping the Wasm small](#keeping-the-wasm-small).

### Size budget

CI publishes `samples/Counter` with `Oz` and fails when its raw or Brotli size exceeds the limits
in [`size-budget.json`](../size-budget.json). If a pull request grows the app on purpose, raise the
budget in the same pull request and say why. `--write-budget` writes the current sizes plus 1 %,
rounded up to whole KiB.

## Hosting

Any static file host works if it does three things:

1. **MIME types**: `.wasm` as `application/wasm`, `.mjs` as `text/javascript`, `.json` as
   `application/json`. Browsers refuse modules served with the wrong type.
2. **Compression**: serve Brotli (or at least gzip). Without it, the page is about 5× larger.
   Pre-compress at deploy time (`brotli -q 11`) if the host does not compress on the fly. An ASP.NET Core
   server with `NwUi.AspNetCore` [does this by itself](#aspnet-core-with-an-api-on-the-same-origin).
3. **SPA fallback**: return `index.html` for extension-less paths that are not files, so that deep
   links like `/todos/3` work. Asset URLs in `index.html` and `app.mjs` must be absolute
   (`/app.mjs`, `/browser/App.mjs`), or relative to a `<base href>`.

To serve the app under a sub-path, see [base path](routing.md#hosting-and-base-path). Also send a
Content Security Policy; [Security](security.md#content-security-policy) has one that works.

### nginx

```nginx
types { application/wasm wasm; text/javascript mjs; }
brotli_static on;   # or gzip_static on;
location / { try_files $uri /index.html; }
```

### ASP.NET Core, serving the publish folder

```csharp
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["text/javascript", "application/wasm"]);
});

var app = builder.Build();
var types = new FileExtensionContentTypeProvider();
types.Mappings[".mjs"] = "text/javascript";
types.Mappings[".wasm"] = "application/wasm";
types.Mappings[".type-symbols"] = "application/octet-stream";
var files = new StaticFileOptions
{
    ContentTypeProvider = types,
    // See "Caching" below.
    OnPrepareResponse = file => file.Context.Response.Headers.CacheControl =
        file.Context.Response.StatusCode >= 400 ? "no-cache"
        : file.Context.Request.Path.StartsWithSegments("/v") ? "public, max-age=31536000, immutable"
        : file.Context.Request.Path == "/nwui.recover.js" ? "public, max-age=86400"
        : "no-cache",
};
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles(files);
app.MapFallbackToFile("index.html", files);
app.Run();
```

`tools/DevServer` (`nwui-dev`) is a working Kestrel reference with compression, MIME types and
fallback. It is a development server; do not use it in production.

### ASP.NET Core with an API on the same origin

`NwUi.AspNetCore` serves the client from the ASP.NET Core server that has your API. The server's
project file points at the client with `NetWasmUIClientProject`, and `Program.cs` calls
`MapNetWasmUI()` after the API. [ASP.NET Core server](setup.md#aspnet-core-server) shows the
template and the code; [Existing ASP.NET Core app](setup.md#existing-aspnet-core-app) adds a client
to an app you already have. How the pieces behave:

- **Client publishing.** Every server build publishes the client into `client/` next to the
  server, and `dotnet publish` includes it. Set `NetWasmUIClientFolder` to use another folder name.
  Debug builds use `NetWasmOptimization=O0` for the client, like `nwui-dev`, so rebuilds stay fast;
  set `NetWasmUIClientOptimization` to change it. `NetWasmUIRestoreClient=false` skips restoring
  the client.
- **Another build folder.** `NetWasmUIClientDir` sets the folder the client is built into, relative to the server
  project, instead of `NetWasmUIClientFolder` in the build output. Three things to know:
  - **It is emptied on every build**, so give it a folder of its own. The build stops with an error, before it deletes
    anything, if the folder contains a project or the server's output, or has files in it that aren't a client from an
    earlier build.
  - **Pass the same folder to `MapNetWasmUI(clientPath)`**, or the server says at startup that the client was not found
    (or serves an old one). `clientPath` is relative to the server's output directory, not to the project, so a full
    path is the simplest.
  - **`dotnet publish` still puts the client in `NetWasmUIClientFolder`** (`client/`), so the deployed server needs that
    path: `app.MapNetWasmUI(app.Environment.IsDevelopment() ? devClientPath : "client")`.
- **Client files and pages.** `MapNetWasmUI` serves the client files. It answers other
  extension-less paths with the [prerendered](#prerendering) page for the route (`counter.html`
  for `/counter`), then `shell.html`, `404.html` or `index.html`. Map your API before it.
- **Compression.** `dotnet publish` writes a Brotli file next to each client file that compresses
  (`app.wasm.br`), and `MapNetWasmUI` sends it to browsers that accept Brotli, also in an app
  without `UseResponseCompression`. These files are smaller than what the response compression
  middleware makes at its default, fastest level: on .NET 10, the JavaScript and Wasm of
  `samples/Counter` are 142 KB instead of 214 KB, and the server compresses neither per request.
  The middleware still compresses pages, API responses, and client files for browsers without
  Brotli. Development builds are not precompressed. A client file that already has a `.br` file next to
  it keeps that one. `NetWasmUICompressClient=false` in the server's project file turns it off; use that
  too if publishing with a newer .NET SDK fails with `MSB4036` or `MSB4064` for `BrotliCompress`, a task
  of the SDK that it may change.
- **Live reload.** `UseNetWasmUIDevServer` watches the client and its project references,
  republishes on change and reloads the browser, keeping signal and form state, like `nwui-dev`.
  Build errors show in the error overlay. It needs `dotnet run` (or
  `dotnet watch --no-hot-reload`) from source.

A client with `NetWasmUIPrerender` prerenders on every rebuild, which adds a few seconds. The
server builds the client in its own configuration (`Debug` under `dotnet run` and `dotnet watch`).
To prerender only release builds, condition the property in the client project:

```xml
<NetWasmUIPrerender Condition="'$(Configuration)' == 'Release'">true</NetWasmUIPrerender>
```

Debug builds then serve the pages without prerendered content, so check prerendering with a
release build before you deploy.

[`samples/Hosted`](../samples/Hosted/) is a complete example: Blazor-template-style pages, a
weather API, a shared class library and prerendering. To render every request on the server, see
[server-side rendering](ssr.md).

### GitHub Pages

GitHub Pages serves files from a sub-path (`https://<user>.github.io/<repo>/`), gzips on the fly
and has no SPA fallback, only a custom `404.html`. So, after publishing:

1. Set `<base href="/<repo>/" />` in `index.html` and keep every asset URL relative.
2. Copy `index.html` to `404.html`: an unknown path then loads the app, and the router renders it
   (the response status is still 404). With [prerendering](#prerendering), set
   `NetWasmUIPrerenderShell` to `404.html` instead, and set `NetWasmUIPrerenderBasePath` to
   `/<repo>/` and the `<base href>` in every page.
3. Add an empty `.nojekyll` and upload the folder without `*.dll` and `*.pdb`.

[`.github/workflows/pages.yml`](../.github/workflows/pages.yml) did this for the project website
before it moved to [netui.dev](https://netui.dev/), a statically generated site on Azure Static Web
Apps (see [`site/README.md`](../site/README.md)).

## Caching

Publish with [versioned files](#versioned-files), and send these headers:

| Path | `Cache-Control` |
|---|---|
| `/v/…` | `public, max-age=31536000, immutable` |
| `/nwui.recover.js` | `public, max-age=86400`: it runs before the app, and an old copy works |
| Everything else, above all the pages and `nwui.version.txt` | `no-cache` (with an ETag or `Last-Modified` for cheap 304s) |

Without versioned files, send `no-cache` for everything. The app's own files then have **stable names**
(`browser/App.wasm`, `browser/App.mjs`), so a long `max-age` keeps old code after a deployment.

### Versioned files

```xml
<PropertyGroup Condition="'$(Configuration)' == 'Release'">
  <NetWasmUIVersionedFiles>true</NetWasmUIVersionedFiles>
</PropertyGroup>
```

`dotnet publish` then moves `browser/` into `v/<version>/`, puts a copy of the other files the pages load
there, and points the pages at that folder. The version is a hash of those files, so a new version has new
URLs. After a deployment, a visit or a normal reload gets the whole new app; nobody has to clear a
cache. The same files give the same version. The templates turn this on for Release.

```text
index.html               loads v/3f0c…/app.mjs
app.mjs, app.css, …      where they were, for pages of your own that use them
nwui.version.txt         the version that is online
nwui.recover.js          see below
v/3f0c1b7a9d2e4f60/      app.mjs, app.css, browser/…
```

- **Which files.** The scripts, stylesheets and icons in the pages' tags, and what those import (`import`,
  `new URL("…", import.meta.url)`, `url(…)`, `@import`). They get a second address below `v/`, also those of a page
  your host protects by its path: keep secrets out of them. Every other file has only its own address.
  All of `browser/` moves, so a rule your host has for `/browser/*` must name `/v/*/browser/*` instead.
- **Images and other files in templates**: see [below](#images-and-other-files-in-templates).
- **Files a script finds as it runs**, such as ``import(`./lang/${name}.js`)``, can't be seen. Publishing warns about
  such a script. Add the files: `<NetWasmUIVersionedFile Include="lang" />`.
- **Turning it off again** needs no clean-up: the next publish to the same folder puts the scripts and pages back as they
  were, and removes `v/`, `nwui.version.txt` and `nwui.recover.js`.
- **`v/` is taken.** Publishing stops if the app has a folder `v` of its own.
- **Deploy in one step**, as most hosts do, or in this order: `v/` and the other files, then the pages, and
  `nwui.version.txt` last. A page that comes first points at files that aren't there yet. A version
  file that comes first makes an old page reload before there is a new one.
- **Several servers, updated one after another:** a visitor can get the new page from one server and ask another, which
  doesn't have the new version yet, for its files. The app then doesn't start. Put the new `v/<version>/` on every server
  before any of them gets the new pages, have the load balancer keep each visitor on one server, or switch all servers at
  once. Build once, and deploy that build to all of them.
- **`nwui.recover.js`** is for a page the browser kept from before, whose version is no longer online. When its files
  fail to load, the script asks which version is online and reloads the page, once.
  `NetWasmUIVersionRecovery=false` leaves it out.
- **The first time**, `browser/` goes away, and a page that is open then can't load its lazy pieces or workers. To avoid
  that, leave the old `browser/` on the host for some days, and also a rule your host has for `/browser/*`.
- **A service worker of your own** must not answer for the pages or `nwui.version.txt` from its cache, or the app stays on
  the old version.

`MapNetWasmUI` and the templates' NetWasm server send the headers above. On other hosts:

```nginx
# nginx
map $uri $nwui_cache {   # beside the server block
  default "no-cache";
  "~^/v/[0-9a-f]{16}/" "public, max-age=31536000, immutable";
  "/nwui.recover.js" "public, max-age=86400";
}
# In the server block, beside your security headers: a location with an add_header of its own loses all of those.
add_header Cache-Control $nwui_cache;
location /v/ { try_files $uri =404; }
location / { try_files $uri /index.html; }
```

```text
# Cloudflare Pages: a file named _headers
/*
  Cache-Control: no-cache
/v/*
  ! Cache-Control
  Cache-Control: public, max-age=31536000, immutable
/nwui.recover.js
  ! Cache-Control
  Cache-Control: public, max-age=86400
```

Cloudflare Pages sends `index.html` for a missing file. Add a file `v/404.html` to the site, with any text, and it sends that
one with status 404 for what is missing below `v/`.

```text
# Netlify: a file named _headers. Other files get "max-age=0, must-revalidate" by themselves.
/v/*
  Cache-Control: public, max-age=31536000, immutable
/nwui.recover.js
  Cache-Control: public, max-age=86400
```

If Netlify's `_redirects` has `/* /index.html 200`, put `/v/* /404.html 404` on a line before it.

```json
// Azure Static Web Apps: staticwebapp.config.json
{
  "routes": [
    { "route": "/v/*", "headers": { "Cache-Control": "public, max-age=31536000, immutable" } },
    { "route": "/nwui.recover.js", "headers": { "Cache-Control": "public, max-age=86400" } }
  ],
  "navigationFallback": { "rewrite": "/index.html", "exclude": ["/v/*"] },
  "globalHeaders": { "Cache-Control": "no-cache" }
}
```

```xml
<!-- IIS: web.config in the published folder. The rewrite rule needs the URL Rewrite module. -->
<configuration>
  <system.webServer>
    <staticContent>
      <remove fileExtension=".mjs" />
      <mimeMap fileExtension=".mjs" mimeType="text/javascript" />
      <remove fileExtension=".wasm" />
      <mimeMap fileExtension=".wasm" mimeType="application/wasm" />
      <remove fileExtension=".type-symbols" />
      <mimeMap fileExtension=".type-symbols" mimeType="application/octet-stream" />
      <clientCache cacheControlMode="DisableCache" />   <!-- sends no-cache -->
    </staticContent>
    <rewrite>
      <rules>
        <rule name="App pages">
          <match url="^(?!v/)" />
          <conditions><add input="{REQUEST_FILENAME}" matchType="IsFile" negate="true" /></conditions>
          <action type="Rewrite" url="index.html" />
        </rule>
      </rules>
    </rewrite>
  </system.webServer>
  <location path="v">
    <system.webServer>
      <staticContent><clientCache cacheControlMode="UseMaxAge" cacheControlMaxAge="365.00:00:00" /></staticContent>
    </system.webServer>
  </location>
  <location path="nwui.recover.js">
    <system.webServer>
      <staticContent><clientCache cacheControlMode="UseMaxAge" cacheControlMaxAge="1.00:00:00" /></staticContent>
    </system.webServer>
  </location>
</configuration>
```

```shell
# Amazon S3, where each file gets its header when it is uploaded
aws s3 sync out/v s3://BUCKET/v --cache-control "public, max-age=31536000, immutable"
# cp and not sync, which skips a page of the same size that isn't newer than the one online.
aws s3 cp out s3://BUCKET --recursive --exclude "v/*" --exclude "*.html" --exclude nwui.version.txt --exclude nwui.recover.js --cache-control no-cache
aws s3 cp out s3://BUCKET --recursive --exclude "*" --include nwui.recover.js --cache-control "public, max-age=86400"
aws s3 cp out s3://BUCKET --recursive --exclude "*" --include "*.html" --exclude "v/*" --cache-control no-cache
aws s3 cp out/nwui.version.txt s3://BUCKET/ --cache-control no-cache
```

With CloudFront, don't answer errors with `index.html`: that setting is for the whole site, so also for `v/`. Use a
CloudFront function that sends addresses without a file extension to `/index.html`.

A missing file below `v/` must be a 404, not `index.html`. GitHub Pages lets a browser keep every file for ten
minutes and that can't be changed: a new version shows up after at most that time.

### Images and other files in templates

Start the address with `~/`, which is the app's root, and list the file or its folder:

```html
<img src="~/images/logo.svg" alt="Shop">
```

```xml
<NetWasmUIVersionedFile Include="images" />
```

The image then loads from `v/<version>/images/logo.svg`, and browsers may keep it. A file that isn't listed, the dev server and
an app without versioned files give the plain address, `/images/logo.svg`. For an app served under `/shop/`, both start with
`/shop/`. In C#, and for a component's property, use `Asset`: `<Avatar Image="@Asset("images/ann.png")" />`.

- **Where `~/` works:** in `src`, `srcset` and `poster`, in `data` on `<object>`, and in `href` on `<link>` and SVG's `<use>`,
  `<image>` and `<feImage>`, with code too: `src="~/flags/@(code).svg"`. Not on `<a>`: people keep the address of a link.
- **A value from a user in a `srcset`** needs `Uri.EscapeDataString`: `srcset="~/img/@(Uri.EscapeDataString(name)).png 2x"`. As in
  any `srcset`, a space or comma in it would start another image, which may be on another site.
- **Stylesheets need none of this.** Write `url(images/back.png)`, relative to the stylesheet: publishing finds it, and it needs
  no item. `~/` means nothing there.
- **Pages keep their plain address**, also in a listed folder: `~/docs/terms.html` never has a version.
- **List a folder** and not a pattern like `images\**`: each page carries the list, and a pattern puts every file in it.
- **Call `Asset` in `Build`**, not in a constructor or a field: before the app starts, it throws.
- **Each version has new addresses for all listed files**, so it suits icons and small images better than large photos.
- **Rendering on a server other than ASP.NET Core:** set `ServerRenderOptions.Page` to the client's `index.html`.

### Tell the user about a new version

A page that stays open keeps running its version. Put a `<VersionNotice />` in the root component, and it says so once
another one is online, with a button that reloads the page:

```razor
<VersionNotice />
```

To write the message yourself, give it content. `Required` is optional: a message for when the running version is no longer
online, so parts of the app may fail to load.

```razor
<VersionNotice class="toast" Interval="@TimeSpan.FromMinutes(10)">
    <strong>We've made some improvements.</strong>
    <button @onclick="AppVersion.Reload">Update now</button>
    <template slot="Required">
        <p>This version has ended. <button @onclick="AppVersion.Reload">Update</button></p>
    </template>
</VersionNotice>
```

- It checks when the page is seen again, and every hour meanwhile. `Interval` changes the hour.
- **A "Later" button** hides the notice until the page is loaded again, or until its version has ended:

```razor
<VersionNotice hidden="@(later.Value && !AppVersion.UpdateRequired.Value)">
    A new version is online.
    <button @onclick="AppVersion.Reload">Reload</button>
    <button @onclick="() => later.Value = true">Later</button>
</VersionNotice>

@code {
    private readonly Signal<bool> later = new(false);
}
```

- The message is in a `<div class="nwui-version-notice">`, which gets the tag's `class`, `id` and other attributes too. It has
  no style of its own. For a bar at the bottom of the window, as Blazor's error message:

```css
.nwui-version-notice {
    position: fixed;
    inset: auto 0 0;
    padding: 0.75rem 1.25rem;
    background: lightyellow;
    color: black;
    box-shadow: 0 -1px 2px rgb(0 0 0 / 20%);
}
```

- Screen readers read the message when it appears.
- Every message is your own content, so it can be in the user's language. The default one is in English.

For full control, use `AppVersion`, which the notice is made of:

```csharp
AppVersion.Watch();     // when the page is seen again; Watch(TimeSpan.FromMinutes(10)) also asks meanwhile
return Div(
    When(() => AppVersion.UpdateAvailable.Value, () =>
        P("A new version is online. ", Button("Reload", OnClick(AppVersion.Reload)))),
    …);
```

- `UpdateRequired` is true when the running version is no longer online, so a page or worker that isn't loaded
  yet may fail.
- `ReloadOr(error.Reset)` asks now, for example [when a piece fails to load](code-splitting.md#after-a-new-deployment): it
  reloads the page if another version is online, and else calls what you pass.
- `await CheckAsync()` asks now too, for code that is asynchronous already, for example when a
  server function answers [`ContractMismatch`](server-functions.md#keep-an-operation-for-open-pages).
- Nothing reloads by itself. `TryAutoReload()` does it for an app where nothing can be lost, once per version.
- **To reload when the user goes to another page**, put this in the root component, beside `Watch()`. The new version then
  opens the new page. What the app keeps only in memory is lost.

  ```csharp
  var page = new Computed<string>(() => Router.Current!.PathName);     // doesn't change with the query
  new Effect(() =>
  {
      _ = page.Value;
      AppVersion.TryAutoReload();      // only if a check found another version
  });
  ```
- A check asks for `nwui.version.txt`. `Watch` does it at most about once a minute, however many there are, and never while
  the page is hidden; `CheckAsync()` and `ReloadOr` always do. If that fails, nothing changes. Apps that don't use `AppVersion` don't download any of it.

In tests, `TestRenderer.DeployNewVersion()` puts another version online.

### Name your versions

`AppVersion.Name` is the running version's name, to show to people:

```razor
<footer>Version @(AppVersion.Name ?? "development")</footer>
```

Without a name of your own it is the version itself, such as `3f0c1b7a9d2e4f60`. To choose the name:

```xml
<NetWasmUIVersionName>2.4.*</NetWasmUIVersionName>
```

- **A fixed name** has up to 64 letters, digits and `.`, `_`, `+` or `-`: `2.4.1`, a date or a commit. It can come from the
  build: `dotnet publish -c Release -p:NetWasmUIVersionName="$TAG"`. Only for tags of people
  you trust: a `;` in one sets other build properties.
- **`2.4.*` is filled in** as in a .NET `AssemblyVersion`: `2.4.9860.21600` has the days since 1 January 2000 and half the
  seconds since midnight, in UTC. `2.4.1.*` fills in only the last number, which starts again each day. Numbers go up, but
  not by one, and publishing the same source again changes the pages.
- **The folder keeps its own name**, so a name used twice can't bring old files back. Publishing the same files with
  another name changes only the pages. `AppVersion.Current` is the folder's name.
- **Everyone can read the names** in `nwui.version.txt`, also those of the kept versions: no customer or branch names.
- **For error reports**, send the name along: `App.OnError = ex => Report(AppVersion.Name ?? "development", ex);`. For a
  server's log, [send it with each call](server-functions.md#send-the-apps-version-with-each-call).

`Name` and `Current` are null on the dev server, in an app without versioned files, and in HTML that is prerendered or that a
server renders. For such pages, write `?? ""`: visitors would see "development" until the app starts.

### Keep older versions online

A page that is open during a deployment may still need a lazy piece or a worker of its version. Give
publishing the folder of the last publish, and it keeps that version beside the new one:

```shell
dotnet publish -c Release -o out/new -p:NetWasmUIPreviousPublish="$PWD/out/current"
```

| Property | Default | |
|---|---|---|
| `NetWasmUIPreviousPublish` | | The folder of the last publish; for an ASP.NET Core server, the `client` folder in it. Use a full path: another one starts at the folder of the client's project, while `-o` starts where you run the command. If the folder doesn't exist, publishing warns. Not the folder you publish to. |
| `NetWasmUIKeepVersionsDays` | `14` | How long a version stays, from when it was replaced. `0` keeps none. |
| `NetWasmUIKeepVersionsMax` | `10` | How many older versions stay. If you deploy so often that this is less than a day, raise it. |

In CI, keep each publish as an artifact and download the last one first. In a GitHub Actions workflow `deploy.yml` that runs
on a push to `main`:

```yaml
permissions: { contents: read, actions: read }
concurrency: deploy      # one at a time, so each finds the publish before it
steps:
  - uses: actions/checkout@v4
  - name: Get the last publish (there may be none)
    env: { GH_TOKEN: "${{ github.token }}" }
    # --event push: a pull request's branch can be called main too, and its files must not go online.
    run: |
      mkdir -p last      # for an ASP.NET Core server last/client: publishing warns about a folder that isn't there
      id=$(gh run list --workflow deploy.yml --branch main --event push --status success --limit 1 --json databaseId --jq '.[0].databaseId // empty')
      if [ -n "$id" ]; then gh run download "$id" --name site --dir "$PWD/last" || echo "::warning::The last publish is gone, so no older version stays."; fi
  - run: dotnet publish MyApp -c Release -o "$PWD/site" -p:NetWasmUIPreviousPublish="$PWD/last"
  - uses: actions/upload-artifact@v4
    with: { name: site, path: site, retention-days: 30 }
  # Then deploy the folder site.
```

For an ASP.NET Core server, give it `$PWD/last/client`. Whoever can read the repository can download the artifact, so it must not
have secrets. It may not be what is online: after a rollback, or a security fix you deployed another way, publish the next one with
`NetWasmUIKeepVersionsDays=0`, or the withdrawn version comes back as an older one.

The templates' NetWasm server has the client inside it: after each publish, copy the client from the server project's
`obj/nwui-client/Release`, which every build empties, and give the next publish that copy.

Versions are removed when you publish, not by a timer. New visits always get the current version; server operations must
[stay too](server-functions.md#keep-an-operation-for-open-pages) if an older page calls them.

If the app has a security problem, publish the fix with `NetWasmUIKeepVersionsDays=0`, so the new folder doesn't
have the old version. Then delete the old `v/<version>/` on the host as well, if deploying only adds files, and empty your
CDN's cache: it may keep that folder for a year. Publish a server to a new or empty folder: `-o` to one you used before leaves
the old `client/v/<version>/` there.

### Publish only changed files

For a change to a stylesheet, an image or a script the page loads, the app doesn't have to be compiled again:

```shell
dotnet msbuild -restore -t:NetWasmUIPublishFiles -p:Configuration=Release -p:NetWasmUIPreviousPublish=out/current/ -p:PublishDir=out/new/
```

This copies the last publish to a new folder, puts in the files the project publishes as they
are now, and makes a new version of the result. The last version stays beside it, and you can go back to it. Both paths are
relative to the project, and the new folder must be empty or not there yet.

- **What it leaves as it was:** the C# and `.nwui` files, the pages (`index.html`, and prerendered ones), the app's
  JavaScript modules (`NetWasmJavaScriptModule`), and the files of the libraries the app uses. Those need a normal
  publish. A module that is newer than the last publish gives a warning. A file you deleted from the project stays.
- **A file a build step makes**, such as a compiled stylesheet, is included when its targets are in
  `NetWasmUIPublishFilesDependsOn`. They run first, and the `NetWasmSiteFile` items they add are published. The app's own
  `NwUiAsset` files, and what `NwUiPrepareAssetsDependsOn` makes for them, are included already. In the project file:

  ```xml
  <PropertyGroup>
    <NetWasmUIPublishFilesDependsOn>$(NetWasmUIPublishFilesDependsOn);BuildStyles;AddStyles</NetWasmUIPublishFilesDependsOn>
  </PropertyGroup>
  ```

- **Everything the pages load gets a new URL**, also what didn't change, so a returning visitor loads the app once more.
  A file that keeps its own address, such as an image only C# names, makes no new version.
- **With `MapNetWasmUI`**, use the server's `client` folder for both and copy the rest of the server beside it. The pages, a changed
  file, and scripts and stylesheets with addresses in them have no Brotli copy until the next normal publish. Start the server again after deploying: it reads the pages and
  the list of compressed files once.
- **The templates' NetWasm server** has the files inside it and needs a normal publish.

### Go back to an earlier version

A kept version can be put back without building it again:

```shell
dotnet msbuild -t:NetWasmUIRollback -p:NetWasmUIRollbackTo=2.4.0 -p:PublishDir=out/new/
```

`nwui.version.txt` lists the versions and their names; either works here. This restores that version's pages, removes the current version and changes nothing
if the version isn't there. Then deploy the folder, and publish the next version to another one. Pages that run the withdrawn version see `UpdateRequired`, as for a
new version. Files that aren't versioned and the server stay as they are: roll those back yourself.

The pages for this are in `v/<version>/nwui.pages/`. `MapNetWasmUI` and the templates' NetWasm server never send them. If another host protects some
pages by their path, have it refuse `/v/*/nwui.pages/*` as well.

**Data in the browser stays too.** The earlier version reads what the later one wrote to `localStorage` or IndexedDB, also when
two tabs run two versions. So only add fields, ignore those you don't know, or use a new key when the format changes.

### Compiling

Browsers recompile the Wasm on every visit. The NetWasm runtime verifies each artifact's SHA-256
before it calls `WebAssembly.compile`, so the browser's compiled-code cache (which needs
`WebAssembly.compileStreaming`) does not apply. For `samples/Counter` the compile takes about
6 ms, so this costs little.

## Keeping the Wasm small

NetWasm compiles a closed world ahead of time, so code size follows what is *reachable* from your
code. These patterns make a big difference:

- **Avoid `$"…{x}"` with non-string holes in hot paths of library code.** NetWasm's interpolation
  handler goes through `StringBuilder.FormatValue`, which reaches `double`/`float`/`decimal`
  formatting (~60 KB raw). `"width: " + n.ToString() + "%"` costs almost nothing.
- **Interface calls make every implementation reachable.** `((IFormattable)x).ToString(…)` pulls
  in all number formatting. `TemplateRuntime.Str<T>` uses `typeof(T)` checks instead, which fold
  away per instantiation.
- **Generic code is not shared.** Each `For<T, TKey>` used to carry its own `Dictionary`,
  `HashSet` and diff (~30 KB raw each); the diff now lives in a non-generic `KeyedList` over boxed
  keys.
- **Avoid culture-aware and case-insensitive string APIs.** `ToLowerInvariant`,
  `char.IsWhiteSpace`/`IsLetter` and any `IndexOf(string, …, StringComparison)` (its switch
  includes the `OrdinalIgnoreCase` path) pull in Unicode casing/category tables. A first version of
  the `Template` scanner grew the benchmark Wasm by ~110 KB raw; ASCII loops brought that down to
  ~12 KB.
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

### Find what is big

Look at `bin/Release/net10.0-netwasm/<App>.core.wasm` (before `wasm-opt`, with a name section) and
run `wasm-opt <core.wasm> --print-call-graph` (from the `netwasm.hosttools` package).
