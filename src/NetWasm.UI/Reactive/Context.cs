using System;

namespace NetWasm.UI.Reactive;

/// <summary>
/// A typed key for passing a value down the component tree without threading it through every
/// constructor. The context object itself is the key (reference identity), so no reflection is needed.
/// <code>
/// public static readonly Context&lt;AppState&gt; State = new("AppState");
/// // ancestor, while building:   Provide(State, appState);
/// // descendant, while building, or later in an effect or event handler: var s = Use(State);
/// </code>
/// </summary>
public sealed class Context<T>
{
    private readonly bool hasDefault;
    private readonly T defaultValue;

    /// <summary>A context without a default; <see cref="Use"/> throws when no ancestor provided a value.</summary>
    public Context(string name)
    {
        Name = name;
        defaultValue = default!;
    }

    /// <summary>A context that falls back to <paramref name="defaultValue"/> when nothing was provided.</summary>
    public Context(string name, T defaultValue)
    {
        Name = name;
        this.defaultValue = defaultValue;
        hasDefault = true;
    }

    public string Name { get; }

    /// <summary>Provides <paramref name="value"/> to everything built afterwards in the current scope and its descendants.</summary>
    public void Provide(T value)
    {
        var scope = Scope.Current ?? throw new InvalidOperationException(
            $"Provide({Name}) must be called while building a component (there is no current scope).");
        scope.SetContext(this, value);
    }

    /// <summary>
    /// Provides the current value of <paramref name="value"/>: the provider can replace the value itself later, not
    /// only the signals inside it. <see cref="Use"/> reads the signal, so a <c>Use</c> inside reactive code (an
    /// effect, reactive text or a <c>When</c> condition) follows it; a <c>Use</c> while building gets the value at
    /// that moment.
    /// </summary>
    public void Provide(IReadOnlySignal<T> value)
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var scope = Scope.Current ?? throw new InvalidOperationException(
            $"Provide({Name}) must be called while building a component (there is no current scope).");

        // Wrapped rather than stored as is: Use checks for the non-generic LiveContext and makes one virtual call, so
        // apps that never provide a signal don't compile a signal read (or a Func<T> call) for every context type.
        scope.SetContext(this, new Live(value));
    }

    /// <summary>
    /// Returns the nearest provided value. Call it while building (in <c>Build()</c> or a render function), inside
    /// an effect or reactive lambda created there, or in an event handler: each looks from the scope it belongs to.
    /// </summary>
    public T Use()
    {
        if (Scope.ForLookup is { } scope && scope.TryGetContext(this, out var value))
        {
            return Read(value);
        }

        if (hasDefault)
        {
            return defaultValue;
        }

        throw new InvalidOperationException(
            $"No value provided for context '{Name}'. Call Provide in an ancestor component, and call Use while building, in an effect or in an event handler.");
    }

    /// <summary>
    /// Like <see cref="Use"/>, but returns whether an ancestor provided a value instead of throwing, like
    /// <c>Html.TryInject</c>. When nothing was provided, <paramref name="value"/> is the context's default, or
    /// <c>default(T)</c> when it has none. Works for value types too: a provided 0 returns true.
    /// <code>if (TryUse(FormGroup.Context, out var group)) group.Register(this);</code>
    /// </summary>
    public bool TryUse(out T value)
    {
        if (Scope.ForLookup is { } scope && scope.TryGetContext(this, out var provided))
        {
            value = Read(provided);
            return true;
        }

        value = defaultValue;
        return false;
    }

    private static T Read(object? value) => value is LiveContext live ? (T)live.Get()! : (T)value!;

    /// <summary>What <see cref="Provide(IReadOnlySignal{T})"/> stores: reads the signal when the context is used.</summary>
    private sealed class Live : LiveContext
    {
        private readonly IReadOnlySignal<T> signal;

        public Live(IReadOnlySignal<T> signal) => this.signal = signal;

        internal override object? Get() => signal.Value;
    }

    public override string ToString() => $"Context<{Name}>";
}

/// <summary>
/// A context value provided as a signal (see <see cref="Context{T}.Provide(IReadOnlySignal{T})"/>). Not generic, so the
/// check in <c>Use</c> costs the same type test for every context type, and only apps that provide a signal compile a read.
/// </summary>
internal abstract class LiveContext
{
    internal abstract object? Get();
}
