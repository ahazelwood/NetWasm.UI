using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Backs a <c>partial</c> property with a <see cref="Signal{T}"/>. The source generator implements the property
/// (<c>get =&gt; signal.Value</c>, <c>set =&gt; signal.Value = value</c>) and adds a <c>NameSignal</c> property
/// that returns the signal itself, for APIs that take a signal (<c>Text(CountSignal)</c>, <c>Bind</c>, props).
/// </summary>
/// <example>
/// <code>
/// public partial class CounterStore
/// {
///     [Reactive(1)] public partial int Count { get; set; }
/// }
/// </code>
/// </example>
/// <remarks>
/// <para>The attribute is only read at compile time and is not kept in the compiled app.</para>
/// <para>
/// On a <c>partial</c> class or record class, every <c>partial</c> property of it is reactive, as if each had
/// <c>[Reactive]</c>, unless it is marked <see cref="NotReactiveAttribute"/>. Collection properties declared as
/// <c>IList&lt;T&gt;</c>, <c>IReadOnlyList&lt;T&gt;</c>, <c>ICollection&lt;T&gt;</c>, <c>IDictionary&lt;TKey, TValue&gt;</c>,
/// <c>IReadOnlyDictionary&lt;TKey, TValue&gt;</c>, <see cref="SignalList{T}"/> or <see cref="SignalDictionary{TKey, TValue}"/>
/// get a <see cref="SignalList{T}"/> or <see cref="SignalDictionary{TKey, TValue}"/> behind them, so adding, removing and
/// setting items is seen too. Not on structs: copies would share their signals.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class ReactiveAttribute : Attribute
{
    /// <summary>The signal starts at <c>default</c>.</summary>
    public ReactiveAttribute()
    {
    }

    /// <summary>The signal starts at <paramref name="initial"/>, a constant (number, string, bool, char or enum value).</summary>
    public ReactiveAttribute(object? initial)
    {
        Initial = initial;
    }

    /// <summary>The initial value, or <c>null</c>.</summary>
    public object? Initial { get; }
}
