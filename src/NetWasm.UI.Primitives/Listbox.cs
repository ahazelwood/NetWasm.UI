using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Primitives;

/// <summary>An option of a <see cref="Listbox"/>.</summary>
internal sealed class ListboxItem
{
    private readonly Prop<bool> disabled;

    // readsText: typeahead reads the option's rendered text (Element.GetText) instead of Text, for content that is not
    // only text and no TextValue.
    public ListboxItem(string value, string? textValue, Prop<bool> disabled, string? id = null, bool readsText = false)
    {
        Value = value;
        Text = textValue ?? value;
        Id = id;
        ReadsText = readsText;
        this.disabled = disabled;
    }

    public string Value { get; }

    /// <summary>The text for typeahead and for showing the selection: the TextValue, or the value.</summary>
    public string Text { get; }

    public bool ReadsText { get; }


    /// <summary>The option's element id, for <c>aria-activedescendant</c>. Null when the option is not referenced.</summary>
    public string? Id { get; }

    public bool IsDisabled => disabled.Value;

    public Element Element { get; set; } = null!;

    /// <summary>Whether it is the active option, as <see cref="Listbox.MarkActive"/> last said.</summary>
    public Signal<bool> IsActive { get; } = new(false);

    /// <summary>
    /// The rendered text typeahead read, kept on the option so it follows the option when the list is sorted again.
    /// Null until read, and again after <see cref="Listbox.ForgetTexts"/>.
    /// </summary>
    public string? RenderedText { get; set; }
}

/// <summary>
/// The options of a listbox, in the order they were built until <see cref="SortByDom"/> puts them in the order they are
/// shown: registration, the highlighted option, keyboard navigation
/// and typeahead. Shared by Select (real focus on the options, with a roving tabindex) and Combobox (focus stays in
/// the input, which points at the highlighted option with <c>aria-activedescendant</c>).
/// </summary>
internal sealed class Listbox
{
    private const int PageSize = 10;

    private readonly List<ListboxItem> items = new();
    private readonly bool focusOptions;

    // Bumped when an option registers or leaves, so what was derived before all options were built is derived again.
    private readonly Signal<int> registrations = new(0);

    // Whether registrations was read since it was last bumped. If not, all that read it before are still waiting to run
    // again, and telling them once more changes nothing: a list of thousands that closes would tell what is left of it
    // once per option.
    private bool registrationsRead;

    // The option whose IsActive is set.
    private ListboxItem? marked;

    // Numbers the sorts SortAfterUpdate asked for: of several in one update, only the last one runs.
    private int sortRequests;

    /// <param name="focusOptions">Moving to an option focuses it (Select). Off, the caller keeps the focus
    /// (Combobox).</param>
    public Listbox(bool focusOptions = true)
    {
        this.focusOptions = focusOptions;
        IsDisabled = index => items[index].IsDisabled;
        // A key that matches nothing in a long list of rich options reads each option once, not once per key.
        KeptTextAt = index => items[index].ReadsText ? (items[index].RenderedText ??= items[index].Element.GetText()) : items[index].Text;
    }

    /// <summary>The option the user moved to, or null to fall back to the selected one (see <see cref="Active"/>).</summary>
    public Signal<ListboxItem?> Highlighted { get; } = new(null);

    public Typeahead Typeahead { get; } = new();

    public Func<int, bool> IsDisabled { get; }

    /// <summary>
    /// An option's typeahead text: its <see cref="ListboxItem.Text"/>, or its rendered text when it reads it, read once
    /// and kept on the option until <see cref="ForgetTexts"/>.
    /// </summary>
    public Func<int, string?> KeptTextAt { get; }

    /// <summary>Drops the rendered texts <see cref="KeptTextAt"/> read: when the list opens or closes, and when a typed
    /// search on the closed trigger starts over.</summary>
    public void ForgetTexts()
    {
        foreach (var item in items)
        {
            item.RenderedText = null;
        }
    }

    public int Count => items.Count;

    public ListboxItem this[int index] => items[index];

    /// <summary>The number of options, tracked: it is read again when options come and go.</summary>
    public int TrackedCount()
    {
        TrackRegistrations();
        return items.Count;
    }

