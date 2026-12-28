# Edit models (preview)

`NwUi.Reactive.Models` turns a plain type you don't own into a reactive, editable copy. That type might be a DTO
from an API client package, or one from a contracts project shared with the server. The copy tracks what changed
since it was loaded or saved, and builds the DTO back for the save.

```
dotnet add package NwUi.Reactive.Models
```

For types you own, you don't need this package: make them `[Reactive]` (see [Reactivity](reactivity.md)).

## Declare an edit model

```csharp
using NetWasm.UI.Reactive.Models;

[EditModel(typeof(OrderDto))] public partial class OrderEdit;
[EditModel(typeof(LineDto))] public partial class LineEdit;   // OrderEdit.Lines becomes SignalList<LineEdit>
```

The generator gives the class a reactive property for each public readable property of the source, with the same
name:

- **A value** (a string, a number, an enum, a record …) is a property backed by a signal. It also has the signal
  itself as `NameSignal`, as a `[Reactive]` property does.
- **A type that has an edit model of its own** in the same project holds that edit model. For example, with a
  `CustomerEdit` declared, `OrderEdit.Customer` is a `CustomerEdit`.
- **A list or array** (`List<T>`, `IList<T>`, `IReadOnlyList<T>`, `IEnumerable<T>`, `T[]` …) is a `SignalList<T>`:
  of edit models when `T` has one, of the source's items otherwise.
- **A dictionary** (`Dictionary<,>`, `IDictionary<,>`, `IReadOnlyDictionary<,>`) is a `SignalDictionary<,>`.

The edit model must be a `partial` class, not generic, and not a record: a record compares by value, and the
signals behind its properties would make two equal records unequal. The source may be a class or a record class.

## Load, edit, save

```csharp
var order = OrderEdit.From(await api.GetOrderAsync(id));
order.Lines[0].Qty++;                        // fine-grained, like a [Reactive] property
order.Apply(await api.GetOrderAsync(id));    // a refresh writes only what differs
if (order.IsDirty)
{
    await api.SaveAsync(order.ToDto());
    order.AcceptChanges();
}
```

| Member | What it does |
|---|---|
| `From(source)` | A new edit model holding the source's values, which become the accepted ones. |
| `Apply(source)` | Copies a source in, in one update. Only members whose value differs notify, so after a refresh only what changed renders again. Lists are matched by position: an unchanged item writes nothing, and the tail is added or removed. |
| `ToDto()` | A new source object with the current values. Nested edit models and collections are copied. |
| `IsDirty` | Whether any value differs from the accepted ones. Tracked, so a "Save" button can read it. |
| `ChangedMembers` | The names of the members that differ (for a PATCH body, or an "unsaved changes" prompt). Tracked. |
| `AcceptChanges()` | Makes the current values the accepted ones (after a successful save). |
| `RevertChanges()` | Puts the accepted values back (a cancel button). |

The comparison is deep: editing an item inside a list is a change, and replacing a nested edit model with an equal
one is not. Changes are tracked by the model you called `From` on: `order.IsDirty` includes its lines, but
`order.Lines[0].IsDirty` is always false, because a nested edit model has no accepted values of its own.

`ToDto()` needs a way to build the source. It uses the public constructor whose parameters are the source's
properties (by name, in any case, with the same type), taking the one with the most of them, plus public setters for
the rest. When there is none, or the source is abstract, warning `NWUI023` says why, and only `From` and `Apply` are generated. Change tracking
compares against a built source, so `IsDirty`, `ChangedMembers`, `AcceptChanges` and `RevertChanges` are left out too.

`From`, `Apply`, `AcceptChanges` and `RevertChanges` are not tracked: an effect that calls them doesn't run again
when the user edits the model. So an effect can refresh a model from a query, and it runs again only when what it
reads itself changes:

```csharp
_ = new Effect(() => order.Apply(source.Value));   // follows source, not order
```

`Apply` still overwrites edits that differ from the new source. Check `IsDirty` in an untracked read first if a
refresh must not replace what the user typed.

Two things are not copied exactly: a list or dictionary that is null in the source comes back from `ToDto()` as an
empty one, and a dictionary's comparer (`StringComparer.OrdinalIgnoreCase`) is not kept.

Copying is bounded in depth (64 levels), so a cyclic object graph throws instead of recursing forever.

## Binding in templates

With [model binding](forms.md#binding-any-value-with-modelt) on, a template binds an edit model's properties like
any other property:

```html
<input @bind="order.Status" />
<input type="number" @bind="order.Customer.Discount" />
```

Without model binding, bind the signal: `@bind="order.StatusSignal"`.

Inside a loop over a generated list (`@foreach (var line in order.Lines)`), bind the signal too:
`@bind="line.QtySignal"`. The row's type comes from the generated list, which the template's binding pass can't see.

`samples/Board` has an editor on an edit model of a card, with Save (`ToDto()`), Revert and the list of changed
members.

## Diagnostics

| Id | When |
|---|---|
| `NWUI022` (error) | The edit model is not `partial` (or a type around it isn't), is generic or a record, or its source is not a class or record class. Also reported when two edit models copy the same source type, and when the source has a property named like a member every edit model gets (`From`, `Apply`, `ToDto`, `IsDirty`, `ChangedMembers`, `AcceptChanges`, `RevertChanges`) or like the edit model itself. |
| `NWUI023` (warning) | `ToDto()` can't build the source, so `ToDto` and change tracking are not generated. The message says why. |

## For library authors: `[MirrorsProperties]`

`@bind="order.Status"` works because `EditModelAttribute` is marked `[MirrorsProperties]` (in `NetWasm.UI`). The
template generator can't see what other source generators add. So when a bound member chain has no known type, it
checks where the chain starts: a class carrying an attribute whose class is marked `[MirrorsProperties]`. It then
looks each name up on the type given as that attribute's first argument. A generator of your own that gives a class
a settable property for each public property of a type can mark its attribute the same way:

```csharp
[MirrorsProperties]
[AttributeUsage(AttributeTargets.Class)]
public sealed class SnapshotOfAttribute(Type source) : Attribute
{
    public Type Source { get; } = source;
}
```

`[MirrorsProperties]` must stay in your library's metadata, so don't make the marked attribute class's own
attributes conditional. The marked attribute itself can be `[Conditional]`, as `EditModelAttribute` is.
