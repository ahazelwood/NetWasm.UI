# Building a headless library

A headless library ships behaviour without looks: a dialog, a menu or tabs with the right
keyboard handling, focus moves and ARIA attributes. The app, or a design-system library on top,
adds the styles.

This page is the reference for building one. It covers:

- [`NwUi.Primitives`](#building-on-nwuiprimitives), the headless components released with
  NetWasm.UI, which a design system can wrap instead of writing its own;
- the NetWasm.UI APIs that headless components are built from;
- the [conventions](#api-conventions) that make components from different libraries look alike
  to callers;
- patterns for common widgets, an accessibility checklist and what to test.

New to this? [Build a component library](component-library-tutorial.md) goes from
`dotnet new netwasm-ui-lib` to a published package in six steps.

The examples come from this repository: `NwUi.Primitives` (`src/NetWasm.UI.Primitives`) is a
small headless library, `samples/Primitives.Theme` styles it, and `samples/Primitives` uses both.
The primitives target `netstandard2.1`, so the same build runs in the browser and in `net10.0`
tests; see [Your own libraries](libraries.md#your-own-libraries) for the project file.

## Layers

A typical stack has three packages:

1. **Headless** (`MyUi.Headless`): components with behaviour, state and ARIA, and no CSS. They
   take `class` and any other attribute from their tag with
   [attribute splatting](templates.md#attribute-splatting), and publish their state as
   `data-state`, `aria-expanded` and similar attributes for CSS to select on.
2. **Design system** (`MyUi.Material`, `MyUi.Fluent`): thin components that wrap the headless
   ones, set classes, and ship a stylesheet as an [`NwUiAsset`](libraries.md#stylesheets-scripts-and-fonts).
   Each design system is a separate package with its own CSS.
3. **App**: references one design system (or the headless package and its own CSS), and
   overrides styles with its own stylesheet, which is linked after the libraries'.

## Building on NwUi.Primitives

A design system can wrap the components of `NwUi.Primitives` instead of writing its own, in its
own repository. Reference both packages with the same capped version range:

```xml
<PackageReference Include="NwUi" Version="[0.23.0, 0.24.0)" />
<PackageReference Include="NwUi.Primitives" Version="[0.23.0, 0.24.0)" />
```

The components are in the `NetWasm.UI.Primitives` namespace:

| Component | Parts | Reference |
|---|---|---|
| `Disclosure` | | [Disclosure and accordion](#disclosure-and-accordion) |
| `Accordion` | `AccordionItem`, `AccordionTrigger`, `AccordionContent` | [Accordion](#accordion) |
| `Tabs` | `TabList`, `Tab`, `TabPanel` | [Build a compound component](#build-a-compound-component) |
| `Dialog` | `DialogTrigger`, `DialogContent`, `DialogTitle`, `DialogDescription`, `DialogClose` | [Dialog and AlertDialog](#dialog-and-alertdialog) |
| `AlertDialog` | `AlertDialogTrigger`, `AlertDialogContent`, `AlertDialogTitle`, `AlertDialogDescription`, `AlertDialogAction`, `AlertDialogCancel` | [Dialog and AlertDialog](#dialog-and-alertdialog) |
| `Popover` | `PopoverTrigger`, `PopoverContent`, `PopoverClose` | [Popover](#popover) |
| `Tooltip` | `TooltipProvider`, `TooltipTrigger`, `TooltipContent` | [Tooltip](#tooltip) |
| `Menu` | `MenuTrigger`, `MenuContent`, `MenuItem`, `MenuCheckboxItem`, `MenuRadioGroup`, `MenuRadioItem`, `MenuItemIndicator`, `MenuLabel`, `MenuGroup`, `MenuSeparator` | [Menu](#menu) |
| `Select` | `SelectTrigger`, `SelectValue`, `SelectContent`, `SelectItem`, `SelectGroup`, `SelectLabel`, `SelectSeparator` | [Select](#select) |
| `Combobox` | `ComboboxLabel`, `ComboboxInput`, `ComboboxContent`, `ComboboxItem`, `ComboboxEmpty`, `ComboboxGroup`, `ComboboxGroupLabel` | [Combobox](#combobox) |
| `MultiCombobox` | `MultiComboboxLabel`, `MultiComboboxChips`, `MultiComboboxChip`, `MultiComboboxChipRemove`, `MultiComboboxInput`, `MultiComboboxContent`, `MultiComboboxItem`, `MultiComboboxEmpty`, `MultiComboboxGroup`, `MultiComboboxGroupLabel` | [MultiCombobox](#multicombobox) |
| `Command` | `CommandInput`, `CommandList`, `CommandItem`, `CommandGroup`, `CommandSeparator`, `CommandEmpty`, `CommandDialog` | [Command](#command) |
| `DropZone` | | [Forms](forms.md) |
| `FocusScope` | | [Keep focus in a panel](#keep-focus-in-a-panel) |
| `RovingFocus`, `Typeahead` | helpers, not components | [Move focus with the arrow keys](#move-focus-with-the-arrow-keys), [Jump to an item by typing](#jump-to-an-item-by-typing) |

`samples/Primitives.Theme` is a design system built this way. The E2E and unit tests run it on
every pull request, so a change to the primitives that breaks a design system shows up here first.

### Pin compatible versions

`NwUi.Primitives` has the same version as `NwUi`, and you upgrade them together. Its public API
is tracked in `PublicAPI.*.txt` like the other packages, and its pack validates the package
against the previous release. In 0.x a minor release may still change it, with the change listed
in the [CHANGELOG](../CHANGELOG.md).

So cap the range as above (see [Packaging and versioning](libraries.md#packaging-and-versioning))
and keep a table in the design system's README:

| MyUi.Fluent | NwUi and NwUi.Primitives |
|---|---|
| 1.1.x | 0.18.x |
| 1.0.x | 0.17.x |

### Preview packages

To build a design system against changes before they are released, use the preview packages.
Every push to `main` that changes the libraries publishes the `NwUi*` packages (not the
templates) to GitHub Packages, with the next minor version and a CI suffix: after the 0.23.0
release they are `0.24.0-ci.<run>`. Add the feed in `nuget.config`:

```xml
<configuration>
  <packageSources>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="nwui-preview" value="https://nuget.pkg.github.com/matengo/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <nwui-preview>
      <add key="Username" value="%NWUI_FEED_USER%" />
      <add key="ClearTextPassword" value="%NWUI_FEED_TOKEN%" />
    </nwui-preview>
  </packageSourceCredentials>
</configuration>
```

GitHub Packages asks for a token even for public packages: a personal access token with
`read:packages`, set in the environment and stored as a secret in CI.

Make the version a property, so CI can build once against the range and once against the newest
preview:

```xml
<PropertyGroup>
  <NwUiVersion Condition="'$(NwUiVersion)' == ''">[0.23.0, 0.24.0)</NwUiVersion>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="NwUi" Version="$(NwUiVersion)" />
  <PackageReference Include="NwUi.Primitives" Version="$(NwUiVersion)" />
</ItemGroup>
```

```shell
dotnet test                            # the supported release
dotnet test -p:NwUiVersion='*-*'       # the newest version, previews included
```

## Primitives reference

Each section shows the markup first, then the behaviour, the attributes to style on, and what is
not in this version. All primitives follow the [API conventions](#api-conventions): `Open` or
`Value` for controlled state, `DefaultOpen` or `DefaultValue` for uncontrolled state, and
`On…Change` callbacks that report only what the user does.

**Escape closes only the topmost overlay.** `Dialog`, `Popover`, `Menu`, `Select`, `Tooltip` and
the `Combobox` list share one stack of open layers. A select, menu, tooltip or combobox list
inside a dialog or popover closes on its own, and the next Escape closes the dialog or popover.

### Accordion

A list of disclosures whose root keeps the open value
(`src/NetWasm.UI.Primitives/Accordion.cs`):

```razor
<Accordion DefaultValue="a" Collapsible="@true" class="faq">
    <AccordionItem Value="a">
        <AccordionTrigger>Question A</AccordionTrigger>
        <AccordionContent>Answer A</AccordionContent>
    </AccordionItem>
    <AccordionItem Value="b" Disabled="@true">…</AccordionItem>
</Accordion>
```

- **Open items.** `Value`/`DefaultValue`/`OnValueChange` keep one item open; `Collapsible` lets
  it close too. `Multiple="@true"` with `Values`/`DefaultValues`/`OnValuesChange` keeps any
  number open.
- **Keyboard.** Each trigger is a `button` inside a heading (`HeadingLevel`, default 3) and a tab
  stop. Up and Down (Left and Right with `Vertical="@false"`, swapped by `Dir="rtl"`), Home and
  End move focus in the order the items are shown and skip disabled items, without scrolling the
  page. Enter and Space toggle.
- **Content.** The content is a `role=region` labelled by its trigger, `hidden` while closed.

**Animate the height.** The content's children sit in an inner `div` that it measures, and it
puts the height in `--nwui-accordion-content-height` on the region. So CSS can animate the height
both ways (pad the inner `div`, not the region). An item that is open on load does not animate
in: until its first measurement, the region has inline
`transition-duration: 0s; animation-name: none`.

```css
.faq [role=region] { overflow: hidden; height: var(--nwui-accordion-content-height);
    transition: height .2s, display .2s allow-discrete; }
.faq [role=region][hidden] { height: 0; }
@starting-style { .faq [role=region]:not([hidden]) { height: 0; } }
```

### Dialog and AlertDialog

A modal dialog built on `<dialog>` and `showModal()` (`src/NetWasm.UI.Primitives/Dialog.cs`):

```razor
<Dialog @bind-Open="EditOpen" OnOpenChange="@(open => Log(open))">
    <DialogTrigger>Edit profile</DialogTrigger>
    <DialogContent>
        <DialogTitle>Edit profile</DialogTitle>
        <DialogDescription>Change your name.</DialogDescription>
        <input @bind="Name" />
        <DialogClose>Done</DialogClose>
    </DialogContent>
</Dialog>
```

- **State.** `Dialog` keeps the open state: `Open` (a `Signal<bool>` for controlled use) or
  `DefaultOpen`. `OnOpenChange` fires for user actions only: the trigger, a `DialogClose`, Escape
  and a backdrop click. Writing the signal yourself doesn't fire it.
- **Content.** `DialogContent` is the `<dialog>`, with `aria-modal`, `aria-labelledby` and
  `aria-describedby` pointing at the `DialogTitle` (`h2`) and `DialogDescription` (`p`) when they
  exist. It closes on a click on the backdrop when the press started there too
  (`CloseOnBackdrop`, default true).
- **Focus.** The browser focuses the dialog's first focusable element; `AutoFocus="false"`
  focuses the dialog itself. When the trigger opened it, focus goes back to the trigger on close,
  also in Safari, which doesn't focus a clicked button.
- **Alert dialog.** `AlertDialog` is for a confirmation that needs an answer:
  `role="alertdialog"`, the backdrop doesn't close it, and focus starts on the cancel button.
  Escape still closes it, as a cancel. Put the action's work in the `AlertDialogAction`'s
  `@onclick`.

**Styling.** The root, the trigger and the content set `data-state="open"` or `"closed"`. The content's is set before
`close()`, so a style keyed on it applies while the dialog leaves. Exit animations and scroll lock
are CSS only, in the design system. The dialog stays in the DOM, so it needs no `AnimateExit`:
transition `display` and `overlay` with `allow-discrete` and start from `@starting-style`. Lock the
page with `html:has(dialog:modal) { overflow: hidden; }`. `samples/Primitives.Theme/theme.css`
does both.

**Not in this version:** a non-modal dialog; the dialog is always modal for now. A sheet or
drawer is a `Dialog` styled to slide in from an edge, so there is no separate primitive for it.

### Popover

A non-modal panel anchored to a button, for pickers, filters and small forms:

```razor
<Popover @bind-Open="FiltersOpen">
    <PopoverTrigger>Filters</PopoverTrigger>
    <PopoverContent aria-label="Filters" Side="bottom" Align="start" SideOffset="@(4.0)">
        …
        <PopoverClose>Done</PopoverClose>
    </PopoverContent>
</Popover>
```

`PopoverContent` is a native `popover="auto"` element. The browser puts it in the top layer, so
`overflow` and `z-index` cannot clip it and no portal is needed. The browser also closes it on
Escape and on a click outside, and keeps nested popovers open together: a `Popover` inside the
content of another is its child.

**Placement.** C# places the panel. The browser's CSS anchor positioning is not used, because
Firefox and Safari do not have it yet. `Menu`, `Select`, `Combobox`, `MultiCombobox` and `Tooltip`
use the same placement and props.

- **Side and alignment.** `Side` (`"top"`, `"right"`, `"bottom"`, `"left"`) and `Align`
  (`"start"`, `"center"`, `"end"`) say where it goes. `SideOffset` is the gap to the trigger and
  `AlignOffset` moves it along the trigger's edge, in pixels.
- **Flipping and shifting.** With `AvoidCollisions` (the default), the panel flips to the
  opposite side when it does not fit and that side has more room. It also shifts along the edge
  to stay in the viewport, but never so far that it leaves the trigger. `CollisionPadding` keeps
  it that far from the viewport's edges.
- **Following.** It moves with the trigger while the page or any scroll container scrolls, and
  when the window, the trigger or the panel resizes.
- **No flicker.** It is shown, measured and moved in the same task, so it is never painted in the
  wrong place.

**Accessibility and focus.** The panel has `role="dialog"`; give it a name with `aria-label` or
`aria-labelledby`. The trigger has `aria-haspopup="dialog"`, `aria-expanded` and `aria-controls`.
When the popover opens, focus moves to its first focusable element, or to the panel itself when
there is none; set `AutoFocus="@false"` to leave focus on the trigger. When it closes with focus
inside, focus returns to the trigger. The panel's `id` is generated so that the trigger can point
at it, so select the panel by a class or a `data-*` attribute.

**Styling.** The panel has `data-state` (`"open"` or `"closed"`), and `data-side` and `data-align`
with the placement it actually got after flipping. It also has these CSS variables:

- `--nwui-anchor-width` and `--nwui-anchor-height`: the trigger's size, for example to make a
  panel as wide as its trigger;
- `--nwui-available-width` and `--nwui-available-height`: the room on the chosen side, for
  example `max-height: var(--nwui-available-height); overflow: auto`.

**Not in this version:** a modal mode (focus trapped and the page inert behind it; use a
[dialog](#dialog-and-alertdialog)), and logical alignment in right-to-left documents (`"start"`
is always the left or top edge).

### Tooltip

A short text that describes a button, shown on hover and on keyboard focus:

```razor
<TooltipProvider DelayMs="@(700)" SkipDelayMs="@(300)">
    <Tooltip>
        <TooltipTrigger class="icon-btn" aria-label="Add">+</TooltipTrigger>
        <TooltipContent Side="top" SideOffset="@(6.0)">Add to library</TooltipContent>
    </Tooltip>
</TooltipProvider>
```

- **Opening.** It opens when a mouse or pen rests on the trigger for `DelayMs` (700 ms by
  default; set it on the `TooltipProvider` or on one `Tooltip`), and at once when the trigger gets
  focus from the keyboard. Touch does not open it, and neither does the focus that follows a click
  or a tap on the trigger.
- **Skipping the delay.** `TooltipProvider` is optional and shares its delays with the tooltips
  inside it. Once one of them has been open, the next one opens without the delay until
  `SkipDelayMs` (300 ms) after it closed, so moving along a toolbar does not wait on every button.
  Only one tooltip of a provider is open at a time.
- **Closing.** It closes when the pointer leaves the trigger, unless it moves into the tooltip:
  the text can be hovered, for example to magnify it (WCAG 1.4.13). It also closes when the trigger
  loses focus, on a click on the trigger and on Escape.
- **State.** `Open`, `DefaultOpen` and `OnOpenChange` work as on `Popover`.

**What it renders.** `TooltipContent` has `role="tooltip"` and is a `popover="manual"` element in
the top layer. Inside an open dialog, popover, menu or select it is a `popover="auto"` nested in
it, so Escape closes only the tooltip. It is placed like a [popover](#popover), with the same
props, but `Side` is `"top"` by default. It never takes focus. While it is open, the trigger
points at it with `aria-describedby`.

The tooltip describes the trigger; it does not name it. Give an icon-only trigger an
`aria-label`.

**Styling.** The trigger and the content have `data-state`: `"delayed-open"` after the hover
delay, `"instant-open"` on focus, in the skip window or when the app opened it, and `"closed"`.
The content also has `data-side` and `data-align`.

**Text only.** Users cannot move focus into a tooltip, and touch users cannot open it. So links,
buttons and anything else interactive belong in a [popover](#popover) instead. Do not put
information that a touch user needs only in a tooltip.

**Not in this version:** a trigger that is not a button (for example a wrapper around a disabled
button, which gets no pointer events), and `popover="hint"`, which is not in every supported
browser yet. A tooltip whose content is moved out of its popover, menu or select (for example
with `Html.Portal`) stays `popover="manual"`. Showing it does not close the popover, but it is
not nested in it either, so one Escape closes both.

### Menu

A dropdown menu of actions, with optional checkbox and radio items:

```razor
<Menu>
    <MenuTrigger>Options</MenuTrigger>
    <MenuContent SideOffset="@(4.0)">
        <MenuLabel>File</MenuLabel>
        <MenuItem OnSelect="@(e => NewFile())">New</MenuItem>
        <MenuItem Disabled="@true">Open…</MenuItem>
        <MenuSeparator />
        <MenuCheckboxItem @bind-Checked="WordWrap">
            <MenuItemIndicator>✓</MenuItemIndicator> Word wrap
        </MenuCheckboxItem>
        <MenuRadioGroup aria-label="Zoom" @bind-Value="Zoom">
            <MenuRadioItem Value="100"><MenuItemIndicator>●</MenuItemIndicator> 100%</MenuRadioItem>
            <MenuRadioItem Value="200"><MenuItemIndicator>●</MenuItemIndicator> 200%</MenuRadioItem>
        </MenuRadioGroup>
    </MenuContent>
</Menu>
```

`MenuContent` is a `popover="auto"` element with `role="menu"`, labelled by the trigger, and
placed like [`PopoverContent`](#popover) (the same `Side`, `Align`, offsets, flipping,
`data-side`, `data-align` and CSS variables). The trigger has `aria-haspopup="menu"`,
`aria-expanded` and `aria-controls`, and it keeps its own `id` for that label, so select it by a
class.

- **Opening.** A click opens the menu with the menu itself focused. Enter, Space and ArrowDown
  open it on the first item, ArrowUp on the last.
- **Moving.** ArrowDown and ArrowUp move between the items and wrap; Home and End go to the first
  and last. Disabled items are skipped. Moving the pointer over an item focuses it.
- **Typeahead.** Typing moves to the next item whose text starts with the typed characters. The
  text is the item's content when that is only text, else its rendered text without
  `aria-hidden` parts such as a `MenuItemIndicator` or an icon. It is read with
  `element.GetText()` at the first key typed after the menu opens, so it follows text that changes
  between openings. Set `TextValue` when that text does not start with what a person would type.
  An item with no text is skipped.
- **Selecting.** Enter, Space or a click calls `OnSelect`, toggles a checkbox item or selects a
  radio item, and closes the menu. Set `e.KeepOpen = true` in `OnSelect` to leave it open.
- **Closing.** Escape, Tab and a click outside close the menu, and focus returns to the trigger.
- **State.** `Menu.Open`, `MenuCheckboxItem.Checked` and `MenuRadioGroup.Value` can be controlled
  with a signal or left to `DefaultOpen`, `DefaultChecked` and `DefaultValue`. The `On…Change`
  callbacks fire only for the user's changes.

**Styling.** The root and content have `data-state`, the focused item has `data-highlighted`, a
disabled item `aria-disabled` and `data-disabled`, and checkbox and radio items `aria-checked`
and `data-state` (`"checked"` or `"unchecked"`). `MenuItemIndicator` renders its content only
while its item is checked.

**Groups.** `MenuGroup` groups items (`role="group"`). Name it with `aria-label`, or give a
`MenuLabel` an `id` and the group `aria-labelledby`.

**Keys.** The menu handles every key itself while it has focus. So browser shortcuts do not run
inside it, and it should not contain text inputs. On the trigger only ArrowDown and ArrowUp are
cancelled, so they open the menu without scrolling the page, and Tab, Enter and Space work as
usual.

**Not in this version:** submenus and a context menu.

### Select

A button that opens a list of options, for picking one value: the WAI-ARIA
[select-only combobox](https://www.w3.org/WAI/ARIA/apg/patterns/combobox/examples/combobox-select-only/).
Use it instead of a native `<select>` when the options need rich content or your own styling:

```razor
<label id="country-label" for="country">Country</label>
<Select @bind-Value="Country" Name="country" Required="@true">
    <SelectTrigger id="country">
        <SelectValue Placeholder="Pick a country" />
    </SelectTrigger>
    <SelectContent aria-labelledby="country-label" SideOffset="@(4.0)">
        <SelectGroup>
            <SelectLabel>Nordic</SelectLabel>
            <SelectItem Value="se" TextValue="Sweden">🇸🇪 Sweden</SelectItem>
            <SelectItem Value="is" TextValue="Iceland" Disabled="@true">🇮🇸 Iceland</SelectItem>
        </SelectGroup>
        <SelectSeparator />
        <SelectItem Value="us">United States</SelectItem>
    </SelectContent>
</Select>
```

| Part | Renders | Props |
|---|---|---|
| `Select` | a `display:contents` root | `Value` (`Signal<string?>`), `DefaultValue`, `OnValueChange`, `Open`, `DefaultOpen`, `OnOpenChange`, `Disabled`, `Required`, `Name` |
| `SelectTrigger` | `<button role="combobox" aria-haspopup="listbox">` | |
| `SelectValue` | `<span>` with the selected option's text | `Placeholder` |
| `SelectContent` | `role="listbox"` in the top layer | `Side`, `Align`, `SideOffset`, `AlignOffset`, `CollisionPadding`, `AvoidCollisions` |
| `SelectItem` | `role="option"` | `Value`, `TextValue`, `Disabled` |
| `SelectGroup`, `SelectLabel` | `role="group"`, labelled by its label | |
| `SelectSeparator` | an `aria-hidden` divider | |

`OnValueChange` and `OnOpenChange` report what the user does, not changes made by the caller.

- **Placement.** `SelectContent` is placed like [`PopoverContent`](#popover), with the same
  props, `data-side`, `data-align` and CSS variables. By default it is at least as wide as the
  trigger (`min-width: var(--nwui-anchor-width)`) and no taller than the room on its side
  (`max-height: var(--nwui-available-height)`); add `overflow: auto` in CSS. An inline `style`
  overrides these, for example `style="max-height: min(var(--nwui-available-height), 12rem)"`.
- **Focus.** The options get real DOM focus with a roving `tabindex`, like `Tabs`. The browser
  scrolls the focused option into view, and screen readers follow it without
  `aria-activedescendant`. When the list opens, focus goes to the selected option (or the first
  enabled one), and when it closes it goes back to the trigger.
- **Keyboard on the trigger.** Enter, Space, ArrowDown and ArrowUp open the list. Typing picks
  the next option whose text starts with the typed characters, without opening it.
- **Keyboard in the list.** ArrowUp and ArrowDown, Home and End, and PageUp and PageDown (ten
  options) move without wrapping and skip disabled options. Typing moves to a matching option.
  Enter, Space and Tab pick and close; Escape closes without picking. A pointer click picks, and
  a click outside closes. Inside another overlay, such as a dialog, Escape closes only the list.
- **Order.** The keys follow the order the options are shown, also after a keyed `@foreach`
  moves them or an `@if` adds one.
- **Text.** An option whose content is only text (`<SelectItem Value="us">United
  States</SelectItem>`) uses that text for typeahead and `SelectValue`, on the server too. For
  other content, typeahead reads the option's rendered text (`element.GetText()`, without
  `aria-hidden` parts) once per opening of the list, or once per typed search on the closed
  trigger. But `SelectValue` shows the `Value`, because it renders before the DOM can be read. So
  set `TextValue` on options with rich content, like the flags above: the trigger then shows that
  text, not the rich content. An option without content shows its `Value`.
- **Labelling.** Name the trigger with `aria-label`, `aria-labelledby` or a `<label for>` pointing
  at its `id`. The list is labelled by the trigger's generated `id`. If you set your own `id` on
  `SelectTrigger`, give `SelectContent` an `aria-labelledby` too, as above.
- **Forms.** With `Name`, the select renders a visually hidden `<input>` with that name and the
  value, so a native form submit carries it. With `Required`, an empty value blocks the submit, and
  the browser's "select an item" message points at the trigger, which gets the focus. See
  [Forms](forms.md#a-select-primitive).

**Styling.** The trigger has `data-state` (`open` or `closed`), `data-placeholder` while nothing
is selected and `data-disabled`. Each option has `aria-selected`, `data-state` (`checked` or
`unchecked`), `data-highlighted` while it has the focus and `data-disabled`.
`samples/Primitives.Theme` styles all of them.

**Keys.** While the list is open, the default action of every key in it is cancelled, so the
arrow keys and Space do not scroll the page, and typeahead takes any printable key. That is why
Tab picks and returns focus to the trigger instead of moving on, and why browser shortcuts do not
work inside the open list. On the trigger only ArrowDown and ArrowUp are cancelled: they open the
list instead of scrolling the page.

**Not in this version:** multiple selection and a searchable list (use [Combobox](#combobox) or
[MultiCombobox](#multicombobox)).

#### Form reset

With `Name`, a native form reset puts the value back to the one the select started with
(`DefaultValue`, or a bound signal's value when it was built) and reports it through
`OnValueChange`. A `<button type="reset">` clicked by the user just works: the value is restored
before the next interaction.

A scripted reset needs care. The real value is back on the next timer tick after the reset, not
at once, so wait a tick before reading or submitting the form:

```js
form.reset();
await new Promise(r => setTimeout(r));
form.requestSubmit();
```

Until then, script in the same task sees a marker value (U+FDD0): `form.reset(); new FormData(form)`
gets the marker for the field, `form.reset(); form.submit()` submits it, and
`form.reset(); form.requestSubmit()` is blocked by a `pattern` (the browser shows a format
message).

How it works: the hidden input notices its own form's reset with a marker `value` attribute and a
`pattern` that only the marker fails, checked a moment after any `reset` on the page. So a value
cannot contain U+FDD0, the hidden input gets an `invalid` event during the check, and a reset
inside a disabled `<fieldset>` is not noticed (the value is kept).

### Combobox

A text input that opens a list of suggestions: the WAI-ARIA
[editable combobox with list autocomplete](https://www.w3.org/WAI/ARIA/apg/patterns/combobox/examples/combobox-autocomplete-list/).
The caller does the filtering: `Query` is the text in the input, and you render the options that
match it, right away or after fetching them.

```razor
<Combobox Query="@LanguageQuery" @bind-Value="Language" Name="language">
    <ComboboxLabel>Language</ComboboxLabel>
    <ComboboxInput placeholder="Search languages" />
    <ComboboxContent SideOffset="@(4.0)">
        @foreach (var lang in MatchingLanguages.Value) {
            <ComboboxItem @key="lang.Value" Value="@lang.Value" TextValue="@lang.Text" Disabled="@lang.Disabled">@lang.Text</ComboboxItem>
        }
        <ComboboxEmpty>No language matches</ComboboxEmpty>
    </ComboboxContent>
</Combobox>
```

| Part | Renders | Props |
|---|---|---|
| `Combobox` | a `display:contents` root | `Value` (`Signal<string?>`), `DefaultValue`, `OnValueChange`, `Query` (`Signal<string>`), `Open`, `DefaultOpen`, `OnOpenChange`, `Disabled`, `AllowCustomValue`, `Required`, `Name` |
| `ComboboxLabel` | `<label for>` the input; it also labels the list | |
| `ComboboxInput` | `<input role="combobox" aria-autocomplete="list">` | any attribute, such as `placeholder` |
| `ComboboxContent` | `role="listbox"` in the top layer | `Side`, `Align`, `SideOffset`, `AlignOffset`, `CollisionPadding`, `AvoidCollisions` |
| `ComboboxItem` | `role="option"` | `Value`, `TextValue`, `Disabled` |
| `ComboboxEmpty` | a `<div>` shown while there are no options | |
| `ComboboxGroup`, `ComboboxGroupLabel` | `role="group"`, labelled by its label; hidden while none of its options are built | |

`OnValueChange` and `OnOpenChange` report what the user does, not changes made by the caller.

- **Filtering.** Compute the matches from `Query`, for example in a `Computed`. For a
  case-insensitive match, fold ASCII letters yourself (`c is >= 'A' and <= 'Z' ? (char)(c + 32) : c`)
  rather than calling `ToLowerInvariant` or `StringComparison.OrdinalIgnoreCase`: those pull the
  Unicode tables into the Wasm (see [Keeping the Wasm small](deployment.md#keeping-the-wasm-small)).
  For results from a server, debounce with `Html.After` and render the options when they arrive;
  `ComboboxEmpty` can say "Searching…" meanwhile. `samples/Primitives` does both.
- **Key the rows by their value**, as above. The arrow keys follow the order the options are
  shown, and the option highlighted while typing is the first enabled one shown, also when the
  `@foreach` keeps some rows and builds others. Rows that still match a new query are kept.
- **Key results from a server by the result too.** They arrive after the query changed, and can
  hold the same options in a new order. Keyed by value, the rows then only move, and the
  highlight, with the option Enter picks, stays on the one that was first before. Count the
  results and key the rows by `(resultNumber, value)`, as the Framework list in
  `samples/Primitives` does: each result then builds its rows again, in order. Key groups the same
  way.
- **Groups.** Put options in a `ComboboxGroup` with a `ComboboxGroupLabel` to show them under a
  heading. A group is hidden, with its label, while none of its options are built, so a filter can
  leave every group in place and render only the matching options. The arrow keys move from one
  group into the next and skip the labels. A combobox without groups pays nothing for them.
- **Focus.** The focus stays in the input. The highlighted option is the input's
  `aria-activedescendant`, has `data-highlighted` and is scrolled into view when the list opens.
  A press on the list does not take the focus from the input.
- **Keyboard.** Typing opens the list and highlights the first option. ArrowDown and ArrowUp open
  the list on the selected option (ArrowUp on the last one when nothing is selected) and move
  without wrapping, skipping disabled options; Home, End, PageUp and PageDown move while it is
  open. Alt+ArrowDown opens it without a highlight and Alt+ArrowUp closes it. Enter picks the
  highlighted option. Escape closes the list, and a second Escape clears the input and the value.
  Clicking the input opens the list, and clicking an option picks it.
- **Escape in an overlay.** In a dialog, Escape closes the list, then clears the input, and only
  then closes the dialog. In a popover, Escape also closes the popover: the input does not cancel
  Escape for the browser, as it cancels the same keys whether the list is open or closed.
- **Committing.** When the input loses the focus (or on Enter with nothing highlighted), an option
  whose text is exactly the input's text is picked. Otherwise, with `AllowCustomValue` the text
  becomes the value, and without it the input goes back to the selected option's text. An empty
  input clears the value. Picking sets `Query` to the option's text; a `Value` set from outside
  does the same once its option is built.
- **Text.** The text put in the input is the option's `TextValue`, or its `Value` when that is not
  set: a primitive cannot read the text of its content yet
  ([#83](https://github.com/matengo/NetWasm.UI/issues/83)).
- **Labelling.** `ComboboxLabel` names the input and the list. Without it, give `ComboboxInput`
  and `ComboboxContent` an `aria-label`. The ids of the input, list and options are generated, as
  the ARIA references need them.
- **Forms.** With `Name`, a visually hidden `<input>` carries the value (not the text) in a native
  form submit. With `Required`, the input has `aria-required` and an empty value blocks the submit.
- **Form reset.** With `Name`, a native form reset puts the value and the input's text back to
  the ones the combobox started with, as for [Select](#form-reset) (with the same limits). Without
  `Name` there is no hidden input, so a reset empties the text input but leaves the value alone.

**Styling.** The root, the input and the list have `data-state` (`open` or `closed`), and the
input and root have `data-disabled`. Each option has `aria-selected`, `data-state` (`checked` or
`unchecked`), `data-highlighted` and `data-disabled`. The list is placed like
[`SelectContent`](#select), with the same props, data attributes and CSS variables, and defaults to
`min-width: var(--nwui-anchor-width)` and `max-height: var(--nwui-available-height)`.

**Keys.** Only ArrowUp and ArrowDown (also with Alt) have their default actions cancelled in the
input, so they don't move the caret or scroll the page, and typing and editing work as usual. The
keys stay the same whether the list is open or closed, so Home and End also move the caret, Enter
in a `<form>` also submits it, and PageUp and PageDown can scroll the page.

**Not in this version:** a command palette (see [Command](#command)). For multiple selection with
chips, see [MultiCombobox](#multicombobox).

### MultiCombobox

A combobox that picks several values, shown as chips next to the input. It is a component of its
own, not a mode of [Combobox](#combobox), so an app with only single-select comboboxes pays
nothing for values and chips. The caller filters the options by the query, as for `Combobox`, and
renders a chip per value:

```razor
<MultiCombobox Query="@LanguageQuery" @bind-Values="Languages" Name="langs">
    <MultiComboboxLabel>Languages</MultiComboboxLabel>
    <MultiComboboxChips>
        @foreach (var value in Languages.Value) {
            <MultiComboboxChip @key="value" Value="@value">
                @TextOf(value)
                <MultiComboboxChipRemove aria-label="@("Remove " + TextOf(value))">×</MultiComboboxChipRemove>
            </MultiComboboxChip>
        }
        <MultiComboboxInput placeholder="Add a language" />
    </MultiComboboxChips>
    <MultiComboboxContent SideOffset="@(4.0)">
        @foreach (var lang in MatchingLanguages.Value) {
            <MultiComboboxItem @key="lang.Value" Value="@lang.Value" TextValue="@lang.Text">@lang.Text</MultiComboboxItem>
        }
        <MultiComboboxEmpty>No language matches</MultiComboboxEmpty>
    </MultiComboboxContent>
</MultiCombobox>
```

| Part | Renders | Props |
|---|---|---|
| `MultiCombobox` | a `display:contents` root | `Values` (`Signal<IReadOnlyList<string>>`), `DefaultValues`, `OnValuesChange`, `Query` (`Signal<string>`), `Open`, `DefaultOpen`, `OnOpenChange`, `Disabled`, `Required`, `Name` |
| `MultiComboboxLabel` | `<label for>` the input; it also labels the list | |
| `MultiComboboxChips` | a `<div>` around the chips and the input; a click on it focuses the input | |
| `MultiComboboxChip` | a `<div data-value>` for one value | `Value` |
| `MultiComboboxChipRemove` | a `<button type="button">` in a chip that removes its value | |
| `MultiComboboxInput` | `<input role="combobox" aria-autocomplete="list">` | any attribute, such as `placeholder` |
| `MultiComboboxContent` | `role="listbox" aria-multiselectable="true"` in the top layer | `Side`, `Align`, `SideOffset`, `AlignOffset`, `CollisionPadding`, `AvoidCollisions` |
| `MultiComboboxItem` | `role="option"` | `Value`, `TextValue`, `Disabled` |
| `MultiComboboxEmpty` | a `<div>` shown while there are no options | |
| `MultiComboboxGroup`, `MultiComboboxGroupLabel` | `role="group"`, labelled by its label; hidden while none of its options are built | |

It behaves like `Combobox` (filtering, keying the rows, groups, focus, the keys in the
list, labelling), except:

- **Picking toggles.** Enter or a click on an option adds its value, or removes it when it is
  already selected. The list stays open, the input and `Query` are emptied, and the picked option
  stays highlighted. Values are unique and kept in the order they were picked.
- **Removing.** Backspace in an empty input removes the last value. A `MultiComboboxChipRemove`
  removes its chip's value and leaves the focus in the input; it is a plain button, so it is in
  the tab order.
- **Leaving.** Escape closes the list, and a second Escape empties the input (the values stay).
  When the input loses the focus, the list closes and the input is emptied; nothing is committed.
- **Values.** Uncontrolled, it keeps its own values, starting from `DefaultValues`. Controlled, the
  caller passes `Values` (`@bind-Values`) and owns it. That is the usual case, as the caller
  renders the chips from it. `OnValuesChange` reports the values after the user changed them.
- **Forms.** With `Name`, it renders one hidden `<input>` per value, all with that name, so the
  form submits every value (`FormData.getAll(name)`). With `Required`, the input has
  `aria-required` and no value blocks the submit. A native form reset puts back the values it
  started with.

**Styling.** The root, the input and the list have `data-state` (`open` or `closed`). The root,
the input, `MultiComboboxChips` and each chip have `data-disabled`. Each option has
`aria-selected`, `data-state` (`checked` or `unchecked`), `data-highlighted` and `data-disabled`.
The list is placed like [`SelectContent`](#select).

**Not in this version:** moving between the chips with the arrow keys (ArrowLeft at the start of
the input to highlight the last chip). It needs the caret position in the input, which a
component cannot read yet; use Tab to reach a chip's remove button, or Backspace. The same
keyboard limits as `Combobox` apply: Enter in a `<form>` also submits it, as only ArrowUp and
ArrowDown (also with Alt) have their default actions cancelled.

### Command

A command menu in the style of [cmdk](https://cmdk.paco.me/): a search input above a list of
commands that is always shown and filters as you type. Use it inline, or in a modal with
`CommandDialog`.

```razor
<Command Label="Commands">
    <CommandInput placeholder="Type a command or search…" />
    <CommandList>
        <CommandGroup Heading="Suggestions">
            <CommandItem Value="Calendar" OnSelect="@Run">Calendar</CommandItem>
            <CommandItem Value="Search emoji" Keywords="@(["smiley", "emoticon"])" OnSelect="@Run">Search emoji</CommandItem>
            <CommandItem Value="Calculator" Disabled="true">Calculator</CommandItem>
        </CommandGroup>
        <CommandSeparator />
        <CommandGroup Heading="Settings">
            <CommandItem Value="Profile" OnSelect="@Run">Profile <kbd>⌘P</kbd></CommandItem>
        </CommandGroup>
        <CommandEmpty>No results found.</CommandEmpty>
    </CommandList>
</Command>
```

| Part | Renders | Props |
|---|---|---|
| `Command` | a `<div>` root | `Label`, `Search` (`Signal<string>`), `ShouldFilter` (default `true`) |
| `CommandInput` | `<input role="combobox" aria-autocomplete="list" aria-expanded="true">` | any attribute, such as `placeholder` |
| `CommandList` | `role="listbox"` | |
| `CommandItem` | `role="option"` | `Value`, `Keywords`, `Disabled`, `OnSelect` (called with `Value`) |
| `CommandGroup` | a `<div role="presentation">` with the heading (`aria-hidden`) and a `role="group"` it names | `Heading` |
| `CommandSeparator` | `role="separator"` | `AlwaysRender` |
| `CommandEmpty` | a `<div>` shown while no item matches | |
| `CommandDialog` | a `Dialog` whose content is a `Command` | `Open`, `DefaultOpen`, `OnOpenChange`, `Label`, `Search`, `ShouldFilter` |

- **Filtering.** An item is shown when its `Value` or one of its `Keywords` contains the search
  (without leading and trailing spaces), ignoring case in any script (as
  `StringComparison.OrdinalIgnoreCase` does, with no culture). It is a plain contains, without
  fuzzy scoring or sorting. Items that do not match get `hidden`, and so do groups with no item shown and, while there
  is a search, the separators (unless `AlwaysRender`). The filter does not read the item's content
  text ([#83](https://github.com/matengo/NetWasm.UI/issues/83)), so put the words in `Value` or
  `Keywords`.
- **Your own filter.** With `ShouldFilter="false"` nothing is hidden: read `Search` and render the
  matching items yourself, for example from a server. The item highlighted while typing is the
  first enabled one shown, and the arrow keys follow the order the items are shown. Key results
  from a server by the result too, as for [Combobox](#combobox).
- **Focus and keyboard.** The focus stays in the input, and the highlighted item is its
  `aria-activedescendant`. The first enabled item is highlighted until the user moves, and typing
  goes back to it. ArrowDown and ArrowUp move without wrapping, and Home, End, PageUp and PageDown
  also move, skipping disabled and hidden items. Enter or a click runs the item's `OnSelect`.
  Moving the pointer over an item highlights it, and a press on the list does not take the focus
  from the input. Keys with Ctrl, Meta or Alt are left alone.
- **Dialog.** `CommandDialog` labels the dialog, input and list with `Label`, and Escape or a click
  on the backdrop closes it. The shortcut that opens it (Ctrl+K or Cmd+K) is the app's job, for
  example with `OnDocument("keydown", …)`. To close it when a command runs, set `Open` to `false`
  in `OnSelect`.

**Styling.** The highlighted item has `aria-selected="true"` and `data-highlighted`, and a
disabled one `aria-disabled` and `data-disabled`. Hidden parts have the `hidden` attribute; if
your CSS sets `display` on them, add `[hidden] { display: none }`. The ids of the input, list,
items and headings are generated, as the ARIA references need them.

**Keys.** The keys that move in the list or run an item (ArrowUp, ArrowDown, Home, End, PageUp,
PageDown and Enter, without Ctrl, Alt or Meta) have their default actions cancelled in the input,
so they don't move the caret, scroll the page or submit a `<form>`. Typing, editing and other keys
work as usual. The browser also sees the app's Ctrl+K.

**Not in this version:** looping at the ends, fuzzy ranking and a loading state.

## Use the platform first

The rest of this page is about writing your own headless components. Before you write one, check
what the browser already does. Much of what headless libraries in other frameworks reimplement is
built in. Prefer it: it is smaller, accessible by default, and works before the Wasm has started.

| Need | Platform feature | NetWasm.UI |
|---|---|---|
| Modal dialog, focus trap, Escape, focus restore | `<dialog>` + `showModal()` | `element.ShowModal()`, `Close()` |
| Menus, popovers, light dismiss, top layer | the `popover` attribute | `ShowPopover()`, `HidePopover()`, the `toggle` event's `e.NewState` |
| Disclosure, accordion | `<details>`/`<summary>` | the `toggle` event |
| Making the page behind an overlay inactive | `inert` | the `inert` attribute |
| Enter and exit animations of a dialog or popover | `@starting-style`, `transition-behavior: allow-discrete` | CSS only |

Build in C# what the platform does not cover: roving tabindex, typeahead, a focus trap for a
non-modal panel, comboboxes and data tables.

## Find the right API

The NetWasm.UI APIs a headless component is usually built from:

| Need | API | More |
|---|---|---|
| Unique ids for `aria-labelledby`, `aria-controls`, `for` | `UseId(prefix)` | [Building component libraries](components.md#building-component-libraries) |
| Shared state between the parts of a component (`Tabs` and its `Tab`s) | `Provide`/`Use` context | [Context and stores](reactivity.md#context-and-stores) |
| Outside click, Escape, focus leaving | `OnDocument(event, handler, within: panel)` and `e.Inside` | [Building component libraries](components.md#building-component-libraries) |
| Scroll and touch | `ListenerFlags.Capture` / `Passive`, `@onscroll:passive` | [Events](components.md#events) |
| Arrow keys that don't scroll the page, while Tab and typing still work | `ListenerFlags.PreventDefaultKeys` with a key list, `@onkeydown:preventKeys="…"` | [Events](components.md#events) |
| Calling DOM methods | `element.Call(...)`, `ShowModal()`, `Focus()`, `ScrollIntoView()` | [Building component libraries](components.md#building-component-libraries) |
| Code that runs after the DOM is up to date | `OnMount`, or an event handler | [Lifecycle](reactivity.md#lifecycle) |
| Delays (tooltip open delay, hover intent) and ignoring touch | `After(ms, action)` (dispose to cancel), `e.PointerType` | [Timers](reactivity.md#timers) |
| Moving focus into a panel | `element.FocusFirst()`, `FocusLast()` | [Building component libraries](components.md#building-component-libraries) |
| Giving focus back | `ActiveElementId()`, then `Html.Focus(id)` on close; in Safari a clicked button is not focused, so also remember the trigger and `Focus()` it | [Keep focus in a panel](#keep-focus-in-a-panel) |
| Reading layout | `GetRect()`, `Viewport()`, `OnResize(element, …)` | [Building component libraries](components.md#building-component-libraries) |
| Keyboard order of parts that moved | `DocumentOrder(nodeIds, order)` in the key handler | [Building component libraries](components.md#building-component-libraries) |
| Escaping `overflow: hidden` | `Portal(target, …)` | [Building component libraries](components.md#building-component-libraries) |
| Content that animates out | `When(…).AnimateExit()`, `@if (…) animate-exit` | [Exit animations](components.md#exit-animations) |
| Events from a component to its parent | `@on…` handlers on the component tag, or `EventChannel<T>` for app-wide events | [Events on components](templates.md#events-on-components), [Events](reactivity.md#events) |
| Generic lists (`ItemSelect<TItem>`) | `@typeparam`, `Slot<T>` | [Generic components](templates.md#generic-components-and-slots-with-parameters) |
| CSS, fonts, JavaScript | `NwUiAsset` | [Libraries](libraries.md#stylesheets-scripts-and-fonts) |
| Positioning (anchors, flipping) | CSS anchor positioning, or a JS library such as Floating UI through `NwUiAsset` + `[JSImport]` + `BrowserDom.GetHandle` | [JavaScript interop](js-interop.md) |

## API conventions

Callers learn a library from one component and expect the rest to work the same. `NwUi.Primitives`
follows these conventions. A library that keeps them lets an app swap one design system for
another without rewriting its markup.

### State: controlled, uncontrolled and a change callback

Every piece of state a caller might want to own gets three props:

| Prop | Type | Meaning |
|---|---|---|
| `Open`, `Value`, `Checked` | `Signal<T>?` | Controlled: the caller owns the state, and `@bind-Open` binds a field to it. |
| `DefaultOpen`, `DefaultValue` | `T` | Uncontrolled: the component keeps its own signal, starting here. |
| `OnOpenChange`, `OnValueChange` | `Action<T>?` | Called when the *user* changes the state, in both modes. |

One line covers both modes:

```csharp
var open = Open ?? new Signal<bool>(DefaultOpen);
```

Call the change callback only for user actions, not when the caller writes the signal. Then a
caller that reacts by writing the signal does not loop.

### Attributes go on the root

Splat `Attributes` on the element a caller would think of as the component (the `Disclosure`'s
wrapper, the `Tab`'s button), after the component's own attributes. Then `class`, `id`, `data-*`,
`aria-*` and `@on…` handlers from the tag land there. `class` and `style` are joined; for any
other attribute, the caller's value wins.

If a part has a second element worth styling (the trigger, the panel), make it a separate
component, as `Tab` and `TabPanel` are, or publish its state through `data-state` so CSS can reach
it from the root.

### Other props

- `Disabled` is a `Prop<bool>`, so it can be a constant or bound to a signal. It sets both
  `disabled` (where the element supports it) and `data-disabled`.
- Content goes in `Slot`s: `ChildContent` for the main content, named slots (`Trigger`, `Title`)
  for the rest. Use `Slot<T>` when the content depends on an item (`ItemSelect<TItem>`).
- Props that callers pass rarely, such as `Vertical`, are plain values; read them once in `Build`.
- `Dir` is a `Prop<string?>` (`"ltr"` or `"rtl"`) on the root of a widget with horizontal arrow
  keys. Render it as `dir` on the root and pass `rtl` to `RovingFocus.Move`, so ArrowLeft moves to
  the next item when the text runs right to left. It is a `Prop` so an app can switch direction
  at run time; null renders no `dir`.
- Name events `On<Something>` and give them the value, not the DOM event:
  `Action<string> OnValueChange`, not `Action<DomEvent>`.
- Keep the state type, the context and helpers `internal`. Callers talk to the components only.

State for CSS is published as attributes; see [Publish state for styling](#publish-state-for-styling).

## Build a compound component

A compound component is a widget with several parts that the caller arranges, such as tabs, an
accordion or a menu with its items. It is a set of components that share state through a
[context](reactivity.md#context-and-stores). `src/NetWasm.UI.Primitives/Tabs.cs` has four: `Tabs`
(the root), `TabList`, `Tab` and `TabPanel`. The caller writes the markup between them:

```html
<Tabs DefaultValue="b" class="tabs">
    <TabList aria-label="Fruit">
        <Tab Value="a">Apples</Tab>
        <Tab Value="b">Bananas</Tab>
    </TabList>
    <TabPanel Value="a">Crisp and sweet.</TabPanel>
    <TabPanel Value="b">Long and yellow.</TabPanel>
</Tabs>
```

The root creates the shared state and provides it; the parts use it:

```csharp
internal sealed class TabsState
{
    public static readonly Context<TabsState> Context = new("NetWasm.UI.Primitives.Tabs");
    // the selected value, the registered tabs, ids from UseId…
}

// Tabs.Build
var dir = Dir;
var state = new TabsState(UseId("tabs"), Value ?? new Signal<string>(DefaultValue), Vertical,
    () => dir.Value == "rtl", OnValueChange);
Provide(TabsState.Context, state);
// …and Attr("dir", () => dir.Value) on the root

// Tab.Build
var state = Use(TabsState.Context);
var value = Value;
var disabled = Disabled;
bool Selected() => state.Selected.Value == value;
Element button = null!;
button = Button(
    Id(state.TabId(value)),
    Attr("role", "tab"),
    Attr("aria-controls", state.PanelId(value)),
    Attr("aria-selected", () => Selected() ? "true" : "false"),
    Attr("tabindex", () => state.IsTabStop(value) ? "0" : "-1"),     // roving tabindex
    Attr("data-state", () => Selected() ? "active" : "inactive"),
    Attr("disabled", () => disabled.Value ? "" : null),
    Attr("data-disabled", () => disabled.Value ? "" : null),
    Splat(Attributes),
    OnClick(() => { if (!disabled.Value) state.Select(value); }),
    OnKeyDown(e =>
    {
        if (e.Ctrl || e.Alt || e.Meta) { return; }     // Alt+ArrowLeft is the browser's Back
        var to = RovingFocus.Move(e.Key, state.IndexOf(value), state.Count, state.Vertical,
            state.Rtl, state.IsDisabled);
        if (to >= 0) { state.Select(state.ValueAt(to)); state.ElementAt(to).Focus(); }
    }),
    ChildContent is null ? Spread() : ChildContent);
state.Register(value, button, disabled);
OnCleanup(() => state.Unregister(value));
```

- **The tab stop is the selected tab**, or the first enabled tab while the selected one is
  disabled, so Tab can always reach the list. That first tab is taken in the order the parts are
  kept (see below): after a keyed `@foreach` moves the tabs while the selected one is disabled, it
  can be a tab other than the first one shown, until a key without Ctrl, Alt or Meta is pressed on a
  tab (which puts them in document order) or an enabled tab is selected. `NwUi.Primitives`' `Tabs`
  works this way.
- **Ids come from the root.** One `UseId` in the root gives every part a stable prefix, and the
  parts derive `aria-controls` and `aria-labelledby` from the root's id and their `Value`. So
  `Value` ends up in element ids and must be id-safe.
- **Parts register themselves** in build order, which is document order for static markup.
  `OnCleanup` unregisters a part that an `@if` or `@foreach` removes.
- **Keyboard order follows the DOM.** A keyed `@foreach` that moves parts, or an `@if` that adds
  one between others, leaves the build order behind. So before the arrow keys move, the key
  handler puts the parts in document order with one call to `Html.DocumentOrder(nodeIds, order)`:
  it fills `order` with the indices of the node ids in the order they are in the DOM. Call it from
  event handlers, not while building or in a `Computed`. On a host that cannot tell (the server),
  it keeps the order given.
- **The context is internal.** A context is matched by the object, not the name, so two libraries'
  tabs nested in each other never see each other's state. Put the library in the name anyway: it
  is what the error message shows.
- **A part outside its root throws** when it calls `Use`: `No value provided for context
  'NetWasm.UI.Primitives.Tabs'`. Say which root a part needs in its doc comment.

## Keep focus in a panel

`FocusScope` (`src/NetWasm.UI.Primitives/FocusScope.cs`) moves focus into a non-modal panel when
it mounts and gives it back when the panel goes away. With `Trap`, it also keeps Tab inside:

```razor
<button type="button" @ref="opener" @onclick="() => open.Value = true">Open panel</button>
@if (open.Value)
{
    <FocusScope Trap="@true" ReturnFocus="@(() => opener)">…</FocusScope>
}
```

| Prop | Default | Meaning |
|---|---|---|
| `AutoFocus` | `true` | Focus the first tabbable element (or the scope itself) on mount. |
| `RestoreFocus` | `true` | Give focus back when the scope goes away. |
| `ReturnFocus` | | The element to give focus back to, typically the button that opened the scope. |
| `Trap` | `false` | Keep Tab and Shift+Tab inside, wrapping around at the ends. |

**Why `ReturnFocus`.** Safari (WebKit) does not focus a button when it is clicked, so a scope
opened by a click finds `body` focused and has nothing to give focus back to. Pass the element
that opened it as `ReturnFocus`. It wins over the element focused before, and when it returns null
that element is used again. `Dialog`, `Popover`, `Menu` and `Select` give focus back to their
trigger the same way.

**Leaving focus alone.** With `RestoreFocus="@false"` the scope leaves the focus where it is when
it goes away. `AnchoredPanel` has the same property.

**How it works.** It needs no JavaScript:

```csharp
var previous = 0;
OnMount(() =>
{
    previous = ActiveElementId();   // who had focus before
    content.FocusFirst();           // move it into the panel
});
OnCleanup(() =>                     // give it back when the panel goes away
{
    if (ReturnFocus?.Invoke() is { } target) target.Focus();
    else Html.Focus(previous);
});

// Two invisible sentinels around the content send Tab round to the other end,
// and a focusin outside the panel pulls focus back in.
var root = Div(Style("display:contents"),
    Sentinel(() => content.FocusLast()), content, Sentinel(() => content.FocusFirst()));
OnDocument("focusin", e => { if (!e.Inside) content.FocusFirst(); }, within: root);
```

For a modal dialog, prefer `<dialog>` and `showModal()`, which do all of this natively.

## Move focus with the arrow keys

`RovingFocus.Move` returns the index of the item an arrow key should move to. Tabs, menus,
toolbars, listboxes and accordions share it. `Tab.Build` above uses it to move the selection and
call `Focus()`:

```csharp
var to = RovingFocus.Move(e.Key, from, count, vertical, rtl, isDisabled, loop);
if (to >= 0) { /* focus item `to` */ }
```

- It skips items for which `isDisabled(index)` is true. Home and End go to the first and last
  enabled item.
- It swaps ArrowLeft and ArrowRight when `rtl` is true and the group is horizontal.
- With `loop: false`, it stops at the ends instead of wrapping, as an accordion or a listbox may.
- It returns -1 when the key does not navigate or no enabled item is left, so the caller leaves
  the event alone.
- It sees the key without its modifiers, so return first when Ctrl, Alt or Meta is held:
  Alt+ArrowLeft (Cmd+ArrowLeft on a Mac) goes back in the browser's history.
- Tabs and the accordion give their keydown listeners `ListenerFlags.PreventDefaultKeys` with the
  keys `Move` navigates with (the group's two arrow keys, Home and End), so those keys don't also
  scroll the page.
- With `from` = -1 (nothing focused yet, as in a menu that just opened), the next key goes to the
  first enabled item and the previous key to the last.

## Jump to an item by typing

`Typeahead` moves to an item by its first letters, for menus, listboxes, selects and comboboxes.
Keep one per group and give it the keys that `RovingFocus` does not handle:

```csharp
var typeahead = new Typeahead();
OnKeyDown(e =>
{
    if (e.Ctrl || e.Alt || e.Meta) { return; }
    var to = RovingFocus.Move(e.Key, current, count, vertical: true, isDisabled: IsDisabled);
    if (to < 0)
    {
        to = typeahead.Next(e.Key, current, count, i => items[i].Text, IsDisabled);
    }
    if (to >= 0) { /* focus item `to` */ }
});
```

- It collects typed characters and finds the next enabled item whose text starts with them,
  ignoring case in any script (as `StringComparison.OrdinalIgnoreCase` does, with no culture) and
  leading white space.
- Typing one letter again (`b`, `b`, `b`) cycles through the items that start with it.
- The text starts over when `Timeout` (500 ms) has passed since the last key. The time comes from
  `Stopwatch`, or pass your own as the last argument (tests do).
- `Search` is not empty while the user is typing, so a menu can treat Space as part of the text
  then and as "select" otherwise.
- Call `Reset()` when the popup closes.

## Publish state for styling

Publish state as attributes, not classes, so every design system can select on the same names:

```html
<button aria-expanded="true" data-state="open">…</button>
<div role="menu" data-state="open" data-side="bottom">…</div>
```

A design system then styles `[data-state=open]` and `[aria-selected=true]`. Content with
`AnimateExit` gets `data-state="closed"` while it animates out.

Use the same names across components:

- `data-state` is `open`/`closed` for things that expand and `active`/`inactive` for things that
  are selected;
- `data-disabled` is present or absent;
- `data-orientation` is `horizontal` or `vertical`.

Put the attribute on every part a design system may style (the `Disclosure` puts `data-state` on
its root, trigger and panel), so CSS does not need to reach across the tree.

## Build common widgets

The [WAI-ARIA Authoring Practices](https://www.w3.org/WAI/ARIA/apg/patterns/) describe the roles,
states and keys of each widget. Follow them, and test with a screen reader.

### Disclosure and accordion

A disclosure is a `button` with `aria-expanded` and `aria-controls`, and a panel that is `hidden`
while closed (`src/NetWasm.UI.Primitives/Disclosure.cs`; the
[tutorial](component-library-tutorial.md#2-write-a-headless-component) walks through it). An
accordion is a list of disclosures whose root keeps the open value, as `Tabs` does; see
[Accordion](#accordion).

### Modal dialog

Build on `<dialog>` and `showModal()`. The browser traps focus, closes on Escape, makes the rest
of the page inert and gives focus back on close. `Dialog` from `NwUi.Primitives` does this; see
[Dialog and AlertDialog](#dialog-and-alertdialog).

### Popover, menu and listbox

Start from [`Popover`](#popover), or [`Menu`](#menu) for a menu. To build one yourself, show the
panel in one of two ways:

- **With the `popover` attribute.** The browser puts the panel in the top layer and closes it on
  Escape and an outside click, and a button with `popovertarget` opens it without any C#. Listen
  to the panel's `beforetoggle` or `toggle` event (`e.NewState` is `"open"` or `"closed"`) to keep
  a signal in sync and to call `FocusFirst()` when it opens.
- **Yourself,** through `Portal("body", panel)` so `overflow: hidden` cannot clip it. Then close
  it yourself: in an effect that runs while it is open, use
  `OnDocument("pointerdown", …, within: panel)` with `e.Inside` for outside clicks, and
  `OnDocument("keydown", …)` for Escape, which also gives focus back to the trigger. The listeners
  are removed when the effect runs again or the component goes away.

The items of a menu or listbox use roving focus like `Tab`: one item has `tabindex="0"`, the
others `-1`. [`RovingFocus.Move`](#move-focus-with-the-arrow-keys) picks the next one, skipping
disabled items, and [`Typeahead`](#jump-to-an-item-by-typing) moves to an item by its first
letters. A menu item has `role="menuitem"`, and the trigger has `aria-haspopup="menu"` and
`aria-expanded`.

To place the panel yourself, read `trigger.GetRect()` and the panel's size when it opens, and
again on `scroll` and `resize`, as `Popover` does.

### Non-modal panel that keeps focus

Use `FocusScope`; see [Keep focus in a panel](#keep-focus-in-a-panel).

## Accessibility checklist

Before a component ships:

- [ ] It has the role, states and properties of its [APG pattern](https://www.w3.org/WAI/ARIA/apg/patterns/),
      and every state that changes (`aria-expanded`, `aria-selected`, `aria-checked`) is bound to
      the signal, not set once.
- [ ] It works with the keyboard alone: Tab reaches it once, the pattern's keys work, and Escape
      closes anything that floats.
- [ ] Focus moves where the pattern says when something opens, and goes back to the trigger when
      it closes.
- [ ] Every `aria-labelledby`, `aria-controls` and `for` points at an id from `UseId`, so two
      instances on one page do not clash.
- [ ] Buttons are `<button type="button">`, links are `<a href>`; no clickable `div`s.
- [ ] Hidden content is `hidden` (or removed), not only moved off screen, so a screen reader skips it.
- [ ] It does not depend on colour or animation to show state; `data-state` and ARIA carry it.
- [ ] A caller can add a label: `aria-label` and `aria-labelledby` from the tag reach the element
      that needs them.

## Pitfalls

- **`Provide` only works while building.** `Use` also works in effects, event handlers and
  `OnMount`, which look from the scope they were created in, but not after an `await`. Calling
  `Use` once in `Build` and keeping the result in a local is still the simplest.
- **DOM calls need the DOM.** `ShowModal()`, `Focus()` and `GetRect()` act on the element in the
  page, which exists after the first flush. Call them from `OnMount`, an effect that waits for it,
  or an event handler, never directly in `Build`.
- **`preventDefault` is a flag, not a call.** `ListenerFlags.PreventDefault` (and
  `@onkeydown:preventDefault`) applies to every event the listener gets: the flags are applied
  before the handler runs, and a handler has no `preventDefault` call. A keydown listener with it
  also blocks Tab and typing. For arrow-key handlers, use `ListenerFlags.PreventDefaultKeys` with
  the keys the handler handles:
  `On("keydown", OnKey, ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown Home End")` (or
  `@onkeydown:preventKeys="ArrowUp ArrowDown Home End"`). The list is fixed when the listener is
  added, so list the keys the handler acts on in every state.
- **Read props once.** `Build` runs once per instance. Copy a plain prop such as `Value` into a
  local before a lambda uses it, and make a prop a `Signal<T>` or `Prop<T>` if it must change later.
- **Ids from values.** A part that puts its `Value` in an element id (like `Tab`) needs an id-safe
  value; say so in the doc comment, or map values to indexes.
- **Wasm size.** A library is compiled into every app that uses it. Avoid APIs that pull in large
  tables, such as `ToLowerInvariant`, `char.IsLetter` and `StringComparison.OrdinalIgnoreCase`;
  see [Keeping the Wasm small](deployment.md#keeping-the-wasm-small).

## Test the components

Test behaviour with [`NwUi.Testing`](testing.md): render a component, click it or fire
`KeyDown("ArrowDown")`, and check `aria-selected`, `data-state` and `Focused`. For each component,
cover:

- the uncontrolled mode (`DefaultOpen`) and the controlled one (a signal the test writes and reads),
- that the change callback fires for user actions only,
- the keyboard: every key of the pattern, and wrapping at both ends,
- that `class`, `id` and an `@on…` handler from the tag land on the root.

`tests/NetWasm.UI.Tests/KitTests.cs` does this for the primitives' `Disclosure`, `Accordion`,
`Tabs`, `Dialog`, `AlertDialog` and the theme's `Expander`, and `dotnet new netwasm-ui-lib`
creates a test project with the same setup. Test CSS, layout, focus trapping by the browser and
animations in a browser, as `tests/NetWasm.UI.E2E` does with Playwright.
