# Compatibility and versioning

This page lists which NetWasm.Sdk, .NET SDK and browsers each NetWasm.UI version needs, how to
upgrade from the old `netwasm0.1` target framework, and what the version numbers promise.

## Supported versions

Use the NetWasm.Sdk version in the row of your NetWasm.UI version:

| NetWasm.UI | NetWasm.Sdk | Target framework | .NET SDK |
|---|---|---|---|
| 0.26.x | 0.18.1 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.25.x | 0.18.1 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.24.x | 0.18.1 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.23.x | 0.17.0 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.22.x | 0.17.0 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.21.x | 0.16.1 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.20.x | 0.16.0 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.19.x | 0.16.0 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.18.x | 0.15.2 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.17.x | 0.15.2 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.16.x | 0.15.2 | `net10.0-netwasm` | 10.0.3xx or 11.0.x |
| 0.15.x | 0.14.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.14.x | 0.14.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.13.x | 0.14.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.12.x | 0.14.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.11.x | 0.14.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.10.x | 0.14.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.9.x | 0.13.0 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.6.x–0.8.x | 0.12.2 | `netwasm0.1` | 10.0.3xx or 11.0.x |
| 0.5.x | 0.11.1 | `netwasm0.1` | 10.0.3xx |
| 0.1.x–0.4.x | 0.10.7 | `netwasm0.1` | 10.0.3xx |

The NetWasm.Sdk version is set in `global.json`, under `msbuild-sdks`:

```json
{
  "msbuild-sdks": {
    "NetWasm.Sdk": "0.18.1"
  }
}
```

The template pins the version from this table. A newer NetWasm.Sdk patch release usually works. A
new NetWasm.Sdk minor version may change the import/export conventions: wait for a NetWasm.UI
release that supports it.

## Upgrading from `netwasm0.1`

NetWasm.Sdk 0.15 replaces the `netwasm0.1` target framework with `net10.0-netwasm`. It is a .NET
platform target framework, like `net10.0-android`. NetWasm.UI 0.16 and later are built for it.
Move an app in one change:

1. **Pin the SDK.** In `global.json`, set `"msbuild-sdks": { "NetWasm.Sdk": "0.18.1" }`.
2. **Change the target framework.** In every app, worker and library project that targets
   `netwasm0.1`, change `<TargetFramework>netwasm0.1</TargetFramework>` to
   `<TargetFramework>net10.0-netwasm</TargetFramework>`. Replace `netwasm0.1` with
   `net10.0-netwasm` in any `<TargetFrameworks>` list too. Projects that target `netstandard2.1`,
   `netstandard2.0` or `net10.0` do not change.
3. **Update the NwUi packages** to the version in the table, in the same change. A
   `net10.0-netwasm` project cannot use a package built only for `netwasm0.1`, so older NwUi
   versions fail to restore their components and the `.nwui` source generator.
4. **Remove `NU1702` suppressions.** An app that referenced a .NET Standard project used to warn
   with `NU1702` and needed `<NoWarn>$(NoWarn);NU1702</NoWarn>`. A `net10.0-netwasm` app uses a
   .NET Standard library like any .NET 10 project does, without the warning, and
   `dotnet add reference` now accepts it.
5. **Shrink the type-names file.** NetWasm.Sdk 0.15 writes `<App>.wasm.type-symbols` in Release
   too, and the page fetches it at startup. Unless the app reads type names at run time, add
   `<NetWasmTypeNames>ExceptionTypeNamesOnly</NetWasmTypeNames>` to the app and to each worker
   project, as the templates do: the file then holds only the names of exception types, for error
   messages (3 KB in the Counter sample, under 1 KB compressed). `None` writes no file, and an
   unhandled error then names its type `type#<id>`. Before NetWasm.Sdk 0.18 the value was `false`,
   which still builds, with warning `NWSDK118`. Deploy the file, if any, next to the app.
6. **Update paths.** Build and publish output moves from `bin/Release/netwasm0.1/` to
   `bin/Release/net10.0-netwasm/`. Update deployment scripts and CI steps that name it.

After the upgrade, more NuGet packages restore. `net10.0-netwasm` also takes a package's
`net10.0`, `net9.0` or `net8.0` build (newest first), where `netwasm0.1` took only .NET Standard
builds. See [Libraries](libraries.md).

## Browsers

| Browser | Minimum version |
|---|---|
| Chrome, Edge and other Chromium browsers | 137 |
| Firefox | 131 |
| Safari (macOS and iOS) | 18.4 |

These are the first versions that support what NetWasm emits: WebAssembly exception handling
with `exnref`, and SIMD. The E2E tests run in Playwright's Chromium, Firefox and WebKit on every
pull request.

Older browsers fail when they compile the module, so `open()` throws. Catch it in `app.mjs` to
show a message:

```js
import { open } from "/browser/MyApp.mjs";

try {
  const app = await open();
  app.start();
} catch {
  document.body.textContent = "This app needs a newer browser.";
}
```

## Versioning

NetWasm.UI follows [Semantic Versioning](https://semver.org) with the usual 0.x rule:

- **0.x.y patch releases** (0.1.0 → 0.1.1) fix bugs and do not change the public API.
- **0.x minor releases** (0.1 → 0.2) may change or remove public API. Every change is listed in
  the [CHANGELOG](../CHANGELOG.md) with migration notes.
- **1.0** will come when the API has been stable for a while. From then on, breaking changes
  only happen in major versions.

The public API is tracked in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` in each
library. A pull request that changes the API also changes these files, so the change is visible
in review. See [CONTRIBUTING.md](../CONTRIBUTING.md#public-api).

### What is not public API

These may change in any release. Do not depend on them:

- the binary batch format between the renderer and `dom.mjs`;
- the `nwui.dom` and `nwui.files` import functions;
- the code the `.nwui` generator emits.

Use `createDomHost` and the documented options instead.

### Upgrade all packages together

Every `NwUi` package, the templates and the `NwUi.DevServer` tool are released with the same
version number. Upgrade all NetWasm.UI packages and tools at the same time.

Packages that use each other's internals require the exact same version: `NwUi.Browser`,
`NwUi.Testing` and `NwUi.Server` that of `NwUi`, for example, and the ASP.NET Core packages that of
the packages they build on. If versions are mixed, restore reports it:

- warning `NU1608` when your project itself references a version another package doesn't accept;
- error `NU1107` when two packages require different versions.

Fix both by giving every `NwUi` package the same version. To make the warning fail the build, add
`<WarningsAsErrors>$(WarningsAsErrors);NU1608</WarningsAsErrors>`.
