using System;
using System.Collections.Generic;
using System.Globalization;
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
        var after = options?.After;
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
            static (string text, out decimal value) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value),
            options);

    /// <summary>
    /// Two-way binds a <c>&lt;input type="datetime-local"&gt;</c> to a <see cref="DateTime"/> model, in the
    /// <c>yyyy-MM-ddTHH:mm</c> form the input uses (with seconds when they aren't zero). The kind is
    /// <see cref="DateTimeKind.Unspecified"/>, as the input has no time zone.
    /// </summary>
    public static Content[] Bind(Model<DateTime> model, BindOptions? options = null) =>
        TextBinding(model, static v => IsoDates.Format(v), IsoDates.TryParse, options);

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

        var after = options?.After;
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

    /// <summary>
    /// Binds one checkbox of a list to whether <paramref name="item"/> is in the model's list: checked while it is,
    /// and checking or unchecking it writes a new list with the item added at the end or removed. A form field behind
    /// the model is marked touched on change; as with <see cref="BindRadio{T}(Model{T}, T, BindOptions?)"/>, its <c>id</c> and ARIA attributes
    /// aren't added to each checkbox.
    /// </summary>
    public static Content[] BindIn<T>(Model<IReadOnlyList<T>> list, T item, BindOptions? options = null)
    {
        var after = options?.After;
        var field = list.Field;
        return new Content[]
        {
            Type("checkbox"),
            Checked(() => IndexOf(list.Value, item) >= 0),
            OnChange(e => Write(() =>
            {
                var current = list.Value ?? Array.Empty<T>();
                var index = IndexOf(current, item);
                if (e.Checked && index < 0)
                {
                    var added = new T[current.Count + 1];
                    for (var i = 0; i < current.Count; i++)
                    {
                        added[i] = current[i];
                    }

                    added[current.Count] = item;
                    list.Value = added;
                }
                else if (!e.Checked && index >= 0)
                {
                    var removed = new T[current.Count - 1];
                    for (int i = 0, j = 0; i < current.Count; i++)
                    {
                        if (i != index)
                        {
                            removed[j++] = current[i];
                        }
                    }

                    list.Value = removed;
                }

                field?.MarkTouched();
            }, after)),
        };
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
        var binding = new TextBinder<T>(model, format, parse, options);
        var content = binding.OnChangeOnly
            ? new Content[] { Value(binding.Display), OnChange(binding.Commit) }
            : new Content[] { Value(binding.Display), OnInput(binding.Input), OnChange(binding.Commit) };
        return WithField(model.Field, content);
    }

    /// <summary>
    /// The state of one text-like binding. While the user types, the element keeps their text as long as the model
    /// holds what that text produced; on commit it shows the model's value again.
    /// </summary>
    private sealed class TextBinder<T>
    {
        private readonly Model<T> model;
        private readonly Func<T, string> format;
        private readonly Parser<T> parse;
        private readonly Action? after;
        private readonly int debounce;
        private readonly Signal<int> version = new(0);
        private string? typed;
        private string? echo;
        private IDisposable? pending;
        private string? pendingText;

        public TextBinder(Model<T> model, Func<T, string> format, Parser<T> parse, BindOptions? options)
        {
            this.model = model;
            this.format = format;
            this.parse = parse;
            after = options?.After;
            debounce = options?.Debounce ?? 0;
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
            var shown = format(model.Value);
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
            if (debounce > 0)
            {
                pending?.Dispose();
                pendingText = e.Value;
                typed = e.Value;
                echo = Tracker.Untracked(() => format(model.Value));
                pending = After(debounce, () =>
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

            model.Field?.MarkTouched();
            typed = null;
            version.Value++;
        });

        private void WriteText(string text) => Scheduler.Batch(() =>
        {
            typed = text;
            if (parse(text, out var value))
            {
                model.Value = value;
                after?.Invoke();
            }

            echo = Tracker.Untracked(() => format(model.Value));
        });
    }

    /// <summary>The fixed ISO form <c>datetime-local</c> inputs use, parsed and formatted without culture data.</summary>
    private static class IsoDates
    {
        public static string Format(DateTime dt) =>
            Pad(dt.Year, 4) + "-" + Pad(dt.Month, 2) + "-" + Pad(dt.Day, 2) + "T" + Pad(dt.Hour, 2) + ":" + Pad(dt.Minute, 2)
            + (dt.Second == 0 && dt.Millisecond == 0 ? string.Empty
                : ":" + Pad(dt.Second, 2) + (dt.Millisecond == 0 ? string.Empty : "." + Pad(dt.Millisecond, 3)));

        /// <summary><c>yyyy-MM-ddTHH:mm</c>, optionally with <c>:ss</c> and 1 to 3 fraction digits.</summary>
        public static bool TryParse(string text, out DateTime value)
        {
            value = default;
            if (text is null || text.Length < 16 || text[4] != '-' || text[7] != '-' || text[10] != 'T' || text[13] != ':'
                || !Digits(text, 0, 4, out var year) || !Digits(text, 5, 2, out var month) || !Digits(text, 8, 2, out var day)
                || !Digits(text, 11, 2, out var hour) || !Digits(text, 14, 2, out var minute)
                || year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
                || hour > 23 || minute > 59)
            {
                return false;
            }

            var second = 0;
            var millisecond = 0;
            if (text.Length > 16)
            {
                if (text.Length < 19 || text[16] != ':' || !Digits(text, 17, 2, out second) || second > 59)
                {
                    return false;
                }

                if (text.Length > 19)
                {
                    var fraction = text.Length - 20;
                    if (text[19] != '.' || fraction < 1 || fraction > 3 || !Digits(text, 20, fraction, out millisecond))
                    {
                        return false;
                    }

                    for (var i = fraction; i < 3; i++)
                    {
                        millisecond *= 10;
                    }
                }
            }

            value = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Unspecified);
            return true;
        }

        private static bool Digits(string text, int start, int length, out int value)
        {
            value = 0;
            for (var i = start; i < start + length; i++)
            {
                var c = text[i];
                if (c < '0' || c > '9')
                {
                    return false;
                }

                value = (value * 10) + (c - '0');
            }

            return true;
        }

        private static string Pad(int value, int width)
        {
            var s = value.ToString(CultureInfo.InvariantCulture);
            return s.Length >= width ? s : new string('0', width - s.Length) + s;
        }
    }
}
