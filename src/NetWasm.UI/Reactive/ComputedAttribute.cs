using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Caches a derived property, as a <see cref="Computed{T}"/> does: its value is worked out once per change of what it
/// reads and shared by every reader, and readers re-run only when the result differs.
/// </summary>
/// <remarks>
/// <para>
/// In a <c>.nwui</c> <c>@code</c> block (the component, or a class declared there) write the property as usual:
/// <c>[Computed] public int DoneCount =&gt; Cards.Count(c =&gt; c.Done);</c>. In a C# file, where a generator can't
/// change code you wrote, declare it <c>partial</c> with no body and put the formula in a method named
/// <c>Compute</c> plus the property's name: <c>[Computed] public partial int DoneCount { get; }</c> and
/// <c>private int ComputeDoneCount() =&gt; Cards.Count(c =&gt; c.Done);</c>.
/// </para>
/// <para>
/// A plain expression property (<c>public int DoneCount =&gt; …</c>) is already reactive, recomputed on each read;
/// <c>[Computed]</c> is for a value that is costly or read in many places. The attribute is only read at compile
/// time and is not kept in the compiled app.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class ComputedAttribute : Attribute
{
}
