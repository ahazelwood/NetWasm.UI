# Libraries and packages

An app can use NuGet packages, its own class libraries and JavaScript libraries. This page shows
how to add each one, what does not work on `net10.0-netwasm` (NetWasm.Sdk 0.15 or later), and what a library costs in download
size.

## Use the built-in framework

Since NetWasm.Sdk 0.14, every `net10.0-netwasm` project gets NetWasm's framework without a
package reference: collections, LINQ, `System.Text.Json`, regular expressions, XML, `HttpClient`,
compression, cryptography and more.

- Do not reference the old `NetWasm.System.*` packages (`NetWasm.System.Text.Json`,
  `NetWasm.System.Net.Http`, `NetWasm.System.Linq` and the rest). Remove them when you upgrade
  from NetWasm.Sdk 0.13 or earlier.
- You don't need Microsoft packages for assemblies that are already in the framework, such as
  `System.Text.Json` or `System.Memory`. The SDK prunes them.

Libraries that are not part of the framework come as separate NetWasm packages. Use the release
that matches your NetWasm.Sdk:

| Package | What |
|---|---|
| `NetWasm.Microsoft.Extensions.DependencyInjection` | Microsoft DI, with activation generated at build time |
| `NetWasm.Microsoft.Extensions.Logging`, `.Configuration.*`, `.Options`, `.Caching.*`, `.Http`, `.Primitives` | The rest of Microsoft.Extensions |
| `NetWasm.System.IO.Hashing`, `NetWasm.System.Formats.Cbor` | Hashing and CBOR |

## Add a NuGet package

Add a package as usual:

```powershell
dotnet add package Humanizer.Core
```

NuGet picks the package's `net10.0-netwasm` asset if it has one. Otherwise it picks its `net10.0`,
`net9.0` or `net8.0` asset, newest first, and then its .NET Standard asset, as for any .NET 10
project.

A successful build does not prove that a package works. Run the code paths you use in a browser.

### What fails at run time

Code that NetWasm does not support usually still compiles, and it throws when it runs:

