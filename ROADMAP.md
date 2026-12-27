# NetWasm.UI roadmap

These are priorities, not release dates or a list of available APIs. See the
[guides](docs/README.md) for what works today and the [changelog](CHANGELOG.md) for releases.

## Now: Fullstack Preview

Write a page once, serve it as HTML from ASP.NET Core and let a small Wasm client take over.
`dotnet new netwasm-ui-hosted --fullstack --ssr` creates that app: a Shared page and contract, a
Server that renders it with its data and a Client that hydrates it without a second request.
See [Start from the template](docs/ssr.md#start-from-the-template). All parts are in preview:

- Measure full server renders separately from requests that fall back to client rendering
  ([SsrBench](docs/benchmarks.md#server-rendering)).
- Isolate each render and allow concurrent ASP.NET Core requests with a bounded queue
  ([Concurrent renders](docs/ssr.md#concurrent-renders)).
- Give the client an app builder, app-wide services and opt-in routing
  ([Services](docs/services.md)).
- Generate a browser client and ASP.NET Core endpoints from a shared C# contract: queries, commands
  and streams, in JSON or MessagePack ([Server Functions](docs/server-functions.md)).
- Share active data reads, reuse the server result during hydration and load reads again after a
  command ([Shared queries](docs/data.md)).
- Send events between servers and browsers ([Realtime events](docs/realtime.md)), and refresh other
  users' queries when data changes
  ([Push invalidation](docs/data.md#push-invalidation-from-the-server)).
- Bring these together in the optional `--fullstack` hosted template, checked end to end in CI.
  The existing client, prerendering, SSR and NetWasm server options keep working.

The remaining step is feedback on the preview before the APIs are called stable. See the
[designs](designs/README.md) for the trade-offs and the
[tracking issue](https://github.com/matengo/NetWasm.UI/issues/191) for progress.

## Next

- Connect [commands](docs/server-functions.md) to forms and field errors.
- Generate typed page links on top of the [router](docs/routing.md). Coordinate with the
  [routing design](https://github.com/matengo/NetWasm.UI/issues/109).
- Prefetch data on navigation intent. Keep this distinct from
  [lazy routes](https://github.com/matengo/NetWasm.UI/issues/182) and
  [preloading Wasm code](https://github.com/matengo/NetWasm.UI/pull/190) so an app can choose either.
- Compare smaller browser transports and ways to make the first interaction work sooner.
  Measure bytes, startup and navigation on the same app before changing defaults.

## Exploring

These are questions, not prerequisites for Fullstack Preview.

- Would writing HTML directly from `.nwui` beat the tree renderer after simpler improvements
  to template cloning, reading the page shell and writing the response?
- Can the client claim DOM nodes as it builds, or hydrate only interactive parts of a page?
  Measure the actual code downloaded as well as the DOM work saved.
- Would per-page rendering modes or streaming useful HTML early justify the constraints on
  redirects, response headers and error handling? Keep publish-time work aligned with the
  [prerender hooks proposal](https://github.com/matengo/NetWasm.UI/pull/187).
- Can a NetWasm server safely overlap renders within one WASI instance?

## Other ideas

- **Tools:** `.nwui` markup completion (tags, attributes, components). C# IntelliSense works
  through [SharpLsp](docs/templates.md#intellisense-with-sharplsp).
- **Rendering:** reduce [per-row Wasm work](docs/benchmarks.md#still-open) and investigate
  batching several JS-to-Wasm events in one frame with a microtask.
- **Accessibility:** manage focus and announce route changes after navigation.
- **Size:** report size per feature in CI and explore a smaller JS host for page-only apps.
- **Development:** preserve list and object signals on reload, swap CSS without a reload and
  speed up incremental NetWasm publishing.
- **Production caching:** opt in to publishing `browser/` under `v/<fingerprint>/` using
  `deployment.json`'s `buildFingerprint`. An import map in `index.html` could then point to
  immutable assets without caching old code under stable names.
