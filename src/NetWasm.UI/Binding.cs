using System;
using System.Collections.Generic;
using System.Globalization;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI;

/// <summary>
/// Two-way binders that take a <see cref="Model{T}"/>, for any control and any writable value. In C#, bring them in
/// with <c>using static NetWasm.UI.Binding;</c> next to <see cref="Html"/>. The <c>Signal&lt;string&gt;</c>,
/// <c>Signal&lt;bool&gt;</c>, <c>Field&lt;string&gt;</c> and <c>Field&lt;bool&gt;</c> overloads of <c>Html.Bind</c>
/// stay where they are and are chosen first for those arguments.
/// </summary>
public static class Binding
{
    /// <summary>
    /// Two-way binds a text input or <c>&lt;textarea&gt;</c> to a model. While the element has focus, a value the
    /// model's modifiers derived from what the user typed isn't written back, so <c>Trim</c> doesn't eat a space
    /// between words; when the value is committed (<c>change</c>), the element shows the model's value.
    /// </summary>
    public static Content[] Bind(Model<string> model, BindOptions? options = null) =>
        TextBinding(model, static v => v ?? string.Empty, static (string text, out string value) =>
        {
            value = text;
            return true;
        }, options);

    /// <summary>Two-way binds a checkbox to a bool model.</summary>
    public static Content[] Bind(Model<bool> model, BindOptions? options = null)
    {
        var after = options?.Callback();
        var field = model.Field;
        return WithField(model.Field,
            Type("checkbox"),
            Checked(() => model.Value),
            OnChange(e => Write(() =>
            {
                model.Value = e.Checked;
                field?.MarkTouched();
            }, after)));
    }

    /// <summary>
    /// Two-way binds a number or range input to an <c>int</c> model, in the invariant culture. Text that doesn't parse
    /// (empty, or half-typed such as <c>"-"</c>) leaves the model as it is and is replaced by the model's value on commit.
    /// </summary>
    public static Content[] Bind(Model<int> model, BindOptions? options = null) =>
        TextBinding(model, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            options);

