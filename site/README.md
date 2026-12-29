# netui.dev

The NetWasm.UI website: the guides in [`docs/`](../docs/), the changelog, live examples and
benchmarks. It is a static site generated with NetWasm.UI's server renderer, not a typical
NetWasm.UI app.

## How it works

Every page is **generated to static HTML at build time** by NetWasm.UI's `ServerRenderer`, so
a reader gets a fully rendered page from a CDN: no server, no JavaScript needed to read, and
search engines see everything.

| Project | What it is |
|---|---|
| [`Site.App`](Site.App/) | The components, shared by the generator and the browser: home page, examples, benchmarks, search |
| [`Site.Client`](Site.Client/) | The browser app (`net10.0-netwasm`). It only hydrates the *islands*: the live parts of a page |
| [`Site.Generator`](Site.Generator/) | A console app that writes every page to `site/dist`, and a small dev server |
| [`wwwroot`](wwwroot/) | CSS, `site.js` (search shortcut, copy buttons), `app.mjs` (starts the islands) and [`vendor`](wwwroot/vendor/) (three.js, for the JS interop example) |

- **Guides** (`/docs/<name>/`) are the Markdown files in `docs/`, rendered with Markdig. They
  load no Wasm. The sidebar order and groups are in
  [`SiteMap.cs`](Site.Generator/SiteMap.cs), checked against the table in `docs/README.md`.
  Links between guides become site links; links to other repository files go to GitHub.
- **Islands**: the home page and `/examples/*` are rendered on the server and hydrated in the
  browser (`data-nwui-hydrate`), so the page is visible before the Wasm loads.
- **Search** (Ctrl K or /) loads the Wasm on first use and searches `search-index.txt`, which
  holds every section of every page. Without JavaScript the search button links to a web search.
- **SEO**: a canonical URL, description, Open Graph tags and JSON-LD on every page,
  `sitemap.xml` with git dates, `robots.txt`, `llms.txt` and `llms-full.txt`.
- **Caching**: assets have content hashes in their names (`/assets/site.<hash>.css`,
  `/_app/<hash>/`) and are cached for a year; HTML is revalidated.
- **Diagrams**: ```` ```mermaid ```` blocks become static SVG images at build time (no client
  JavaScript). The SVGs are cached in [`diagrams/`](diagrams) by a hash of their source; commit
  them. Only a new or changed diagram needs Node.js (`npx @mermaid-js/mermaid-cli`); if that
  fails the build prints a warning and shows the source as a code block.

The build fails on a broken link or anchor, a guide missing from `SiteMap.cs`, or a page
without a title or description.

## Build and run

```powershell
pwsh site/build.ps1 -Serve      # http://localhost:8080/
```

`-Tsp` also publishes the route optimizer sample under `/tsp/`, and `-KeptPages` the kept pages
sample under `/kept-pages/` and `-Metro` the metro control room under `/metro/`; `-SkipClient` reuses the last `Site.Client` publish when only docs
or the generator changed. The dev server applies the headers from [`staticwebapp.config.json`](staticwebapp.config.json), including the Content
Security Policy, so problems show up locally.

## Hosting

[`.github/workflows/site.yml`](../.github/workflows/site.yml) builds the site and deploys
`site/dist` to Azure Static Web Apps on every push to `main`. Pull requests that change `site/`
or `docs/` get a preview URL in a comment; those from forks are only built and checked. One-time setup:

1. Create a Static Web App (Free plan is enough) with deployment source "Other".
2. Copy its deployment token into the repository secret `AZURE_STATIC_WEB_APPS_API_TOKEN`.
3. Add `netui.dev` as a custom domain: at the DNS provider, an `ALIAS`/`ANAME` (or `A`) record for
   the apex as the portal shows, plus the `TXT` validation record; add `www.netui.dev` with a
   `CNAME` to the app's default host name. HTTPS certificates are automatic.

The old address, `matengo.github.io/NetWasm.UI`, redirects to netui.dev
([`pages.yml`](../.github/workflows/pages.yml)).
