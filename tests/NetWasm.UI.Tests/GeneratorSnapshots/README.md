# Generator snapshots

`GeneratorSnapshotTests.cs` runs the `.nwui` source generator in-process over a fixed set of
projects and compares every generated `*.nwui.g.cs` with the file of the same name in
`Expected/<project>/`. The test fails on a changed, new or removed file and prints a unified diff.

- `Corpus/`: templates for features the other projects don't use (textarea, `@bind` on select,
  `:passive` and `="false"` modifiers, `@namespace`, generic C# components, entities and more).
  Add a template here when you add coverage for an existing feature.
- `Expected/`: the snapshots. They are never compiled; they keep the `.g.cs` extension so diffs
  are highlighted.

The generator gets only `RootNamespace` and `ProjectDir`, so opt-in MSBuild properties are off.
Templates written for model binding (`NetWasmUIModelBinding`) are listed in
`ModelBindingTemplates`. `Primitives.ModelBinding` and `Tests.ModelBinding` snapshot only them,
with the property on; the corpora without it skip the ones that don't compile without it.
`Hooks/` holds templates for the package hooks (docs/templates.md#hooks-for-packages): the `Hooks`
corpus lists block tags and sets `NwUiElementAttributes` on some files. Every other corpus is also
generated with block tags listed and blank metadata, and must still match its snapshots.
Paths are written as `/_/<path from the repo root>` and line endings as LF, so the output is the
same on every machine.

To update the snapshots after an intended change, run the test with `NWUI_UPDATE_SNAPSHOTS=1`
and explain the change in the pull request (see [CONTRIBUTING.md](../../../CONTRIBUTING.md#generator-snapshots)).
To snapshot another project, add it to the corpus list at the top of `GeneratorSnapshotTests.cs`.
