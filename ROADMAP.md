# NetWasm.UI roadmap

These are priorities, not release dates or a list of available APIs. See the
[guides](docs/README.md) for what works today and the [changelog](CHANGELOG.md) for releases.

## Now: Fullstack Preview

Write a page once, serve it as HTML from ASP.NET Core and let a small Wasm client take over.
[Server rendering and hydration](docs/ssr.md) already work in preview, and ASP.NET Core
[renders requests concurrently](docs/ssr.md#concurrent-renders) behind a bounded queue.
[Shared queries](docs/data.md) load once per render and hydrate without a second request. The
hosted Weather example still wires up the client, endpoint and data transfer by hand. The next
step is to remove that limitation without adding work to standalone apps.

- Measure full server renders separately from requests that fall back to client rendering.
- Isolate each render and allow concurrent ASP.NET Core requests with a bounded queue.
- Give the client an app builder, app-wide services and opt-in routing.
- Generate a browser client and ASP.NET Core endpoints from a shared C# contract.
- Share active data reads and reuse the server result during hydration.
- Bring these together in an optional `--fullstack` hosted template. Keep the existing
  client, prerendering, SSR and NetWasm server options working.

See the [designs](designs/README.md) for the trade-offs and the
[tracking issue](https://github.com/matengo/NetWasm.UI/issues/191) for progress.

## Next

- Connect typed write operations to forms, field errors and refreshing affected data.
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

- **Tools:** a `.nwui` language server using the generated C# for IntelliSense.
- **Rendering:** reduce [per-row Wasm work](docs/benchmarks.md#still-open) and investigate
  batching several JS-to-Wasm events in one frame with a microtask.
- **Accessibility:** manage focus and announce route changes after navigation.
- **Size:** report size per feature in CI and explore a smaller JS host for page-only apps.
- **Development:** preserve list and object signals on reload, swap CSS without a reload and
  speed up incremental NetWasm publishing.
- **Production caching:** opt in to publishing `browser/` under `v/<fingerprint>/` using
  `deployment.json`'s `buildFingerprint`. An import map in `index.html` could then point to
  immutable assets without caching old code under stable names.
