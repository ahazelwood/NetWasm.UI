# Forms and validation

`NetWasm.UI.Forms` gives you form fields with validation, accessible error messages and submit
handling. A `Form` holds the fields, each `Field<T>` holds a value and its validators, and
`form.Submit` runs your handler only when every field is valid:

```razor
<form novalidate @onsubmit="form.Submit(SaveAsync)">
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

The `/signup` page in `samples/Counter` (`SignupPage.nwui`) is the complete example.

Add `novalidate` to `<form>` so the browser's own validation bubbles don't compete with these
messages.

## Fields

A `Field<T>` is a [signal](reactivity.md) with validation state. Create one with
`form.Field(initial, validators…)`, or create it yourself and add it with `form.Add(field)`.

`@bind="field"` on an `<input>` (in C#, `Bind(field)`):

- binds the value both ways: the text for a `Field<string>`, `checked` for a `Field<bool>`;
- sets the input's `id` to `field.Id`, so `<label for="@field.Id">` works (see
  [Set a field's id](#set-a-fields-id));
- marks the field touched when the input loses focus;
- sets `aria-invalid` and `aria-describedby` while an error shows.

`FieldError(field)` renders the error in
`<span id="{Id}-error" class="field-error" aria-live="polite">`. The error shows once the field
is touched or the form is submitted (`ShowError`, `ShownError`). For an error element of your
own, give it `Id(field.ErrorId)`: that is the id `aria-describedby` points at.

| Member | Meaning |
|---|---|
| `Value` / `Peek()` | Tracked and untracked read |
| `Error`, `IsValid` | The message of the first failing validator, or `SetError`'s message |
| `Touched`, `Dirty` | Has lost focus once; differs from the initial value |
| `SetError(message)` | A server-side error, shown until the value changes |
| `MarkTouched()` | Marks the field touched, so its error shows |
| `Reset()` / `Reset(newInitial)` | Back to the initial value, or to a new one after saving |
| `Id` | `nwf1`, `nwf2`, … unless you set it |

### Set a field's id

By default a field gets a generated id (`nwf1`, `nwf2`, …), unique within one Wasm instance. Set
`field.Id` yourself before the field is rendered, in `OnInit`, when you need a stable id, or when
[several apps share a page](embedding.md) so the instances don't collide.

In C#, and in templates without [model binding](#turn-on-model-binding-in-templates), the field's
id replaces any `id` on the input.

With model binding on, an `id` written on the input in a template becomes the field's id, and
replaces one set in `OnInit`. With `<input id="email" @bind="email" />`, `email.Id` is `"email"`,
and the label, `FieldError` and `aria-describedby` use it. Some rules follow from that:

- Inside `@if`, `@switch` or a component's content, write the label and `FieldError` after the
  input: the field takes the id when the input is built.
- Inside `@foreach`, where every row would get the same id, each row's field keeps its own.
- Two bound inputs that can be on the page together can't have the same written `id` (error
  NWUI002). Only inputs in different branches of one `@if`/`else` chain, or in different cases of
  one `@switch`, can share one; two separate `@if` blocks can both be true.
- A component's template is the same for each instance, so an `id` written there must be unique on
  the page: use the component once, or leave the `id` out.

## Validate fields

Pass validators when you create a field. They are in `Validators` (`NetWasm.UI.Forms`):

```csharp
password = form.Field("", Validators.Required("Choose a password."), Validators.MinLength(8));
confirm = form.Field("", Validators.Must<string>(v => v == password.Value, "The passwords differ."));
```

| Validator | Checks |
|---|---|
| `Required()` | The text isn't empty |
| `MinLength(n)`, `MaxLength(n)` | The text length |
| `Email()` | The text looks like an e-mail address |
| `Digits()` | The text has digits only |
| `MustBeChecked()` | A `Field<bool>` is true |
| `Must(predicate, message)` | Any rule you write |
| `Each(validator)` | Runs a validator on each item of a list |

All of them take an optional message.

- `MinLength`, `Email` and `Digits` accept empty text. Combine them with `Required`.
- `Email` is deliberately loose; the server decides.
- Signals read inside `Must` are tracked. In the example above, `confirm` is validated again when
  `password` changes.
- The validators use plain ASCII checks, not `Regex` or culture data, to keep the Wasm small.

For files, `FileValidators` in `NwUi.Primitives` has `MaxFileSize(bytes)`,
`Accept("image/*,.pdf")` and `MaxFiles(count)`; see [Files](#files).

## Submit the form

Call `form.Submit(handler)` from the form's `onsubmit`. It:

1. Marks the form as submitted, so every error shows.
2. If a field is invalid, moves focus to the first invalid input and stops.
3. Otherwise runs the handler. For an async handler, `Submitting` is true until the handler
   completes, and an exception ends up in `SubmitError`.
4. Ignores further submits while one is running.

`form.SubmitAsync(handler)` does the same and returns the task, so you can await the end of the
submit. An exception still goes to `SubmitError`, not to the task.

`IsValid`, `Dirty`, `SubmitAttempted`, `Submitting` and `SubmitError` are tracked. `Reset()` resets
every field and the submit state.

## Bind other controls to a field

`@bind` works on text inputs (`Field<string>`) and checkboxes (`Field<bool>`). With
[model binding](#turn-on-model-binding-in-templates) on, it also binds numbers, dates and times
(`Field<int>`, `Field<DateTime>` and the other types in
[the binder table](#binding-any-value-with-modelt)), and multiple selects of those types.

A radio group binds to a `Signal<string>` with `@bind` on each button (each needs its `value`). It
doesn't get the field's `id` and ARIA state, since those belong to one element.

A `<select>` binds to a `Signal<string>` or `Field<string>` the same way, without model binding:

```razor
<select @bind="kind">
    <option value="plain">Plain (fast)</option>
    <option value="reactive">Reactive (live)</option>
