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
- sets the input's `id` to `field.Id`, so `<label for="@field.Id">` works;
- marks the field touched on blur;
- sets `aria-invalid` and `aria-describedby` while an error shows.

`FieldError(field)` renders `<span id="{Id}-error" class="field-error" aria-live="polite">`
with the error. The error shows once the field is touched or the form is submitted
(`ShowError`, `ShownError`).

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

`@bind` covers text (`Field<string>`) and checkboxes (`Field<bool>`). A radio group binds to a
`Signal<string>` with `@bind` on each button (each needs its `value`), without the field's `id` and
ARIA state, since those belong to one element. For any other control, such as
a number input bound to a `Field<int>`, a `<select>` of enum values or the input of a custom
component, bind the value yourself and add `FieldAttributes(field)`. It gives the control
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
            <SelectItem Value="S" TextValue="Small">Small</SelectItem>
            <SelectItem Value="M" TextValue="Medium">Medium</SelectItem>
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

## Validators

`Required`, `MinLength`, `MaxLength`, `Email`, `Digits`, `MustBeChecked` and `Must(predicate,
message)`. All of them take an optional message.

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

`IsValid`, `Dirty`, `SubmitAttempted`, `Submitting` and `SubmitError` are tracked. `Reset()`
resets every field and the submit state.

Add `novalidate` to `<form>` so the browser's own validation bubbles do not compete with these
messages.
