# Forms and validation

`NetWasm.UI.Forms` has fields with validation, accessible error messages and submit handling.
The `/signup` page in `samples/Counter` is the complete example.

```razor
<form novalidate @onsubmit="() => form.Submit(SaveAsync)">
    <label for="@email.Id">E-mail</label>
    <input @bind="email" type="email" autocomplete="email" />
    @render(FieldError(email))

    <label><input @bind="accept" /> I accept the terms</label>
    @render(FieldError(accept))

    <button type="submit" disabled="@form.Submitting">Sign up</button>
    <p role="status">@form.SubmitError</p>
</form>

@code {
    private readonly Form form = new();
    private Field<string> email = null!;
    private Field<bool> accept = null!;

    partial void OnInit()
    {
        email = form.Field("", Validators.Required(), Validators.Email());
        accept = form.Field(false, Validators.MustBeChecked());
    }

    private async Task SaveAsync()
    {
        if (!await api.SignUpAsync(email.Value))
        {
            email.SetError("That address is already registered.");   // shown until the value changes
            return;
        }

        form.Reset();
    }
}
```

## Fields

`Field<T>` is a signal with validation state. `@bind="field"` (in C#, `Bind(field)`) on an
`<input>` does the following:

- binds the value both ways (text for `Field<string>`, `checked` for `Field<bool>`);
- sets the input's `id` to `field.Id`, so `<label for="@field.Id">` works. With
  `NetWasmUIModelBinding`, an `id` written on the input in a template becomes the field's id (and
  replaces one set in `OnInit`): with `<input id="email" @bind="email" />`, `email.Id` is `"email"`,
  and the label, `FieldError` and `aria-describedby` use it. Inside `@if`, `@switch` or a
  component's content, write the label and `FieldError` after the input, as the field takes the id
  when the input is built. Inside `@foreach`, where every row would get the same id, each row's field keeps its own.
  Two bound inputs that can be on the page together can't have the same written `id` (NWUI002):
  only inputs in different branches of one `@if`/`else` chain or different cases of one `@switch`
  can share one, as separate `@if` blocks can both be true.
  A component's template is the same for each instance, so an `id` written there must be unique on
  the page: use the component once, or leave the `id` out. Without the property, and in C#, the
  field's id replaces the input's; set `field.Id` before the field is rendered;
- marks the field touched on blur;
- sets `aria-invalid` and `aria-describedby` while an error shows.

`FieldError(field)` renders `<span id="{Id}-error" class="field-error" aria-live="polite">`
with the error. The error shows once the field is touched or the form is submitted
(`ShowError`, `ShownError`).
For an error element of your own, give it `Id(field.ErrorId)`: that is the id `aria-describedby` points at.

| Member | Meaning |
|---|---|
| `Value` / `Peek()` | Tracked and untracked read |
| `Error`, `IsValid` | The first failing validator, or `SetError`'s message |
| `Touched`, `Dirty` | Lost focus once; differs from the initial value |
| `SetError(message)` | A server-side error, shown until the value changes |
| `Reset()` / `Reset(newInitial)` | Back to the initial value, or to a new one after saving |
| `Id` | `nwf1`, `nwf2`, … unless you set it |

Generated ids are unique within one Wasm instance. When [several apps share a
page](embedding.md), set `Id` explicitly in `OnInit`, before the field is rendered, so the
instances do not collide.

### Other field types

`@bind` covers text (`Field<string>`), checkboxes (`Field<bool>`), numbers, dates and times
(`Field<int>`, `Field<DateTime>` and the others in the table below) and multiple selects of those
types. A radio group binds to a `Signal<string>` with `@bind` on each button (each needs its `value`),
without the field's `id` and ARIA state, since those belong to one element. For any other control,
such as a `<select>` of enum values or the input of a custom component, bind the value yourself and add `FieldAttributes(field)`. It gives the control
everything else `@bind` does: the `id`, touched on blur, the `aria-*` attributes, and the focus
when a submit finds the field invalid.