</select>
```

- It shows the option whose `value` the signal holds, from the first render, in server-rendered
  pages too. An option without a `value` has its text as its value.
- Options can arrive later, from a `@foreach` for example: the select shows the bound option again
  whenever options are added. This uses a small browser module; see
  [Browser code size](#browser-code-size).
- When the bound value is empty and no option is, the select shows its first enabled option, as a
  plain HTML select does, and **writes that option's value to the signal or field**. So the value
  always matches what the user sees. It happens in the browser, once the options are there. A
  field changes but isn't marked touched, `@bind:after` runs, and your own `@onchange` doesn't.
- To start with nothing chosen instead, add an empty option: `<option value="">Choose…</option>`.
- When the bound value isn't empty and no option has it, the select is blank and the value is kept.
- A `<select multiple>`, and one with a `size` over 1, may have nothing selected, as in HTML.
- In C#, `Bind` does none of this for a select: put it after the options, as in
  `Select(Option(Value("a"), "A"), Spread(Bind(kind)))`, or use
  [`BindSelect`](#bind-a-selects-options).

For any other control, such as a `<select>` of enum values or the input of a custom component, bind
the value yourself and add `FieldAttributes(field)`. That gives the control everything else `@bind`
does: the `id`, touched on blur, the `aria-*` attributes, and the focus when a submit finds the
field invalid:

```razor
<label for="@age.Id">Age</label>
<input type="number" value="@age.Value"
       @oninput="(DomEvent e) => age.Value = int.TryParse(e.Value, out var n) ? n : 0"
       @attributes="FieldAttributes(age)" />
