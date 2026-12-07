using System;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// A value that can be read and written: a getter and a setter. Binders such as <see cref="Binding.Bind(Model{string}, BindOptions?)"/>
/// take one, so a control can bind to a signal, a form field, a <c>[Reactive]</c> property or any other writable place.
/// A <see cref="Signal{T}"/> or <see cref="Field{T}"/> converts to it implicitly.
/// </summary>
/// <example>
/// <code>
/// Input(Spread(Bind(new Model&lt;string&gt;(() => person.Name, v => person.Name = v))))
/// Input(Spread(Bind(name.Modify(ModelModifiers.Trim()))))
/// </code>
/// </example>
public readonly struct Model<T>
{
    private readonly Func<T> get;
    private readonly Action<T> set;

    /// <summary>A model that reads with <paramref name="get"/> and writes with <paramref name="set"/>.</summary>
    public Model(Func<T> get, Action<T> set)
    {
        this.get = get ?? throw new ArgumentNullException(nameof(get));
        this.set = set ?? throw new ArgumentNullException(nameof(set));
        Field = null;
    }

    private Model(Func<T> get, Action<T> set, FormField? field)
    {
        this.get = get;
        this.set = set;
        Field = field;
    }

    /// <summary>The current value. Reading it inside an effect registers whatever the getter reads.</summary>
    public T Value
    {
        get => get();
        set => set(value);
    }

    /// <summary>The form field behind this model, if it came from a <see cref="Field{T}"/>; binders add its attributes.</summary>
    internal FormField? Field { get; }

    public static implicit operator Model<T>(Signal<T> signal)
    {
        if (signal is null)
        {
            throw new ArgumentNullException(nameof(signal));
        }

        return new Model<T>(() => signal.Value, v => signal.Value = v, null);
    }

    public static implicit operator Model<T>(Field<T> field)
    {
        if (field is null)
        {
            throw new ArgumentNullException(nameof(field));
        }

        return new Model<T>(() => field.Value, v => field.Value = v, field);
    }

    /// <summary>
    /// A model of another type over this one: reads convert with <paramref name="to"/>, writes convert back with
    /// <paramref name="from"/>. A form field behind this model stays attached.
    /// </summary>
    public Model<TOut> Map<TOut>(Func<T, TOut> to, Func<TOut, T> from)
    {
        if (to is null)
        {
            throw new ArgumentNullException(nameof(to));
        }

        if (from is null)
        {
            throw new ArgumentNullException(nameof(from));
        }

        var inner = this;
        return new Model<TOut>(() => to(inner.Value), v => inner.Value = from(v), Field);
    }

    /// <summary>
    /// This model with value modifiers applied. A written value passes through each modifier's <c>toModel</c> in the
    /// order given; a read value passes through each <c>toElement</c> in reverse order, so format and parse pairs nest.
    /// </summary>
    public Model<T> Modify(params ModelModifier<T>[] modifiers)
    {
        if (modifiers is null)
        {
            throw new ArgumentNullException(nameof(modifiers));
        }

        if (modifiers.Length == 0)
        {
            return this;
        }

        var inner = this;
        var chain = (ModelModifier<T>[])modifiers.Clone();
        return new Model<T>(
            () =>
            {
                var value = inner.Value;
                for (var i = chain.Length - 1; i >= 0; i--)
                {
                    if (chain[i].ToElement is { } toElement)
                    {
                        value = toElement(value);
                    }
                }

                return value;
            },
            value =>
            {
                for (var i = 0; i < chain.Length; i++)
                {
                    value = chain[i].ToModel(value);
                }

                inner.Value = value;
            },
            Field);
    }
}

/// <summary>
/// Changes a value on its way into a <see cref="Model{T}"/> (<c>toModel</c>) and, optionally, on its way back to the
/// element (<c>toElement</c>). Applied with <see cref="Model{T}.Modify"/>. Any static method returning one can be used
/// as a modifier; see <see cref="ModelModifiers"/> for the built-in ones.
/// </summary>
public sealed class ModelModifier<T>
{
    public ModelModifier(Func<T, T> toModel, Func<T, T>? toElement = null)
    {
        ToModel = toModel ?? throw new ArgumentNullException(nameof(toModel));
        ToElement = toElement;
    }

    internal Func<T, T> ToModel { get; }

    internal Func<T, T>? ToElement { get; }
}

/// <summary>Built-in value modifiers for <see cref="Model{T}.Modify"/>.</summary>
public static class ModelModifiers
{
    /// <summary>Removes leading and trailing white space.</summary>
    public static ModelModifier<string> Trim() => new(static v => v?.Trim() ?? string.Empty);

    /// <summary>Cuts the value to at most <paramref name="max"/> characters. A signal passed as the limit is followed.</summary>
    public static ModelModifier<string> MaxLength(Prop<int> max) =>
        new(v =>
        {
            var limit = max.Value;
            return v is null || v.Length <= limit ? v ?? string.Empty : v.Substring(0, limit < 0 ? 0 : limit);
        });

    /// <summary>Upper-cases the value with the invariant culture.</summary>
    public static ModelModifier<string> Upper() => new(static v => v?.ToUpperInvariant() ?? string.Empty);

    /// <summary>Lower-cases the value with the invariant culture.</summary>
    public static ModelModifier<string> Lower() => new(static v => v?.ToLowerInvariant() ?? string.Empty);
}

/// <summary>How and when a binder writes its model.</summary>
public sealed class BindOptions
{
    /// <summary>
    /// The DOM event that writes the model: <c>"input"</c> (the default, on every keystroke) or <c>"change"</c> (when
    /// the user commits the value, usually on blur or Enter). Text-like binders only.
    /// </summary>
    public string Event { get; init; } = "input";

    /// <summary>Runs after each write, in the same batch as the write.</summary>
    public Action? After { get; init; }

    /// <summary>
    /// For text-like binders: writes once typing has stopped for this many milliseconds, and at once when the value is
    /// committed (on <c>change</c>). 0, the default, writes on every input. Can't be combined with <c>Event = "change"</c>.
    /// </summary>
    public int Debounce { get; init; }
}