- **Reflection.** Finding members at run time (`GetProperties`, `GetConstructors`,
  `Type.GetType(string)` and so on) throws `PlatformNotSupportedException`. Newtonsoft.Json builds
  but throws when it serializes; use `System.Text.Json` with source generation
  ([below](#serialize-json)).
- **Dependency injection.** Microsoft DI finds constructors by reflection for registrations such
  as `AddSingleton<IService, Service>()`. Register a factory instead, or reference
  `NetWasm.Microsoft.Extensions.DependencyInjection`, which generates that code at build time, and
  hand the container to NetWasm.UI with `builder.Services.AddServiceProvider(container)` (see
  [Using Microsoft.Extensions.DependencyInjection](services.md#using-microsoftextensionsdependencyinjection)).
  For most apps, NetWasm.UI's own [services](services.md) are enough and smaller:
  `builder.Services.AddSingleton<IService, Service>()` is wired by a source generator, without
  reflection.
- **Resource strings.** Exception messages from Microsoft.Extensions and many other packages show
  the resource key, such as
  `TryAddIndistinguishableTypeToEnumerable`, instead of a sentence.
- **File watching.** `FileSystemWatcher` throws. For Microsoft.Extensions.Hosting, pass
  `--hostBuilder:reloadConfigOnChange=false`.
- **Native code.** A `[DllImport]` of a library that is not linked throws
  `DllNotFoundException`, and the build warns with `NW1017`.

NetWasm's
[.NET Standard libraries](https://github.com/zion-sati/NetWasm/blob/main/docs/netstandard-libraries.md)
page has the details and advice for library authors.

## Serialize JSON

`System.Text.Json` works with a source-generated `JsonSerializerContext`. Reflection-based
serialization does not:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

[JsonSerializable(typeof(User[]))]
public sealed partial class ApiJson : JsonSerializerContext;

var users = JsonSerializer.Deserialize(json, ApiJson.Default.UserArray);
```

For fetching JSON, see [Async data and Suspense](async.md#fetch-and-json) and
`samples/Fetch`.

## Use a JavaScript library

Load the library from your page or from a JavaScript module, and call it with `[JSImport]`. See
[JavaScript interop](js-interop.md#wrapping-a-js-library-in-a-component) and `samples/Interop`.

## Your own libraries

A component library is a class library that references `NwUi`. Start from the template. It
creates the library, a test project and a solution:

```shell
dotnet new netwasm-ui-lib -o MyUi
```

This section covers the project file: the target framework, assets and packaging.
[Build a component library](component-library-tutorial.md) walks from the template to a published
package, with a headless library and a themed one on top. [Building a headless
library](headless-libraries.md) is the reference for the components themselves.

### Choosing a target framework

Target `netstandard2.1` for a library with components or `.nwui` templates. `NwUi` ships a
`netstandard2.1` build, so the same library works in browser apps (`net10.0-netwasm`), in
[prerendering](deployment.md#prerendering) and in [tests](testing.md) (`net10.0`):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <!-- .nwui templates and [Reactive] need C# 13 or later; netstandard2.1 defaults to C# 8. -->
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <RootNamespace>MyComponents</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NwUi" Version="0.24.0" />
  </ItemGroup>
</Project>
```

The `.nwui` files are compiled in the library, and the app uses the components like its own. A
`.nwui` file in the app needs `@using MyComponents` to use `<Greeting Name="..." />`. The app
references the library with `dotnet add reference` or a `<ProjectReference>`, as any .NET project
references a `netstandard2.1` library.

Other choices:

- **Plain C# code** without components can target `netstandard2.0`, `netstandard2.1` or
  `net10.0-netwasm`.
- **A library with its own `[JSImport]` interop** targets `net10.0-netwasm`
  (`<Project Sdk="NetWasm.Sdk">`, `<OutputType>Library</OutputType>`). It then can't be used from
  `net10.0` tests or servers.

On `netstandard2.1`, `record` types and `init` accessors in your own code need a polyfill:

```csharp
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
```

### Stylesheets, scripts and fonts

A library declares the files its components need with `NwUiAsset`:

```xml
<ItemGroup>
  <NwUiAsset Include="styles\button.css" />                   <!-- linked from the page -->
  <NwUiAsset Include="js\position.mjs" Module="mylib.position" />  <!-- a module for [JSImport] -->
  <NwUiAsset Include="fonts\icons.woff2" />                   <!-- served only -->
</ItemGroup>
```

An app that references the library, as a project or as a package, serves each file at
`_content/<PackageId>/<path>`, for example `_content/MyComponents/styles/button.css`. Without a
`PackageId`, the assembly name is used. Packing the library includes the files.

- **Stylesheets** are linked from the app's page. An app with `NwUi.Browser` adds the `<link>`s to
  its `index.html` (in the project folder or in `wwwroot`) at build time. They go before the
  page's first stylesheet, in reference order, so the app's own CSS can override a library's. The
  prerendered pages and `dotnet run` get the same links, so the page is styled on first paint. Set
  `<NetWasmUIInjectAssets>false</NetWasmUIInjectAssets>` to write the `<link>`s yourself, or
  `<NetWasmUIAssetsHtml>` to point at another page.
- **Modules** (`Module="…"`) are bundled like the app's own `NetWasmJavaScriptModule`s, so
  `[JSImport("f", "mylib.position")]` works.
- **Fonts and images** are only served. Refer to them with paths relative to the stylesheet.

**Serve a file at another path.** An asset's path is its path below the project. Set `AssetPath`
to serve it at another one, for instance a file that a build step generates under `obj/`:

```xml
<ItemGroup>
  <NwUiAsset Include="$(IntermediateOutputPath)styles\bundle.css" AssetPath="MyComponents.styles.css" />
</ItemGroup>
```

The app then serves it at `_content/MyComponents/MyComponents.styles.css`, and the package holds it
at `nwui-assets/MyComponents.styles.css`.

A served path must stay below `_content/<PackageId>/`. These are build errors that name the item:

- a rooted path (`C:/x.css`, `/x.css`, `\\server\x.css`);
- a `..` segment (`../x.css`). A file outside the project has one too, so give it an `AssetPath`;
- two assets at the same path, ignoring case.

**Use an asset in a component.** `<img src="~/_content/MyComponents/logo.svg">` works in every app, also one served under a
path.

**Add an asset from a target.** Declare the item in the project file or in a package's build
files. To add it from a target instead, run the target before `NwUiPrepareAssets`, by listing it
in `NwUiPrepareAssetsDependsOn` or with `BeforeTargets`:

```xml
<PropertyGroup>
  <NwUiPrepareAssetsDependsOn>$(NwUiPrepareAssetsDependsOn);AddMyStyles</NwUiPrepareAssetsDependsOn>
</PropertyGroup>
<!-- or: <Target Name="AddMyStyles" BeforeTargets="NwUiPrepareAssets"> -->
```

An item added by any other target isn't seen. An app collects a referenced library's assets by
calling `GetNwUiAssets` on that library alone, which runs `NwUiPrepareAssets` first.

**Reference `NwUi` as a project.** A library that references `NwUi` with `ProjectReference`
instead of a package (as in this repository) also needs
`<Import Project="…\src\NetWasm.UI\build\NetWasm.UI.targets" />`; see `samples/Primitives.Theme`.

### Packaging and versioning

Set at least these properties in the project file, then run `dotnet pack -c Release`:

```xml
<PropertyGroup>
  <PackageId>MyUi</PackageId>
  <Version>0.1.0</Version>
  <Description>Headless components for NetWasm.UI.</Description>
  <PackageTags>netwasm-ui;components</PackageTags>
</PropertyGroup>
```

`NwUi` becomes a dependency of the package. An app that uses the library still references
`NwUi.Browser` itself, which brings the template compiler and the browser renderer.

**What the package contains.**

- `lib/netstandard2.1/MyUi.dll`.
- If the library has `NwUiAsset`s: the files under `nwui-assets/`, and a generated
  `build/MyUi.targets` and `buildTransitive/MyUi.targets` that declare them.
- If the library packs its own `build/MyUi.targets` (for example to use the
  [template hooks](templates.md#hooks-for-packages)), it is packed as `MyUi.package.targets`, and
  the generated file imports it, so both work. Like the assets, those targets then also reach apps
  that use the library through another package.
- `build/MyUi.props` is packed as it is, and a generated `buildTransitive/MyUi.props` imports it,
  so apps that use the library through another package get the props too (a block tag listed
  there, say). A library that packs its own `buildTransitive/MyUi.props` keeps it instead.

**Choose a version range for `NwUi`.** NetWasm.UI is 0.x, so a minor release (0.24 to 0.25) may
change APIs. A `PackageReference` with `Version="0.24.0"` means "0.24.0 or later", so an app that
moves to a newer `NwUi` gets your library built against the older one. Either:

- release a version of your library for each `NwUi` minor version and say in its README which one
  it needs, or
- cap the range, `Version="[0.24.0, 0.25.0)"`, so NuGet reports a conflict instead of a build or
  runtime error when the versions do not match.

**Version your own library.** Change your major version when you rename or remove a public prop,
a slot, a `data-*` or `aria-*` attribute a design system selects on, or a CSS custom property a
theme sets. All of them are public API to the layer above.

**Try the package before you publish.** Pack into a folder and add it as a package source for a
test app:

```shell
dotnet pack MyUi -c Release -o packages
cd MyApp
dotnet new nugetconfig
dotnet nuget add source ../packages -n local --configfile nuget.config
```

NuGet caches a package by id and version, so bump `<Version>` (or delete the package's folder
under `~/.nuget/packages`) each time you repack. [The tutorial](component-library-tutorial.md#6-pack-and-publish)
does this step by step.

For dialogs, popovers, menus and other interactive components, see
[Building component libraries](components.md#building-component-libraries),
[Building a headless library](headless-libraries.md) and `samples/Primitives`. To unit test
them, see [Testing](testing.md).

## Check the download size

NetWasm compiles the app and every library into one Wasm module and keeps only the code the app
reaches. A large library still adds a lot. In Release (`Oz`, NetWasm.Sdk 0.14.2):

| App | `.wasm` (Brotli) |
|---|---:|
| `samples/Counter`: router, forms, components | 88 KB |
| `samples/Fetch`: `fetch` (NetWasm.Browser) and `System.Text.Json` | 182 KB |

To see what a package costs, publish in Release before and after you add it and compare; see
[Publishing and size](deployment.md#size). `wasm-opt` at `Oz` can be slow with large
libraries; see [Troubleshooting](troubleshooting.md#the-build-is-very-slow).
