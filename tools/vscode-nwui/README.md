# NetWasm.UI templates (`.nwui`) for VS Code

Syntax highlighting for [NetWasm.UI](https://github.com/matengo/NetWasm.UI) `.nwui` templates. It
covers HTML with embedded C#: `@expr`, `@(expr)`, `@if`/`else`/`@foreach`, `@switch` with its `case`
and `default` labels, `@render(...)` with fallback content, directive attributes (`@onclick`, `@bind`,
`@ref`, `@key`, `@attributes`, `:preventDefault`), components and slots, `@prop`, `@event`, `@inject`,
`@typeparam`, `@bind-Prop`, `@using`, `@namespace`, `@code { … }` and `@* comments *@`.

```razor
<button @onclick="() => count.Value++">Clicked @count times</button>

@code {
    private readonly Signal<int> count = new(0);
}
```

The extension only colours the file. The C# inside is compiled, and its errors reported, by the
NetWasm.UI source generator when you build. See the
[template guide](https://github.com/matengo/NetWasm.UI/blob/main/docs/templates.md).

For C# IntelliSense in the same files (hover, completion, go to definition, rename, errors while
you type), also install [SharpLsp](https://marketplace.visualstudio.com/items?itemName=nimblesite.sharplsp)
and set `"sharplsp.templates.extensions": [".nwui"]`. See
[IntelliSense with SharpLsp](https://github.com/matengo/NetWasm.UI/blob/main/docs/templates.md#intellisense-with-sharplsp).

## Install

Each [GitHub release](https://github.com/matengo/NetWasm.UI/releases/latest) has an `nwui.vsix`.
Download it, then either:

- run `code --install-extension nwui.vsix`, or
- in VS Code, open the Extensions view, click **…** and choose **Install from VSIX…**.

Reinstall a newer `.vsix` the same way to update. The extension will also be published to the
Marketplace as **NetWasm.UI templates (.nwui)**.

To build a local package from source:

```powershell
npm install
npm run package                     # → nwui.vsix
code --install-extension nwui.vsix
npm test                            # grammar tests
```

Publishing (maintainers): `npx vsce publish -p <token>` with a Marketplace token for the
`netwasm-ui` publisher; the release workflow does this from the `VSCE_PAT` secret.