    /// <inheritdoc cref="Bind(Model{int}, BindOptions?)"/>
    public static Content[] Bind(Model<long> model, BindOptions? options = null) =>
        TextBinding(model, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out long value) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            options);

    /// <inheritdoc cref="Bind(Model{int}, BindOptions?)"/>
    public static Content[] Bind(Model<double> model, BindOptions? options = null) =>
        TextBinding(model, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            options);

    /// <inheritdoc cref="Bind(Model{int}, BindOptions?)"/>
    public static Content[] Bind(Model<decimal> model, BindOptions? options = null) =>
        TextBinding(model, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out decimal value) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="datetime-local"&gt;</c> to a <see cref="DateTime"/> model, in the
    /// <c>yyyy-MM-ddTHH:mm</c> form the input uses (with seconds when they aren't zero). The kind is
    /// <see cref="DateTimeKind.Unspecified"/>, as the input has no time zone.
    /// </summary>
    public static Content[] Bind(Model<DateTime> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatDateTime(v), ValueText.TryParseDateTime, options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="date"&gt;</c> to the date of a <see cref="DateTime"/> model, as
    /// <c>yyyy-MM-dd</c>. A date the user picks is written at midnight, with <see cref="DateTimeKind.Unspecified"/>.
    /// </summary>
    public static Content[] BindDate(Model<DateTime> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatDate(v), ValueText.TryParseDate, options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="month"&gt;</c> to a <see cref="DateTime"/> model, as <c>yyyy-MM</c>. A month the
    /// user picks is written as its first day at midnight.
    /// </summary>
    public static Content[] BindMonth(Model<DateTime> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatMonth(v), ValueText.TryParseMonth, options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="week"&gt;</c> to a <see cref="DateTime"/> model, as the ISO 8601 week
    /// <c>yyyy-Www</c> holding the date. A week the user picks is written as its Monday at midnight.
    /// </summary>
    public static Content[] BindWeek(Model<DateTime> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatWeek(v), ValueText.TryParseWeek, options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="time"&gt;</c> to a <see cref="TimeSpan"/> model holding a time of day, as
    /// <c>HH:mm</c> (with seconds when they aren't zero). Text outside 00:00 to 23:59:59.999 doesn't parse.
    /// </summary>
    public static Content[] BindTime(Model<TimeSpan> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatTime(v), ValueText.TryParseTime, options);

#if NET6_0_OR_GREATER
    // DateOnly and TimeOnly don't exist in netstandard2.1, so these are only in the .NET builds of the library
    // (their public API is listed in PublicAPI/net).

    /// <summary>Two-way binds a <c>&lt;input type="date"&gt;</c> to a <see cref="DateOnly"/> model, as <c>yyyy-MM-dd</c>.</summary>
    public static Content[] BindDate(Model<DateOnly> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatDate(v), ValueText.TryParseDateOnly, options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="time"&gt;</c> to a <see cref="TimeOnly"/> model, as <c>HH:mm</c> (with
    /// seconds when they aren't zero).
    /// </summary>
    public static Content[] BindTime(Model<TimeOnly> model, BindOptions? options = null) =>
        TextBinding(model, static v => ValueText.FormatTime(v), ValueText.TryParseTimeOnly, options);
#endif

    // ---- formatted text: a number or date shown in a format and culture the app chooses ----
    // These are for text inputs and textareas only. A number, date or time input accepts one fixed form whatever the
    // culture, which Bind, BindDate and BindTime already use. They're separate methods, not BindOptions, so the
    // culture-aware formatting and parsing they need is only in apps that call them.

    /// <summary>
    /// Two-way binds a text input to an <c>int</c> model, shown with <paramref name="format"/> (a .NET numeric format
    /// such as <c>"N0"</c>, or <c>null</c> for the plain number) in <paramref name="provider"/> (the invariant culture
    /// when <c>null</c>). Text is read back with the provider's separators and symbols, so <c>"1,234"</c> is 1234 in the
    /// invariant culture. Text that doesn't parse leaves the model as it is and is replaced by the model's value on
    /// commit, as with <see cref="Bind(Model{int}, BindOptions?)"/>.
    /// </summary>
    /// <remarks>
    /// NetWasm has no named cultures (<c>CultureInfo.GetCultureInfo("de-DE")</c>), but a
    /// <see cref="NumberFormatInfo"/> or <see cref="DateTimeFormatInfo"/> with its own separators works as the provider.
    /// A format that can't be read back, such as a percentage, shows the value, but typing into it writes nothing.
    /// </remarks>
    public static Content[] BindFormatted(Model<int> model, string? format, IFormatProvider? provider = null, BindOptions? options = null)
    {
        var culture = provider ?? CultureInfo.InvariantCulture;
        return TextBinding(model, v => v.ToString(format, culture),
            (string text, out int value) => int.TryParse(text, NumberStyles.Any, culture, out value), options);
    }

    /// <inheritdoc cref="BindFormatted(Model{int}, string?, IFormatProvider?, BindOptions?)"/>
    public static Content[] BindFormatted(Model<long> model, string? format, IFormatProvider? provider = null, BindOptions? options = null)
    {
        var culture = provider ?? CultureInfo.InvariantCulture;
        return TextBinding(model, v => v.ToString(format, culture),
            (string text, out long value) => long.TryParse(text, NumberStyles.Any, culture, out value), options);
    }

    /// <inheritdoc cref="BindFormatted(Model{int}, string?, IFormatProvider?, BindOptions?)"/>
    public static Content[] BindFormatted(Model<double> model, string? format, IFormatProvider? provider = null, BindOptions? options = null)
    {
        var culture = provider ?? CultureInfo.InvariantCulture;
        return TextBinding(model, v => v.ToString(format, culture),
            (string text, out double value) => double.TryParse(text, NumberStyles.Any, culture, out value), options);
    }

    /// <inheritdoc cref="BindFormatted(Model{int}, string?, IFormatProvider?, BindOptions?)"/>
    public static Content[] BindFormatted(Model<decimal> model, string? format, IFormatProvider? provider = null, BindOptions? options = null)
    {
        var culture = provider ?? CultureInfo.InvariantCulture;
        return TextBinding(model, v => v.ToString(format, culture),
            (string text, out decimal value) => decimal.TryParse(text, NumberStyles.Any, culture, out value), options);
    }

    /// <summary>
    /// Two-way binds a text input to a <see cref="DateTime"/> model, shown with <paramref name="format"/> (such as
    /// <c>"dd/MM/yyyy"</c>) in <paramref name="provider"/> (the invariant culture when <c>null</c>). With a format, text
    /// must match it exactly; without one, the value is shown in the general form and any form the provider reads is
    /// accepted. Use <see cref="BindDate(Model{DateTime}, BindOptions?)"/> for <c>&lt;input type="date"&gt;</c>, which has a fixed form.
    /// </summary>
    /// <remarks><inheritdoc cref="BindFormatted(Model{int}, string?, IFormatProvider?, BindOptions?)" path="/remarks"/></remarks>
    public static Content[] BindFormatted(Model<DateTime> model, string? format, IFormatProvider? provider = null, BindOptions? options = null)
    {
        var culture = provider ?? CultureInfo.InvariantCulture;
        Parser<DateTime> parse = format is null
            ? (string text, out DateTime value) => DateTime.TryParse(text, culture, DateTimeStyles.None, out value)
            : (string text, out DateTime value) => DateTime.TryParseExact(text, format, culture, DateTimeStyles.None, out value);
        return TextBinding(model, v => v.ToString(format, culture), parse, options);
    }

    // ---- enums ----

    /// <summary>
    /// Two-way binds a <c>&lt;select&gt;</c> to an enum model. Each option's <c>value</c> is a member's name: the text
    /// <c>value="@Color.Red"</c> gives in a template, or <c>Value(Color.Red.ToString())</c> in C#. An option holding
    /// the member's number is read too, but the select shows the model's value only on options written by name.
    /// </summary>
    public static Content[] BindSelect<T>(Model<T> model, BindOptions? options = null)
        where T : struct, Enum =>
        TextBinding(model, static v => v.ToString(), ParseEnum, options);

    /// <summary>
    /// Two-way binds a <c>&lt;select multiple&gt;</c> to a list of enum values, by name as with
    /// <see cref="BindSelect{T}(Model{T}, BindOptions?)"/>. A change writes the selected values in the order of the
    /// options.
    /// </summary>
    public static Content[] BindMultiple<T>(Model<IReadOnlyList<T>> list, BindOptions? options = null)
        where T : struct, Enum =>
        MultipleBinding(list, static v => v.ToString(), ParseEnum, options);

    /// <summary>Reads an enum member's name, or its number, as the enum binders and template helpers do.</summary>
    internal static bool ParseEnum<T>(string text, out T value)
        where T : struct, Enum =>
        Enum.TryParse(text, out value);

    /// <summary>
    /// Two-way binds a radio button to a model: the button is checked while the model equals <paramref name="value"/>,
    /// and selecting it sets the model to <paramref name="value"/>. Set the button's <c>type</c>, <c>name</c> and
    /// <c>value</c> as usual. A form field behind the model is marked touched on change; its <c>id</c> and ARIA
    /// attributes aren't added, since they belong to one element and a group has several.
    /// </summary>
    public static Content[] BindRadio<T>(Model<T> model, T value, BindOptions? options = null) =>
        BindRadio(model, () => value, options);

    /// <summary>
    /// Like <see cref="BindRadio{T}(Model{T}, T, BindOptions?)"/>, for a button whose value can change: the getter is
    /// read when the checked state is computed, so the button follows it, and again when the button is selected.
    /// </summary>
    public static Content[] BindRadio<T>(Model<T> model, Func<T> value, BindOptions? options = null)
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var after = options?.Callback();
        var field = model.Field;
        return new Content[]
        {
            Checked(() => EqualityComparer<T>.Default.Equals(model.Value, value())),
            OnChange(e =>
            {
                if (e.Checked)
                {
                    Write(() =>
                    {
                        model.Value = value();
                        field?.MarkTouched();
                    }, after);
                }
            }),
        };
    }

    // ---- template helpers: a radio button's or checkbox's value attribute is text, which may change ----

    /// <summary>
    /// A radio button whose <c>value</c> attribute is text: checked while the model, in its text form, equals the
    /// current value; selecting it writes the value, parsed. A value that doesn't parse writes nothing.
    /// </summary>
    internal static Content[] RadioText<T>(Model<T> model, Func<string> value, Func<T, string> format, ParseText<T> parse, BindOptions? options)
    {
        var after = options?.Callback();
        var field = model.Field;
        return new Content[]
        {
            Checked(() => format(model.Value) == value()),
            OnChange(e =>
            {
                if (e.Checked && parse(value(), out var parsed))
                {
                    Write(() =>
                    {
                        model.Value = parsed;
                        field?.MarkTouched();
                    }, after);
                }
            }),
        };
    }

    /// <summary>
    /// One checkbox of a list whose <c>value</c> attribute is text: checked while the list holds the value, parsed;
    /// checking or unchecking it adds or removes that value.
    /// </summary>
    internal static Content[] InText<T>(Model<IReadOnlyList<T>> list, Func<string> value, ParseText<T> parse, BindOptions? options)
    {
        var after = options?.Callback();
        var field = list.Field;
        return new Content[]
        {
            Type("checkbox"),
            Checked(() => parse(value(), out var item) && IndexOf(list.Value, item) >= 0),
            OnChange(e =>
            {
                if (parse(value(), out var item))
                {
                    Write(() =>
                    {
                        if (Toggled(list.Value, item, e.Checked) is { } next)
                        {
                            list.Value = next;
                        }

                        field?.MarkTouched();
                    }, after);
                }
            }),
        };
    }

    internal delegate bool ParseText<T>(string text, out T value);

    internal static bool ParseString(string text, out string value)
    {
        value = text;
        return true;
    }

    internal static bool ParseBool(string text, out bool value) => bool.TryParse(text, out value);

    internal static bool ParseInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    internal static bool ParseLong(string text, out long value) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    internal static bool ParseDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    internal static bool ParseDecimal(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Binds one checkbox of a list to whether <paramref name="item"/> is in the model's list: checked while it is,
    /// and checking or unchecking it writes a new list with the item added at the end or removed. A form field behind
    /// the model is marked touched on change; as with <see cref="BindRadio{T}(Model{T}, T, BindOptions?)"/>, its <c>id</c> and ARIA attributes
    /// aren't added to each checkbox.
    /// </summary>
    public static Content[] BindIn<T>(Model<IReadOnlyList<T>> list, T item, BindOptions? options = null)
    {
        var after = options?.Callback();
        var field = list.Field;
        return new Content[]
        {
            Type("checkbox"),
            Checked(() => IndexOf(list.Value, item) >= 0),
            OnChange(e => Write(() =>
            {
                if (Toggled(list.Value, item, e.Checked) is { } next)
                {
                    list.Value = next;
                }

                field?.MarkTouched();
            }, after)),
        };
    }

    /// <summary>
    /// Two-way binds a <c>&lt;select&gt;</c> to a model of any type. <paramref name="key"/> gives each item the
    /// string used as its option's <c>value</c>; a change selects the item of <paramref name="items"/> with that key.
    /// Render the options yourself, each with <c>Value(key(item))</c>. The select's value is applied again when its
    /// options are added after it, so the order of content doesn't matter. A form field behind the model gets its
    /// <c>id</c> and ARIA attributes and is marked touched on change.
    /// </summary>
    public static Content[] BindSelect<T>(Model<T> model, Func<IReadOnlyList<T>> items, Func<T, string> key, BindOptions? options = null)
    {
        if (items is null)
        {
            throw new ArgumentNullException(nameof(items));
        }

        if (key is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        // The browser applies the select's value again when its options arrive (binding.mjs).
        Renderer.UseBinding();
        var after = options?.Callback();
        var field = model.Field;
        void Pick(string picked)
        {
            var all = items();
            for (var i = 0; i < all.Count; i++)
            {
                if (key(all[i]) == picked)
                {
                    model.Value = all[i];
                    break;
                }
            }
        }

        return WithField(model.Field,
            Value(() => key(model.Value)),
            OnChange(e => Write(() =>
            {
                Pick(e.Value);
                field?.MarkTouched();
            }, after)),
            DefaultOption(value => Write(() => Pick(value), after)));
    }

    /// <summary>
    /// <c>@bind</c> on a <c>&lt;select&gt;</c> with a string model: <see cref="Bind(Model{string}, BindOptions?)"/>, and an
    /// empty model gets the first option (see <see cref="DefaultOption"/>).
    /// </summary>
    internal static Content[] BindSelect(Model<string> model, BindOptions? options)
    {
        Renderer.UseBinding();
        var after = options?.Callback();
        return WithDefaultOption(Bind(model, options), value => Write(() => model.Value = value, after));
    }

    internal static Content[] WithDefaultOption(Content[] binding, Action<string> write)
    {
        var content = new Content[binding.Length + 1];
        Array.Copy(binding, content, binding.Length);
        content[binding.Length] = DefaultOption(write);
        return content;
    }

    /// <summary>
    /// Writes the value of a select's first enabled option when the bound value is empty and no option is, so the model
    /// holds what the select shows. binding.mjs sends the event, by this name. The user chose nothing, so
    /// <paramref name="write"/> doesn't mark a form field touched.
    /// </summary>
    private static Listener DefaultOption(Action<string> write) => On("nwui-default-option", e => write(e.Value));

    /// <summary>
    /// Two-way binds a <c>&lt;select multiple&gt;</c> to a list of strings: the options whose <c>value</c> is in the
    /// list are selected, and a change writes the selected values in the order of the options. Options added later,
    /// by <c>Each</c> or otherwise, show the selection too. A form field behind the model gets its <c>id</c> and ARIA
    /// attributes and is marked touched on change.
    /// </summary>
    public static Content[] BindMultiple(Model<IReadOnlyList<string>> list, BindOptions? options = null) =>
        MultipleBinding(list, static v => v ?? string.Empty, static (string text, out string value) =>
        {
            value = text;
            return true;
        }, options);

    /// <summary>
    /// Two-way binds a <c>&lt;select multiple&gt;</c> to a list of numbers. Option values are compared with the
    /// numbers in the invariant culture, the form <c>value="@n"</c> gives in a template; an option whose value
    /// doesn't parse is left out of the list.
    /// </summary>
    public static Content[] BindMultiple(Model<IReadOnlyList<int>> list, BindOptions? options = null) =>
        MultipleBinding(list, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            options);

    /// <inheritdoc cref="BindMultiple(Model{IReadOnlyList{int}}, BindOptions?)"/>
    public static Content[] BindMultiple(Model<IReadOnlyList<long>> list, BindOptions? options = null) =>
        MultipleBinding(list, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out long value) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            options);

    /// <inheritdoc cref="BindMultiple(Model{IReadOnlyList{int}}, BindOptions?)"/>
    public static Content[] BindMultiple(Model<IReadOnlyList<double>> list, BindOptions? options = null) =>
        MultipleBinding(list, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            options);

    /// <inheritdoc cref="BindMultiple(Model{IReadOnlyList{int}}, BindOptions?)"/>
    public static Content[] BindMultiple(Model<IReadOnlyList<decimal>> list, BindOptions? options = null) =>
        MultipleBinding(list, static v => v.ToString(CultureInfo.InvariantCulture),
            static (string text, out decimal value) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            options);

    /// <summary>
    /// Two-way binds a <c>&lt;select multiple&gt;</c> to a list of <see cref="DateTime"/> values, as
    /// <c>yyyy-MM-ddTHH:mm</c> (with seconds when they aren't zero), the form <c>value="@date"</c> gives in a template.
    /// </summary>
    public static Content[] BindMultiple(Model<IReadOnlyList<DateTime>> list, BindOptions? options = null) =>
        MultipleBinding(list, static v => ValueText.FormatDateTime(v), ValueText.TryParseDateTime, options);

    /// <summary>
    /// Two-way binds a <c>&lt;select multiple&gt;</c> to a list of any type, such as records or enums.
    /// <paramref name="key"/> gives each item the string used as its option's <c>value</c>: the options whose value is
    /// the key of an item in the list are selected, and a change writes the items of <paramref name="items"/> whose
    /// key is selected, in the order of <paramref name="items"/>. Render the options with <c>Value(key(item))</c>.
    /// </summary>
    public static Content[] BindMultiple<T>(Model<IReadOnlyList<T>> list, Func<IReadOnlyList<T>> items, Func<T, string> key, BindOptions? options = null)
    {
        if (items is null)
        {
            throw new ArgumentNullException(nameof(items));
        }

        if (key is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        return MultipleBinding(list, key, selected =>
        {
            var all = items();
            var picked = new List<T>(selected.Count);
            for (var i = 0; i < all.Count; i++)
            {
                var k = key(all[i]);
                for (var j = 0; j < selected.Count; j++)
                {
                    if (selected[j] == k)
                    {
                        picked.Add(all[i]);
                        break;
                    }
                }
            }

            return picked.ToArray();
        }, remember: false, options);
    }

    private static Content[] MultipleBinding<T>(Model<IReadOnlyList<T>> list, Func<T, string> format, Parser<T> parse, BindOptions? options) =>
        MultipleBinding(list, format, selected =>
        {
            var picked = new List<T>(selected.Count);
            for (var i = 0; i < selected.Count; i++)
            {
                if (parse(selected[i], out var value))
                {
                    picked.Add(value);
                }
            }

            return picked.ToArray();
        }, remember: true, options);

    // remember: the picked values line up with the picked texts, so a value is shown again by the text it came from.
    private static Content[] MultipleBinding<T>(
        Model<IReadOnlyList<T>> list, Func<T, string> format, Func<IReadOnlyList<string>, T[]> pick, bool remember, BindOptions? options)
    {
        var after = options?.Callback();
        var field = list.Field;

        // What the user last picked, value and option text side by side. An option written another way than the binder
        // formats its value ("1.0" for 1, "05" for 5) is selected by its own text while its value stays in the list.
        var lastValues = Array.Empty<T>();
        IReadOnlyList<string> lastTexts = Array.Empty<string>();
        return WithField(list.Field,
            Attr("multiple", ""),
            UI.Attr.Custom(e =>
            {
                var id = e.Id;
                _ = new Effect(() =>
                {
                    var current = list.Value ?? Array.Empty<T>();
                    var keys = new string[current.Count];
                    for (var i = 0; i < keys.Length; i++)
                    {
                        keys[i] = TextOf(current[i]);
                    }

                    Renderer.SetSelectedValues(id, keys);
                });
            }),
            OnChange(e => Write(() =>
            {
                var values = e.Values;
                var picked = pick(values);
                if (remember && picked.Length == values.Count)
                {
                    lastValues = picked;
                    lastTexts = values;
                }

                list.Value = picked;
                field?.MarkTouched();
            }, after)));

        string TextOf(T value)
        {
            var comparer = EqualityComparer<T>.Default;
            for (var i = 0; i < lastValues.Length; i++)
            {
                if (comparer.Equals(lastValues[i], value))
                {
                    return lastTexts[i];
                }
            }

            return format(value);
        }
    }

    /// <summary>
    /// Binds a file input (<c>&lt;input type="file"&gt;</c>, which the binder sets) to the file the user picks: a
    /// <see cref="BrowserFile"/> with its name, size and type, or null when none is picked. Browsers don't let a page
    /// choose a file for the user, so the model only reaches the element one way: setting it to null clears the
    /// input. A form field behind the model gets its <c>id</c> and ARIA attributes and is marked touched on change;
    /// check the file with <c>FileValidators.MaxFileSize</c> and <c>FileValidators.Accept</c> (NwUi.Primitives).
    /// </summary>
    public static Content[] BindFile(Model<BrowserFile?> model, BindOptions? options = null) =>
        FileBinding(model, multiple: false, static files => files.Count > 0 ? files[0] : null, static file => file is null, options);

    /// <summary>
    /// Binds a file input to the files the user picks, in the order the browser gives them; the binder sets
    /// <c>type="file"</c> and <c>multiple</c>. Setting the model to an empty list (or null) clears the input. Check the
    /// files with <c>FileValidators.MaxFiles</c> and <c>Each(…)</c> of the single-file validators.
    /// </summary>
    public static Content[] BindFile(Model<IReadOnlyList<BrowserFile>> model, BindOptions? options = null) =>
        FileBinding(model, multiple: true, static files => files, static files => files is null || files.Count == 0, options);

    // A file input can't be given files, only cleared (value = ""): the effect clears it whenever the model is
    // empty, which is also how it starts. Clearing an input that holds no file changes nothing.
    private static Content[] FileBinding<T>(
        Model<T> model, bool multiple, Func<IReadOnlyList<BrowserFile>, T> pick, Func<T, bool> isEmpty, BindOptions? options)
    {
        var after = options?.Callback();
        var field = model.Field;
        var binding = new List<Content> { Type("file") };
        if (multiple)
        {
            binding.Add(Attr("multiple", ""));
        }

        binding.Add(UI.Attr.Custom(e =>
            {
                var id = e.Id;
                _ = new Effect(() =>
                {
                    if (isEmpty(model.Value))
                    {
                        Renderer.SetProperty(id, "value", string.Empty);
                    }
                });
            }));
        binding.Add(OnChange(e => Write(() =>
        {
            model.Value = pick(e.Files);
            field?.MarkTouched();
        }, after)));
        return WithField(field, binding.ToArray());
    }

    /// <summary>
    /// Two-way binds the text of a <c>contenteditable</c> element (give it <c>contenteditable="plaintext-only"</c>) to
    /// a string model, as plain text (<c>innerText</c>): a line the user adds is a <c>\n</c> in the model, and a
    /// <c>\n</c> in the model is shown as a line break. The element isn't rewritten while the user types, which
    /// would move the caret; a change to the model from elsewhere is shown. IME composition is respected.
    /// </summary>
    /// <remarks>
    /// Put it on the editing host, the element with <c>contenteditable</c>: the browser sends <c>input</c> events to
    /// the host, so an element inside an editable one, or in a document with <c>designMode</c> on, gets none.
    /// </remarks>
    public static Content[] BindText(Model<string> model, BindOptions? options = null)
    {
        var binder = new EditableBinder(model, options?.Callback());
        return WithField(model.Field,
            UI.Attr.Custom(binder.Attach),
            OnInput(binder.Typed),
            On("compositionend", binder.Typed),
            OnBlur(binder.Blur));
    }

    /// <summary>
    /// The state of one <see cref="BindText"/>. Setting <c>innerText</c> moves the caret, so the element is only
    /// written when the model holds something other than what it shows.
    /// </summary>
    private sealed class EditableBinder(Model<string> model, Action? after)
    {
        private int id;
        private string? shown;
        private string? echo;

        public void Attach(Element element)
        {
            id = element.Id;
            _ = new Effect(() =>
            {
                var text = model.Value ?? string.Empty;
                if (echo is not null && text == echo)
                {
                    // What the user typed produced this value: leave the element as it is.
                    return;
                }

                echo = null;
                Show(text);
            });
        }

        public void Typed(DomEvent e)
        {
            shown = e.Value;
            if (e.IsComposing)
            {
                echo = Tracker.Untracked(() => model.Value) ?? string.Empty;
                return;
            }

            Write(() =>
            {
                model.Value = e.Value;
                echo = Tracker.Untracked(() => model.Value) ?? string.Empty;
                after?.Invoke();
            }, null);
        }

        public void Blur(DomEvent e)
        {
            echo = null;
            Show(Tracker.Untracked(() => model.Value) ?? string.Empty);
        }

        private void Show(string text)
        {
            if (text != shown)
            {
                shown = text;
                // innerText, so that a \n shows as a line break (<br>) and reads back as one; textContent would
                // show the lines run together unless the element had white-space: pre.
                Renderer.SetProperty(id, "innerText", text);
            }
        }
    }

    // The list with item added at the end (when on and missing) or removed (when off and present); null when the
    // list already says so, so an unchanged list isn't written.
    private static IReadOnlyList<T>? Toggled<T>(IReadOnlyList<T>? list, T item, bool on)
    {
        var current = list ?? Array.Empty<T>();
        var index = IndexOf(current, item);
        if (on && index < 0)
        {
            var added = new T[current.Count + 1];
            for (var i = 0; i < current.Count; i++)
            {
                added[i] = current[i];
            }

            added[current.Count] = item;
            return added;
        }

        if (!on && index >= 0)
        {
            var removed = new T[current.Count - 1];
            for (int i = 0, j = 0; i < current.Count; i++)
            {
                if (i != index)
                {
                    removed[j++] = current[i];
                }
            }

            return removed;
        }

        return null;
    }

    private static int IndexOf<T>(IReadOnlyList<T>? list, T item)
    {
        if (list is null)
        {
            return -1;
        }

        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < list.Count; i++)
        {
            if (comparer.Equals(list[i], item))
            {
                return i;
            }
        }

        return -1;
    }

    private static Content[] WithField(Forms.FormField? field, params Content[] binding) =>
        field is null ? binding : Html.FieldBinding(field, binding);

    // Writes in one batch with the After callback, so effects see the write and whatever After changes together.
    private static void Write(Action write, Action? after) => Scheduler.Batch(() =>
    {
        write();
        after?.Invoke();
    });

    private delegate bool Parser<T>(string text, out T value);

    private static Content[] TextBinding<T>(Model<T> model, Func<T, string> format, Parser<T> parse, BindOptions? options)
    {
        // The binding itself works on text, so it is compiled once and not again for each type bound.
        var binding = new TextBinder(() => format(model.Value), text =>
        {
            if (!parse(text, out var value))
            {
                return false;
            }

            model.Value = value;
            return true;
        }, model.Field, options);
        var content = binding.OnChangeOnly
            ? new Content[] { Value(binding.Display), OnChange(binding.Commit) }
            : new Content[] { Value(binding.Display), OnInput(binding.Input), On("compositionend", binding.Input), OnChange(binding.Commit) };
        return WithField(model.Field, content);
    }

    /// <summary>
    /// The state of one text-like binding. While the user types, the element keeps their text as long as the model
    /// holds what that text produced; on commit it shows the model's value again.
    /// </summary>
    private sealed class TextBinder
    {
        private readonly Func<string> read;
        // Writes the value the text stands for; false, and nothing written, when it doesn't parse.
        private readonly Func<string, bool> write;
        private readonly Forms.FormField? field;
        private readonly Action? after;
        private readonly int debounce;

        // The debounce timer, from the options: null unless Debounce is set (see BindOptions.Debounce).
        private readonly Func<int, Action, IDisposable>? delay;
        private readonly Signal<int> version = new(0);
        private string? typed;
        private string? echo;
        private IDisposable? pending;
        private string? pendingText;

        public TextBinder(Func<string> read, Func<string, bool> write, Forms.FormField? field, BindOptions? options)
        {
            this.read = read;
            this.write = write;
            this.field = field;
            after = options?.Callback();
            debounce = options?.Debounce ?? 0;
            delay = options?.Delay;
            OnChangeOnly = options?.Event switch
            {
                null or "input" => false,
                "change" => true,
                var other => throw new ArgumentException($"BindOptions.Event must be \"input\" or \"change\", not \"{other}\".", nameof(options)),
            };

            if (debounce < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "BindOptions.Debounce cannot be negative.");
            }

            if (debounce > 0 && OnChangeOnly)
            {
                throw new ArgumentException("BindOptions.Debounce can't be combined with Event = \"change\".", nameof(options));
            }
        }

        public bool OnChangeOnly { get; }

        public string Display()
        {
            _ = version.Value;
            var shown = read();
            if (typed is not null)
            {
                if (shown == echo)
                {
                    return typed;
                }

                // The model changed from elsewhere: show its value, and drop a debounced write still waiting, which
                // would put the text typed before the change back.
                typed = null;
                pending?.Dispose();
                pending = null;
                pendingText = null;
            }

            return shown;
        }

        public void Input(DomEvent e)
        {
            if (e.IsComposing)
            {
                // Mid-composition (IME): keep the text, write when the composition ends.
                typed = e.Value;
                echo = Tracker.Untracked(read);
                return;
            }

            if (delay is not null)
            {
                pending?.Dispose();
                pendingText = e.Value;
                typed = e.Value;
                echo = Tracker.Untracked(read);
                pending = delay(debounce, () =>
                {
                    pending = null;
                    var text = pendingText!;
                    pendingText = null;
                    WriteText(text);
                });
                return;
            }

            WriteText(e.Value);
        }

        public void Commit(DomEvent e) => Scheduler.Batch(() =>
        {
            // A debounced write still waiting is written now. One the timer already made isn't made again, so After
            // doesn't run twice and a field's error set since then stays.
            var waiting = pending is not null;
            if (waiting)
            {
                pending!.Dispose();
                pending = null;
                pendingText = null;
            }

            if (OnChangeOnly || waiting || typed is null || typed != e.Value)
            {
                WriteText(e.Value);
            }

            field?.MarkTouched();
            typed = null;
            version.Value++;
        });

        private void WriteText(string text) => Scheduler.Batch(() =>
        {
            typed = text;
            if (write(text))
            {
                after?.Invoke();
            }

            echo = Tracker.Untracked(read);
        });
    }
}