@render(FieldError(age))
```

In C#: `Input(Type("number"), Value(() => age.Value.ToString()), OnInput(…), Spread(FieldAttributes(age)))`.

`FieldAttributes` marks the field touched when the control loses focus. `@bind` on a checkbox also
marks it on change, so its error shows at once. Do the same for a control that changes without
moving focus, such as a `<select>`: call `field.MarkTouched()` in its change handler.

### A Select primitive

The `Select` from NwUi.Primitives (see [Building a headless library](headless-libraries.md#select))
works in a native form when it has a `Name`:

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

- It renders a visually hidden `<input>` with that name next to the trigger and keeps the selected
  value in it, so a plain `<form>` submit or `new FormData(form)` carries it.
- With `Required`, an empty select blocks a native submit. The browser points its "select an item"
  message at the trigger, and the focus it gives the hidden input moves on to the trigger.
- A native form reset (a `<button type="reset">` or `form.reset()`) puts the select back to the
  value it started with (`DefaultValue`, or the bound signal's value when it was built) and reports
  it through `OnValueChange`.

To validate it with a `Form` instead:

1. Bind `Value` to a `Signal<string?>`.
2. In `OnValueChange`, copy the value into a field and call `field.MarkTouched()` (picking an item
   doesn't blur anything). A native form reset also comes through here, so the field follows it.
3. Put `FieldAttributes(field)` on the `SelectTrigger`. If that gives the trigger its own `id`,
   label the `SelectContent` with `aria-labelledby` as well.

### Follow a form reset

A `<button type="reset">` or `form.reset()` puts the browser's own inputs back to their initial
values. A control of your own that keeps its value in a signal isn't told, so what it shows and what
the form submits can differ. `OnFormReset` tells it:

```csharp
protected override Node Build()
{
    var root = Div(Attr("role", "radiogroup"), …, Input(Type("hidden"), Attr("name", Name), Attr("value", () => value.Value)));
    OnFormReset(root, () => value.Value = initial);
    return root;
}
```

- Pass any element inside the form, the form itself, or a form control tied to it with `form="id"`. The form is
  looked up at each reset, so a control that moved follows its new form.
- The handler runs after the browser has reset its own controls, and not when a `reset` listener
  prevented the reset. That is a task later: code right after `form.reset()` still reads the old values
  from the signals.
- A native input goes back to its `value` attribute, whatever signal it is bound to. Give an input
  you bind yourself that attribute too (`Attr("value", initial)`), so that both agree.
- In a template, call it from `OnMount` with the element from `@ref`.
- It is removed with the component that added it; see
  [when a listener is removed](components.md#listen-on-the-document-or-window).
- In tests, `TestRenderer.ResetForm(form)` resets a form.

A form inside a shadow root works when the control is in it too. A script that stops the `reset`
event in a capture listener on `window` hides the reset.

## Binding any value with `Model<T>`

A `Model<T>` is a getter and a setter. The binders in `NetWasm.UI.Binding` take one, so a control
can bind to a signal, a field, a `[Reactive]` property, or anything else you can read and write. A
`Signal<T>` or `Field<T>` converts to a `Model<T>` implicitly; a field keeps its `id`, touched and
ARIA state. In C#, import the binders next to `Html`:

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

Every binder also takes an optional [`BindOptions`](#choose-when-the-model-is-written).

`model.Map(to, from)` gives a model of another type over this one. Reads convert with `to`, writes
convert back with `from`, and a form field behind the model stays attached.

### Turn on model binding in templates

In templates, `@bind` with these typed binders needs the `NetWasmUIModelBinding` property in the
project. It is opt-in for now:

```xml
<PropertyGroup>
  <NetWasmUIModelBinding>true</NetWasmUIModelBinding>
</PropertyGroup>
```

Without it, `@bind` binds a `Signal<string>`, `Signal<bool>` or field, or a `[Reactive]` property of
type `string` or `bool`, and an `@bind:` option is an error that names the property. The C# binders above work either way.

With it, `@bind` picks the binder from the element and the overload from the bound value:

```html
<input type="number" @bind="Quantity" />          @* Signal<int> *@
<input type="date" @bind="Day" />                  @* Signal<DateTime> *@
<select multiple @bind="Sizes">                    @* Signal<IReadOnlyList<int>> *@
    @foreach (var n in AllSizes) { <option value="@n">Size @n</option> }