```razor
<label for="@age.Id">Age</label>
<input type="number" value="@age.Value"
       @oninput="(DomEvent e) => age.Value = int.TryParse(e.Value, out var n) ? n : 0"
       @attributes="FieldAttributes(age)" />
@render(FieldError(age))
```

In C#: `Input(Type("number"), Value(() => age.Value.ToString()), OnInput(…), Spread(FieldAttributes(age)))`.

`FieldAttributes` marks the field touched when the control loses focus. `@bind` on a checkbox also
marks it on change, so its error shows at once; do the same for a control that changes without
moving focus, such as a `<select>`, by calling `field.MarkTouched()` in its change handler.

### A Select primitive

The `Select` from NwUi.Primitives (see [Building a headless library](headless-libraries.md#select))
takes part in a native form when it has a `Name`. It renders a visually hidden `<input>` with that
name next to the trigger and keeps the selected value in it, so a plain `<form>` submit or
`new FormData(form)` carries it. With `Required`, an empty select blocks a native submit: the
browser points its "select an item" message at the trigger, and the focus it gives the hidden
input goes on to the trigger.

```razor
<form @onsubmit="Order">
    <Select Name="size" Required="@true" @bind-Value="Size">
        <SelectTrigger aria-label="Size"><SelectValue Placeholder="Pick a size" /></SelectTrigger>
        <SelectContent>
            <SelectItem Value="S">Small</SelectItem>
            <SelectItem Value="M">Medium</SelectItem>
        </SelectContent>
    </Select>
    <button type="submit">Order</button>
</form>
```

To validate it with a `Form` instead, bind `Value` to a `Signal<string?>`, copy it into a field
in `OnValueChange` (and call `field.MarkTouched()` there, since picking does not blur anything),
and put `FieldAttributes(field)` on the `SelectTrigger`. If that gives the trigger its own `id`,
label the `SelectContent` with `aria-labelledby` as well. A native form reset (a
`<button type="reset">` or `form.reset()`) puts the select back to the value it started with
(`DefaultValue`, or the bound signal's value when it was built) and reports it through
`OnValueChange`, so the field follows it there.

### Binding any value with `Model<T>`

A `Model<T>` is a getter and a setter. The binders in `NetWasm.UI.Binding` take one, so a control
can bind to a signal, a field, a `[Reactive]` property or anything else you can read and write. A
`Signal<T>` or `Field<T>` converts to it implicitly; a field keeps its `id`, touched and ARIA state.
In C#, import them next to `Html`:

```csharp
using static NetWasm.UI.Binding;

Input(Spread(Bind(new Model<string>(() => person.Name, v => person.Name = v))))
Input(Type("number"), Spread(Bind(age)))                // Field<int> or Signal<int>
Input(Type("datetime-local"), Spread(Bind(startsAt)))   // DateTime
```

| Binder | Control | Model |
|---|---|---|
| `Bind(model)` | text input, `<textarea>` | `Model<string>` |
| `Bind(model)` | checkbox | `Model<bool>` |
| `Bind(model)` | number or range input | `Model<int>`, `long`, `double`, `decimal` (invariant culture) |
| `Bind(model)` | color, email, tel, url, search, password or hidden input | `Model<string>` |
| `Bind(model)` | `datetime-local` input | `Model<DateTime>` (`yyyy-MM-ddTHH:mm`, seconds when not zero) |
| `BindDate(model)` | `date` input | `Model<DateTime>` (`yyyy-MM-dd`; a picked date is at midnight) |
| `BindTime(model)` | `time` input | `Model<TimeSpan>`, a time of day (`HH:mm`, seconds when not zero) |
| `BindDate(model)`, `BindTime(model)` | `date`, `time` input | `Model<DateOnly>`, `Model<TimeOnly>` (in the .NET builds of the library) |
| `BindFormatted(model, format, provider)` | text input | `Model<int>`, `long`, `double`, `decimal` or `DateTime`, shown and read with a format and culture |
| `BindMonth(model)` | `month` input | `Model<DateTime>` (`yyyy-MM`; a picked month is its first day) |
| `BindWeek(model)` | `week` input | `Model<DateTime>` (ISO week `yyyy-Www`; a picked week is its Monday) |
| `BindRadio(model, value)` | one radio button | `Model<T>`: checked while equal to `value`; pass `() => value` for a value that can change |
| `BindIn(list, item)` | one checkbox of a list | `Model<IReadOnlyList<T>>`: adds or removes `item` |
| `BindSelect(model, items, key)` | `<select>` | `Model<T>`: each option's `value` is `key(item)` |
| `BindSelect(model)` | `<select>` | `Model<TEnum>` of an enum: each option's `value` is a member name |
| `BindMultiple(list)` | `<select multiple>` | `Model<IReadOnlyList<T>>` of `string`, `int`, `long`, `double`, `decimal` or `DateTime` |
| `BindMultiple(list, items, key)` | `<select multiple>` | `Model<IReadOnlyList<T>>` of any type: each option's `value` is `key(item)` |
| `BindMultiple(list)` | `<select multiple>` | `Model<IReadOnlyList<TEnum>>` of an enum, by member name |
| `BindText(model)` | `contenteditable` element | `Model<string>`, as plain text |
| `BindFile(model)` | file input | `Model<BrowserFile?>`, or `Model<IReadOnlyList<BrowserFile>>` for several files (see [Files](#files)) |

`model.Map(to, from)` gives a model of another type over this one: reads convert with `to`, writes convert
back with `from`, and a form field behind the model stays attached.

`BindText` reads and writes the element's `innerText`, so a line the user adds is a `\n` in the model, and a
`\n` in the model shows as a line break. It works with `contenteditable="true"` and `"plaintext-only"`, on any
element; formatting the user adds (bold, lists) isn't kept, only the text. Put it on the editing host, the
element with `contenteditable`: the browser sends `input` events to the host, so an element inside an editable
one, or a page with `document.designMode` on, gets none.

The value of a `<select>` bound with `BindSelect`, and the selection of one bound with `BindMultiple`, are applied
again when options are added or changed later, so the binding can come before the options, and options can arrive
later. This, a `<select multiple>`'s selection in `DomEvent.Values`, `DomEvent.IsComposing` and a contenteditable
element's text are in the browser module `nwui.binding` (`binding.mjs`), which the build bundles only into apps that
use them; an app that sets a `<select>`'s value with `Html.Value` or the older `Html.Bind` alone doesn't load it.

```csharp
Select(Spread(BindSelect(fruit, () => fruits, f => f.Name)),
    Each(() => fruits, f => f.Name, f => Option(Value(f.Name), f.Name)))

Select(Spread(BindMultiple(sizes)),                      // Signal<IReadOnlyList<int>>
    Each(() => allSizes, n => n, n => Option(Value(n.ToString(CultureInfo.InvariantCulture)), $"Size {n}")))
```

**Values that aren't strings.** The browser holds every value as a string, so a number or date is
shown and read in one fixed form, whatever the culture: numbers as .NET formats them in the invariant
culture (`1.5`, `-2`, `9007199254740993`), dates as `yyyy-MM-dd`, times as `HH:mm` and date-times as
`yyyy-MM-ddTHH:mm`, with seconds and milliseconds only when they aren't zero. In a template,
`value="@x"` writes the same form, so options written that way always match. An option written
another way (`value="05"` for 5) still works once the user picks it, but a value set from code
selects only an option in the fixed form. An enum is written as its member name (`Red`, what
`value="@Color.Red"` writes), and a number is read too. For a record, use the form with `items` and `key`.

**Formats and cultures.** `BindFormatted` shows a number or date with a .NET format string in a
culture you give, and reads it back in that culture: `BindFormatted(price, "N2")` shows `1,234.50`.
Pass the culture as an `IFormatProvider`, such as a `NumberFormatInfo` with the separators you want;
NetWasm's runtime has the invariant culture only, so `CultureInfo.GetCultureInfo("de-DE")` isn't
available. A number is read back as loosely as .NET formats it: group separators, a sign in
parentheses, the culture's currency symbol and an exponent are accepted, so what `N2` or `C` shows
reads back. A date with a format must match it exactly. Inputs with a fixed form (`number`, `date`, …)
don't take a format: the browser decides how they look.

In a template, `@bind` picks the binder from the element and the overload from the bound value:

| Element | Bound value |
|---|---|
| `<input type="checkbox">` | a `bool`; or, with a `value` attribute, a list of strings, numbers or dates that holds that value or not |
| `<input type="radio" value="…">` | a string, `bool`, number or `DateTime`: checked while it equals the button's `value` |
| `<select>` | a string, number, `DateTime`, `bool` or enum |
| `<select multiple>` | a list of strings, numbers, dates or enum members |
| `date`, `time`, `month` and `week` inputs | `DateTime` (`TimeSpan` for `time`), `DateOnly` (`TimeOnly` for `time`), or a string |
| `<input type="file">` | a `BrowserFile?`, or a list of them |
| a `contenteditable` element | a string, as its text |
| any other input or `<textarea>` | a string, number, `DateTime` or `bool` |

Radio buttons and checkbox lists take enums too. A `Signal<string>` or `Signal<bool>` keeps the
binder it had before.

**Model binding is opt-in.** The typed binders, the `@bind:` options and the rest of this section
need the `NetWasmUIModelBinding` property in the project:

```xml
<PropertyGroup>
  <NetWasmUIModelBinding>true</NetWasmUIModelBinding>
</PropertyGroup>
```

Without it, `@bind` binds a `Signal<string>`, `Signal<bool>` or field as it always did, and an
`@bind:` option is an error that names the property. With it:

- `@bind` takes any value you can assign, not only a signal: a plain property (`Person.Name`), the
  item of an `@foreach` (`row.Title`), an indexer (`Rows[0].Title`). The template reads and assigns
  it through a `Model<T>`; a plain property isn't reactive, so what else shows it updates when
  something else re-renders it. To find out which expressions are signals, the build compiles the
  template twice.
- `@bind-Value` on a component whose parameter is a `Model<T>` passes it the value the same way, so a
  component can edit a plain property or a signal alike. A generic component infers its type
  argument from the bound value (`<GEditor @bind-Value="P.Name" />` is a `GEditor<string>`).
- `@bind:format="N2"` and `@bind:culture="Comma"` (a C# expression giving an `IFormatProvider`) use
  `BindFormatted` on text inputs and `<textarea>`; the format is literal text.
- A literal value on a component property takes the property's type: `Step="2"`,
  `Placement="Bottom"` (see [Templates](templates.md)). To find the type, a template that gives a
  component a number, `true` or `false`, or any single word (`Title="Hello"` too) is compiled with
  the C# compilation, like a template with `@bind`, and compiles again on every C# edit. With the
  property on, that is nearly every template that uses components.

```html
<input type="number" @bind="Quantity" />          @* Signal<int> *@
<input type="date" @bind="Day" />                  @* Signal<DateTime> *@
<select multiple @bind="Sizes">                    @* Signal<IReadOnlyList<int>> *@
    @foreach (var n in AllSizes) { <option value="@n">Size @n</option> }
</select>
```

Text binders wait for an IME composition (Japanese, Chinese, Korean input) to end before writing
the model. Text that doesn't parse, such as an empty number input or a half-typed `"-"`, leaves the model as
it is. While the user types, the element keeps their text as long as the model holds what that text
produced; when they commit it (`change`, usually on blur), the element shows the model's value.

**Modifiers** change the value on its way into the model, and optionally on its way back to the
element. They are plain C#: write one as `new ModelModifier<T>(toModel, toElement)`, usually behind a
static method, and apply it with `Modify`. Several apply in the order given:

```csharp
static ModelModifier<string> Trim() => new(v => v.Trim());
static ModelModifier<string> MaxLength(int max) => new(v => v.Length <= max ? v
    : v[..(max > 0 && char.IsHighSurrogate(v[max - 1]) ? max - 1 : max)]); // never half an emoji

Bind(((Model<string>)name).Modify(Trim(), MaxLength(40)))
```

**Options** change how and when the binder writes:

```csharp
Bind(query, new BindOptions { Debounce = 300, After = Search })
Bind(name, new BindOptions { Event = "change" })
```

| Option | Meaning |
|---|---|
| `Event` | `"input"` (default) writes on every keystroke; `"change"` when the value is committed |
| `After` | Runs after each write, in the same batch |
| `AfterAsync` | Starts after each write (after `After`); an exception it throws, then or later, goes to the nearest `ErrorBoundary` or `App.OnError`, or else to the browser console |
| `Debounce` | Writes once typing stops for that many milliseconds, and at once on commit. A write still waiting when the input is removed is dropped |

In a template, write them as `@bind:event`, `@bind:after` and `@bind:debounce`, and a value
modifier as C# in the bound expression:

```html
<input @bind="Query" @bind:debounce="300" @bind:after="Search" />
<input @bind="Nickname" @bind:event="change" />
<input @bind="Name.Modify(Trim())" @bind:after="SaveDraft" />
```

`@bind:after` takes a method that returns `void` or a `Task`; an async one becomes `AfterAsync`.
`@bind:event` is `"input"` or `"change"`. `@bind:debounce` can't be combined with
`@bind:event="change"`; the build reports it. Vue-style modifiers (`@bind.trim`, `@bind:number`) are
reported too, with what to write instead.

## Files

`@bind` on `<input type="file">` (`BindFile` in C#) gives the model a `BrowserFile`: its `Name`,
`Size`, `ContentType` (null when the browser can't tell) and `LastModified` (null when it gives no date). Bind a `Model<IReadOnlyList<BrowserFile>>` for several
files; the input gets `multiple`. A page can't choose files for the user, so the model reaches the
input one way only: setting it to null (or an empty list) clears the input.

```html
<input type="file" accept="image/*" @bind="Photo" />    @* Field<BrowserFile?> *@
```

```csharp
public Field<BrowserFile?> Photo => photo ??= form.Field<BrowserFile?>(null,
    FileValidators.MaxFileSize(2_000_000), FileValidators.Accept("image/*"));
```

The file validators, and the drop and paste events below, are in `NwUi.Primitives`
(`FileValidators` and `FileEvents`, namespace `NetWasm.UI.Primitives`), next to `DropZone`; the
core package has only what `@bind` on a file input needs.

`FileEvents.OnDropFiles(files => …, over)` makes an element a drop zone; `over`, a `Signal<bool>`, is true
while files are dragged over it. `OnPasteFiles(files => …)` takes pasted files, such as a
screenshot. Both prevent the browser's own handling only for files, so text is dragged and pasted
as usual. A dropped folder is expanded into the files it holds, each with its
`RelativePath` inside what was dropped (`photos/2026/a.jpg`); a file dropped on its own has its
name there. Reading a folder takes a moment, so `OnDropFiles` is called once all its files are
found. To keep a dropped home folder from freezing the tab, at most 10,000 files are read from
dropped folders; set another limit with `maxFiles`, and pass `tooMany` to tell the user when a drop
had more (it runs after `onFiles`, which gets the first ones):

```csharp
Spread(OnDropFiles(files => Add(files), over, tooMany: () => Warn("Only the first 50,000 files"), maxFiles: 50_000))
```

`<input type="file" webkitdirectory>` lets the user pick a folder, and its
files carry the same paths. Like names, paths come from the user's machine: check them on the
server.

A drop zone can't be used from the keyboard or a screen reader, and most phones can't drag files,
so dropping is a shortcut, not the only way in. The `DropZone` primitive (`NwUi.Primitives`) is a
drop area with a Browse button that opens the file picker. Dropped, picked and pasted files all
reach `OnFiles`. Its root has `data-state="over"` while files are dragged over it (`idle`
otherwise), for styling. `Accept` steers the picker, `Multiple = false` takes one file, and
`MaxFiles` with `OnTooMany` caps a batch of any kind:

```html
<DropZone Accept="image/*" MaxFiles="@(20)" AllowPaste="@true" OnFiles="@Add" OnTooMany="@Warn" class="drop">
    Drop images here, or
    <template slot="Browse">choose them</template>
</DropZone>
```

Built by hand, the same pieces are `OnDropFiles` and `OnPasteFiles` on an element, with a file input
next to it:

```csharp
Div(Class("drop"), Spread(OnDropFiles(files => Add(files), over)), Spread(OnPasteFiles(files => Add(files))),
    "Drop files here", Input(Type("file"), Attr("multiple", ""), OnChange(e => Add(e.Files))))
```

In a template, add them with `@attributes`:

```html
<div class="drop" data-over="@Over.Value" @attributes="FileEvents.OnDropFiles(Add, Over)">Drop files here</div>
```

The file's contents stay in the browser; a `BrowserFile` names it. The browser lets it go when the
component (or row) that received it is disposed, so keep a `BrowserFile` no longer than that. A page
that lives long and takes many files, such as pasted screenshots, can let one go sooner with
`file.Release()`.

In a handler of your own, read `e.Files` before any `await`. The browser holds an event's files
while the event is handled and keeps the ones read then; a file first read after an `await` still
has its name and size, but the browser has already let it go. The binders, `OnDropFiles`,
`OnPasteFiles` and `DropZone` read the files at once. An app that never reads `Files` doesn't carry
the file code.

Reading a file's contents, previews and uploads are not part of this yet.

## Validators

`Required`, `MinLength`, `MaxLength`, `Email`, `Digits`, `MustBeChecked` and `Must(predicate,
message)`; for files, `FileValidators` in `NwUi.Primitives` has `MaxFileSize(bytes)`,
`Accept("image/*,.pdf")` and `MaxFiles(count)`. All of them take an optional message.
`Each(validator)` runs a validator on each item of a list, such as
`Each(FileValidators.MaxFileSize(1_000_000))` for several files.

- The file validators pass when there is no file. To require one, add
  `Must<BrowserFile?>(f => f is not null, "Choose a file.")`. `Accept` is the check that holds: the
  `accept` attribute only steers the file picker, and files can still be dropped.

- `MinLength`, `Email` and `Digits` accept empty text. Combine them with `Required`.
- `Email` is deliberately loose; the server decides.
- Signals read inside `Must` are tracked. For example,
  `Must<string>(v => v == password.Value, "The passwords differ.")` re-validates when the other
  field changes.
- The validators use plain ASCII checks, not `Regex` or culture data, to keep the Wasm small.

## Form

`Form.Field(...)` creates a field that belongs to the form; `Add(field)` adds an existing one.

`Submit(handler)` does the following:

1. Marks the form as submitted, so every error shows.
2. If a field is invalid, moves focus to the first invalid input and stops.
3. Otherwise runs the handler. For an async handler, `Submitting` is true until the handler
   completes, and an exception ends up in `SubmitError`.
4. Ignores further submits while one is running.

`SubmitAsync(handler)` does the same and returns the task, to await the end of the submit. An exception
still goes to `SubmitError`, not to the task.

`IsValid`, `Dirty`, `SubmitAttempted`, `Submitting` and `SubmitError` are tracked. `Reset()`
resets every field and the submit state.

Add `novalidate` to `<form>` so the browser's own validation bubbles do not compete with these
messages.
