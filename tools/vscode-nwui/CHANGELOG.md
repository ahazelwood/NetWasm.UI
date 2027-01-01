# Changelog

## 0.26.0

- Version aligned with NwUi 0.26.0; no grammar changes.

## 0.25.0

- Version aligned with NwUi 0.25.0; no grammar changes.

## 0.24.0

- Version aligned with NwUi 0.24.0; no grammar changes.

## 0.23.0

- README: how to get C# IntelliSense in `.nwui` files with SharpLsp. No grammar changes.

## 0.22.0

- Highlight `@switch`: its header, and `case`/`default` labels with their C# patterns and `when`
  clauses, `break;` and the block's closing brace. In a one-line `@switch`, the first label and any
  `@case`/`@default` are highlighted; later labels in the middle of a line of text stay text.
  Labels are highlighted only inside a `@switch`, not after the `{` of `@if`, `@foreach` or
  `@render(...)`. A multi-line `@switch` ends at its `}`, or at the next line that isn't indented more
  than the `@switch` (labels and comments at its indent excepted), so a `}` at the end of the last
  case's line, or a mix of tabs and spaces, no longer leaves the rest of the file inside it.
- Highlight `@event Type Name;`, the `@attributes` directive attribute, and the `{` that opens
  `@render(...)` fallback content.

## 0.21.0

- Version aligned with NwUi 0.21.0; no grammar changes.

## 0.20.0

- Version aligned with NwUi 0.20.0; no grammar changes.

## 0.19.0

- Version aligned with NwUi 0.19.0; no grammar changes.

## 0.18.0

- Version aligned with NwUi 0.18.0; no grammar changes.

## 0.17.0

- Version aligned with NwUi 0.17.0; no grammar changes.

## 0.16.0

- Version aligned with NwUi 0.16.0; no grammar changes.

## 0.15.1

- Version aligned with NwUi 0.15.1; no grammar changes.

## 0.15.0

- Version aligned with NwUi 0.15.0; no grammar changes.

## 0.14.0

- Version aligned with NwUi 0.14.0; no grammar changes.

## 0.13.0

- Version aligned with NwUi 0.13.0; no grammar changes.

## 0.12.0

- Version aligned with NwUi 0.12.0; no grammar changes.

## 0.11.0

- Highlight `@typeparam T where …` and `@bind-Prop` on component tags.

## 0.10.0

- Version aligned with NwUi 0.10.0; no grammar changes.

## 0.9.0

- Version aligned with NwUi 0.9.0; no grammar changes.

## 0.8.0

- Version aligned with NwUi 0.8.0; no grammar changes.

## 0.7.0

- Version aligned with NwUi 0.7.0; no grammar changes.

## 0.6.0

- Version aligned with NwUi 0.6.0; no grammar changes.

## 0.5.0

- Version aligned with NwUi 0.5.0; no grammar changes.

## 0.4.0

- Version aligned with NwUi 0.4.0; no grammar changes.

## 0.3.0

- Version aligned with NwUi 0.3.0; no grammar changes.

## 0.2.0

- Highlight `@inject Type Name` like `@prop`.

## 0.1.0

- First Marketplace release.
- Syntax highlighting for `.nwui` templates on top of the HTML grammar: `@expr`, `@(expr)`,
  `@if`/`else`, `@foreach`, `@render(...)`, event and binding directives (`@onclick`, `@bind`,
  `@bind:event`, `@ref`, `@key`), component tags, `@prop`/`@using`/`@namespace`,
  `@code { }` blocks with embedded C#, `@* comments *@` and `@@` escapes.
- Comment toggling (`@* *@`), bracket matching and auto-closing.