</select>
```

| Element | Bound value |
|---|---|
| `<input type="checkbox">` | A `bool`; or, with a `value` attribute, a list of strings, numbers or dates that holds that value or not |
| `<input type="radio" value="…">` | A string, `bool`, number or `DateTime`: checked while it equals the button's `value` |
| `<select>` | A string, number, `DateTime`, `bool` or enum |
| `<select multiple>` | A list of strings, numbers, dates or enum members |
| `date`, `time`, `month` and `week` inputs | `DateTime` (`TimeSpan` for `time`), `DateOnly` (`TimeOnly` for `time`), or a string |
| `<input type="file">` | A `BrowserFile?`, or a list of them |
| A `contenteditable` element | A string, as its text |
| Any other input or `<textarea>` | A string, number, `DateTime` or `bool` |

Radio buttons and checkbox lists take enums too. A `Signal<string>` or `Signal<bool>` keeps the
binder it had before.

Model binding also changes these:

- `@bind` takes any value you can assign, not only a signal: a plain property (`Person.Name`), the
  item of an `@foreach` (`row.Title`), an indexer (`Rows[0].Title`). The template reads and assigns
  it through a `Model<T>`. A plain property isn't reactive, so other places that show it update
  only when something else re-renders them. To find out which expressions are signals, the build
  compiles the template twice.
- `@bind-Value` on a component whose parameter is a `Model<T>` passes it the value the same way, so
  a component can edit a plain property or a signal alike. A generic component infers its type
  argument from the bound value (`<GEditor @bind-Value="P.Name" />` is a `GEditor<string>`).
- `@bind:format="N2"` and `@bind:culture="Comma"` (a C# expression giving an `IFormatProvider`)
  use `BindFormatted` on text inputs and `<textarea>`. The format is literal text.
- A literal value on a component property takes the property's type: `Step="2"`,
  `Placement="Bottom"` (see [Templates](templates.md)). To find the type, a template that gives a
  component a number, `true` or `false`, or any single word (`Title="Hello"` too) is compiled with
  the C# compilation, like a template with `@bind`, and compiles again on every C# edit. With the
  property on, that is nearly every template that uses components.
- A written `id` on a bound input becomes the field's id; see [Set a field's id](#set-a-fields-id).

### Bind a select's options

```csharp
Select(Spread(BindSelect(fruit, () => fruits, f => f.Name)),
    Each(() => fruits, f => f.Name, f => Option(Value(f.Name), f.Name)))

Select(Spread(BindMultiple(sizes)),                      // Signal<IReadOnlyList<int>>
    Each(() => allSizes, n => n, n => Option(Value(n.ToString(CultureInfo.InvariantCulture)), $"Size {n}")))
```

The value of a `<select>` bound with `BindSelect`, and the selection of one bound with
`BindMultiple`, are applied again when options are added or changed. So the binding can come
before the options, and options can arrive later. When the key of the model's value is empty and no
option's value is, `BindSelect` writes the item of the first enabled option, as `@bind` does.

### Bind editable text

`BindText` reads and writes the element's `innerText`. A line the user adds is a `\n` in the model,
and a `\n` in the model shows as a line break. It works with `contenteditable="true"` and
`"plaintext-only"`, on any element. Formatting the user adds (bold, lists) isn't kept, only the
text.

Put it on the editing host, the element with `contenteditable`. The browser sends `input` events
to the host, so an element inside an editable one, or a page with `document.designMode` on, gets
none.

### Numbers, dates and enums

The browser holds every value as a string, so a number or date is shown and read in one fixed form,
whatever the culture:

- numbers as .NET formats them in the invariant culture (`1.5`, `-2`, `9007199254740993`);
- dates as `yyyy-MM-dd`, times as `HH:mm` and date-times as `yyyy-MM-ddTHH:mm`, with seconds and
  milliseconds only when they aren't zero;
- an enum as its member name (`Red`, what `value="@Color.Red"` writes). A number is read too.

In a template, `value="@x"` writes the same form, so options written that way always match. An
option written another way (`value="05"` for 5) still works once the user picks it, but a value set
from code selects only an option in the fixed form. For a record, use `BindSelect` with `items` and
`key`.

### Show numbers and dates in a format

`BindFormatted` shows a number or date with a .NET format string in a culture you give, and reads
it back in that culture: `BindFormatted(price, "N2")` shows `1,234.50`.

- Pass the culture as an `IFormatProvider`, such as a `NumberFormatInfo` with the separators you
  want. NetWasm's runtime has the invariant culture only, so `CultureInfo.GetCultureInfo("de-DE")`
  isn't available.
- A number is read back as loosely as .NET formats it: group separators, a sign in parentheses, the
  culture's currency symbol and an exponent are accepted, so what `N2` or `C` shows reads back.
- A date with a format must match it exactly.
- Inputs with a fixed form (`number`, `date`, …) don't take a format: the browser decides how they
  look.

### How typing reaches the model

- Text binders wait for an IME composition (Japanese, Chinese, Korean input) to end before writing
  the model.
- Text that doesn't parse, such as an empty number input or a half-typed `"-"`, leaves the model as
  it is.
- While the user types, the element keeps their text as long as the model holds what that text
  produced. When they commit it (`change`, usually on blur), the element shows the model's value.

### Transform the value with modifiers

A modifier changes the value on its way into the model, and optionally on its way back to the
element. Modifiers are plain C#: write one as `new ModelModifier<T>(toModel, toElement)`, usually
behind a static method, and apply it with `Modify`. Several apply in the order given:

```csharp
static ModelModifier<string> Trim() => new(v => v.Trim());
static ModelModifier<string> MaxLength(int max) => new(v => v.Length <= max ? v
    : v[..(max > 0 && char.IsHighSurrogate(v[max - 1]) ? max - 1 : max)]); // never half an emoji