    public void Register(ListboxItem item)
    {
        items.Add(item);
        RegistrationsChanged();
    }

    /// <summary>
    /// Puts the options in the order they are shown, for the keys: they register in build order, which a keyed list
    /// that moves them, or a conditional that adds one, leaves behind. Call it before taking an index.
    /// </summary>
    public void SortByDom()
    {
        if (DomOrder.Sort(items, item => item.Element.Id))
        {
            RegistrationsChanged();
        }
    }

    private void TrackRegistrations()
    {
        registrationsRead = true;
        _ = registrations.Value;
    }

    private void RegistrationsChanged()
    {
        if (registrationsRead)
        {
            registrationsRead = false;
            registrations.Value = registrations.Peek() + 1;
        }
    }

    /// <summary>
    /// For an effect of a list that highlights its first option: <see cref="SortByDom"/> once the update has reached the
    /// page, and again each time options come or go. A keyed list keeps the rows that still match and builds the others
    /// after them, so only the page knows which one is first. A list that only moves its rows is not noticed.
    /// </summary>
    public void SortAfterUpdate()
    {
        TrackRegistrations();
        var request = ++sortRequests;
        Scheduler.AfterFlush(() =>
        {
            if (request == sortRequests)
            {
                SortByDom();
            }
        });
    }

    public void Unregister(ListboxItem item)
    {
        DomOrder.Remove(items, item);
        if (Highlighted.Peek() == item)
        {
            Highlighted.Value = null;
        }

        RegistrationsChanged();
    }

