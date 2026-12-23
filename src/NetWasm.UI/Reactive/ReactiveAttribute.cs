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
/// <para>
/// On a <c>partial</c> class, every <c>partial</c> property of it is reactive, as if each had <c>[Reactive]</c>,
/// unless it is marked <see cref="NotReactiveAttribute"/> or <see cref="ComputedAttribute"/>. A property typed
/// <see cref="SignalList{T}"/> or <see cref="SignalDictionary{TKey, TValue}"/> gets one created behind it, so adding,
/// removing and setting items is seen too; another collection type that can change in place (<c>List&lt;T&gt;</c>,
/// <c>IList&lt;T&gt;</c>, an array …) is warning <c>NWUI021</c>. Classes only: not on records, whose value equality the
/// signals would break, nor structs, whose copies would share them (error <c>NWUI020</c>).
/// </para>
/// <para>The attribute is only read at compile time and is not kept in the compiled app.</para>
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