Bind(((Model<string>)name).Modify(Trim(), MaxLength(40)))
```

### Choose when the model is written

`BindOptions` changes how and when the binder writes:

```csharp
Bind(query, new BindOptions { Debounce = 300, After = Search })
Bind(name, new BindOptions { Event = "change" })
```

| Option | Meaning |
|---|---|
| `Event` | `"input"` (default) writes on every keystroke; `"change"` writes when the value is committed |
| `After` | Runs after each write, in the same batch |
| `AfterAsync` | Starts after each write (after `After`). An exception it throws, then or later, goes to the nearest `ErrorBoundary` or `App.OnError`, or else to the browser console |
| `Debounce` | Writes once typing stops for that many milliseconds, and at once on commit. A write still waiting when the input is removed is dropped |

In a template, write them as `@bind:event`, `@bind:after` and `@bind:debounce`, and a modifier as
C# in the bound expression:

```html
<input @bind="Query" @bind:debounce="300" @bind:after="Search" />
<input @bind="Nickname" @bind:event="change" />
<input @bind="Name.Modify(Trim())" @bind:after="SaveDraft" />
```

- `@bind:after` takes a method that returns `void` or a `Task`; an async one becomes `AfterAsync`.
  It also takes code to run, as an event does: `@bind:after="Save(item)"`.
- `@bind:event` is `"input"` or `"change"`.
- `@bind:debounce` can't be combined with `@bind:event="change"`; the build reports it.
- Vue-style modifiers (`@bind.trim`, `@bind:number`) are reported too, with what to write instead.

### Browser code size

A `<select multiple>`'s selection in `DomEvent.Values`, `DomEvent.IsComposing`, a contenteditable
element's text and re-applying a select's value when its options change live in the browser module
`nwui.binding` (`binding.mjs`). The build bundles it only into apps that use them. An app that sets
a `<select>`'s value with `Html.Value` or the older `Html.Bind` alone doesn't load it. In a template
without model binding, `@bind` loads it on a `<select>`, and on nothing else.

## Files

`@bind` on `<input type="file">` (`BindFile` in C#) gives the model a `BrowserFile`:

```html
<input type="file" accept="image/*" @bind="Photo" />    @* Field<BrowserFile?> *@
```

```csharp
public Field<BrowserFile?> Photo => photo ??= form.Field<BrowserFile?>(null,
    FileValidators.MaxFileSize(2_000_000), FileValidators.Accept("image/*"));