    /// <summary>The option with <paramref name="value"/>, or null. Tracked: it is found again when options come and go.</summary>
    public ListboxItem? Find(string? value)
    {
        TrackRegistrations();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        foreach (var item in items)
        {
            if (item.Value == value)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>The first enabled option whose text is exactly <paramref name="text"/>, or null. Not tracked.</summary>
    public ListboxItem? FindByText(string text)
    {
        foreach (var item in items)
        {
            if (item.Text == text && !item.IsDisabled)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// The option that has the focus (or gets it when the list opens): the highlighted one, else the enabled option
    /// with <paramref name="selected"/>, else the first enabled option.
    /// </summary>
    public ListboxItem? Active(string? selected)
    {
        if (Highlighted.Value is { } highlighted)
        {
            return highlighted;
        }

        if (Find(selected) is { IsDisabled: false } item)
        {
            return item;
        }

        foreach (var candidate in items)
        {
            if (!candidate.IsDisabled)
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// For an effect that finds the active option: sets <see cref="ListboxItem.IsActive"/> of <paramref name="item"/>
    /// only. The options read that instead of asking for the active one themselves: each would look through the list,
    /// and be told about every option that registers after it.
    /// </summary>
    public void MarkActive(ListboxItem? item)
    {
        if (item == marked)
        {
            return;
        }

        if (marked is not null)
        {
            marked.IsActive.Value = false;
        }

        marked = item;
        if (item is not null)
        {
            item.IsActive.Value = true;
        }
    }

    public int IndexOf(ListboxItem? item) => item is null ? -1 : items.IndexOf(item);

    /// <summary>The index to move to for ArrowUp, ArrowDown, Home, End, PageUp or PageDown, or -1.</summary>
    public int Navigate(string? key, int from) => key switch
    {
        "PageDown" => Page(from, 1),
        "PageUp" => Page(from, -1),
        _ => RovingFocus.Move(key, from, Count, vertical: true, rtl: false, IsDisabled, loop: false),
    };

    /// <summary>
    /// Highlights the option at <paramref name="index"/> and scrolls it into view; with focusOptions, focuses it too.
    /// </summary>
    public void MoveTo(int index)
    {
        var item = items[index];
        Highlighted.Value = item;
        if (focusOptions)
        {
            item.Element.Focus();
        }

        item.Element.ScrollIntoView("nearest");
    }

    // PageSize options on (clamped to the ends), or the nearest enabled option back towards from; -1 when there is none.
    private int Page(int from, int step)
    {
        if (from < 0 || from >= Count)
        {
            from = step > 0 ? -1 : Count;
        }

        var target = Math.Max(0, Math.Min(Count - 1, from + (step * PageSize)));
        for (var i = target; step > 0 ? i > from : i < from; i -= step)
        {
            if (!IsDisabled(i))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// The visually hidden <c>&lt;input&gt;</c> that carries the value of a Select or Combobox in a native form submit.
/// </summary>
/// <remarks>
/// It also notices when its form is reset (issue #90). A reset sets every control's value to its <c>value</c>
/// attribute without firing an event on the controls, and the form's <c>reset</c> event fires before it does so, at
/// the form, which this input cannot tell from any other form. So the attribute holds a marker no real value contains,
/// and a <c>pattern</c> that only the marker fails: a tick after any reset on the page, <c>checkValidity()</c> fires
/// <c>invalid</c> on this input only if its own form was reset, and then the control's reset callback runs.
/// </remarks>
internal static class HiddenFormInput
{
    // U+FDD0, a noncharacter: no real value has it. The pattern is the ASCII escape, compiled with the v flag.
    private const string ResetMarker = "\uFDD0";
    private const string ResetPattern = "[^\\uFDD0]*";

    // Not type="hidden": hidden inputs are barred from constraint validation, so Required would not stop a submit.
    // Not readonly either, for the same reason. It sits right after the control (absolute, at its static position),
    // so the browser's "fill in this field" bubble points there, and the focus that bubble gives it goes on to the control.
    // That happens a tick later: Firefox listens for the input's blur only after focusing it, and a bubble that misses
    // the blur stays up (over the page, swallowing clicks) until the page is left.
    //
    // rewrite is read by the value bindings (this input's, and the Combobox's text input, which a reset empties too):
    // bumping it writes the values again. reset puts the control's initial value back.
    //
    // Without a name (MultiCombobox, whose values go in inputs of their own) it is not submitted, and only notices a
    // reset and takes part in validation.
    public static Element Render(
        string? name, bool required, Func<bool> disabled, Func<string?> value, Func<Element?> focusTarget,
        Signal<int> rewrite, Action reset)
    {
        // True from a check until the invalid event it may fire has been delivered (after the batch is applied).
        var checking = false;
        var input = Input(
            name is null ? Spread() : (Content)Attr("name", name),
            Attr("value", ResetMarker),
            Attr("pattern", ResetPattern),
            Attr("aria-hidden", "true"),
            Attr("tabindex", "-1"),
            required ? (Content)Attr("required", "") : Spread(),
            Attr("disabled", () => disabled() ? "" : null),
            Style("position:absolute;width:1px;height:1px;margin:0;padding:0;border:0;opacity:0;pointer-events:none"),
            Value(() =>
            {
                _ = rewrite.Value;
                return value() ?? "";
            }),
            On("focusin", () => After(0, () => focusTarget()?.Focus())),
            On("invalid", () =>
            {
                // An invalid from a real submit (an empty required value) is not a reset.
                if (checking)
                {
                    checking = false;
                    reset();
                }
            }));

        // Capture: the form's own reset listener cannot stop it from reaching here.
        _ = OnDocument("reset", _ => After(0, Check), ListenerFlags.Capture);
        return input;

        void Check()
        {
            // Required and disabled would hide the marker (an empty value fails required as well; a disabled input is
            // not validated), so they are off for the check. The calls run in order when this batch is applied.
            checking = true;
            var off = disabled();
            if (off)
            {
                input.Call("removeAttribute", "disabled");
            }

            if (required)
            {
                input.Call("removeAttribute", "required");
            }

            input.Call("checkValidity");
            if (required)
            {
                input.Call("setAttribute", "required", "");
            }

            if (off)
            {
                input.Call("setAttribute", "disabled", "");
            }

            // Whatever the outcome, the inputs show the current value again: a reset that could not be noticed (in a
            // disabled fieldset) keeps the value it had, in step with the control, rather than the marker.
            rewrite.Value = rewrite.Peek() + 1;
            After(0, () => checking = false);
        }
    }
}