```

- A `BrowserFile` has `Name`, `Size`, `ContentType` (null when the browser can't tell) and
  `LastModified` (null when the browser gives no date).
- Bind a `Model<IReadOnlyList<BrowserFile>>` for several files; the input gets `multiple`.
- A page can't choose files for the user, so the model reaches the input one way only: setting it
  to null (or an empty list) clears the input.
- Reading a file's contents, previews and uploads are not supported yet.

The file validators, the drop and paste events and `DropZone` are in `NwUi.Primitives` (namespace
`NetWasm.UI.Primitives`). The core package has only what `@bind` on a file input needs.

### Validate files

`FileValidators` has `MaxFileSize(bytes)`, `Accept("image/*,.pdf")` and `MaxFiles(count)`. For
several files, wrap a single-file validator in `Each`:
`Validators.Each(FileValidators.MaxFileSize(1_000_000))`.

- The file validators pass when there is no file. To require one, add
  `Validators.Must<BrowserFile?>(f => f is not null, "Choose a file.")`.
- `Accept` is the check that holds. The `accept` attribute only steers the file picker, and files
  can still be dropped.

### Add a drop zone

The `DropZone` primitive is a drop area with a Browse button that opens the file picker. Dropped,
picked and pasted files all reach `OnFiles`:

```html
<DropZone Accept="image/*" MaxFiles="@(20)" AllowPaste="@true" OnFiles="@Add" OnTooMany="@Warn" class="drop">
    Drop images here, or
    <template slot="Browse">choose them</template>
</DropZone>
```

- Its root has `data-state="over"` while files are dragged over it (`idle` otherwise), for styling.
- `Accept` steers the picker, `Multiple = false` takes one file, and `MaxFiles` with `OnTooMany`
  caps a batch of any kind.

A drop zone can't be used from the keyboard or a screen reader, and most phones can't drag files.
Make dropping a shortcut, not the only way in: keep a Browse button or a file input next to it.

### Handle drops and pastes yourself

`FileEvents.OnDropFiles(files => …, over)` makes any element a drop zone. `over`, a
`Signal<bool>`, is true while files are dragged over it. `FileEvents.OnPasteFiles(files => …)`
takes pasted files, such as a screenshot. With a file input next to them, these are the pieces
`DropZone` is made of:

```csharp
Div(Class("drop"), Spread(OnDropFiles(files => Add(files), over)), Spread(OnPasteFiles(files => Add(files))),
    "Drop files here", Input(Type("file"), Attr("multiple", ""), OnChange(e => Add(e.Files))))
```

In a template, add them with `@attributes`:

```html
<div class="drop" data-over="@Over.Value" @attributes="FileEvents.OnDropFiles(Add, Over)">Drop files here</div>
```

- Both prevent the browser's own handling only for files, so text is dragged and pasted as usual.
- A dropped folder is expanded into the files it holds, each with its `RelativePath` inside what
  was dropped (`photos/2026/a.jpg`). A file dropped on its own has its name there.
- `<input type="file" webkitdirectory>` lets the user pick a folder, and its files carry the same
  paths. Like names, paths come from the user's machine: check them on the server.
- Reading a folder takes a moment, so `OnDropFiles` is called once all its files are found.
- To keep a dropped home folder from freezing the tab, at most 10,000 files are read from dropped
  folders. Set another limit with `maxFiles`, and pass `tooMany` to tell the user when a drop had
  more. It runs after `onFiles`, which gets the first ones:

  ```csharp
  Spread(OnDropFiles(files => Add(files), over, tooMany: () => Warn("Only the first 50,000 files"), maxFiles: 50_000))
  ```

### How long a file lives

The file's contents stay in the browser; a `BrowserFile` only names it.

- The browser lets the file go when the component (or row) that received it is disposed, so keep a
  `BrowserFile` no longer than that. A long-lived page that takes many files, such as pasted
  screenshots, can let one go sooner with `file.Release()`.
- In a handler of your own, read `e.Files` before any `await`. The browser holds an event's files
  while the event is handled, and keeps the ones read then. A file first read after an `await`
  still has its name and size, but the browser has already let it go. The binders, `OnDropFiles`,
  `OnPasteFiles` and `DropZone` read the files at once.
- An app that never reads `Files` doesn't carry the file code.
