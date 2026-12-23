using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Caches a derived property, as a <see cref="Computed{T}"/> does: its value is worked out once per change of what it
/// reads and shared by every reader, and readers re-run only when the result differs.
/// </summary>
/// <remarks>
/// <para>
/// Declare the property <c>partial</c> with no body and put the formula in a method named <c>Compute</c> plus the
/// property's name, since a generator can't change code you wrote: <c>[Computed] public partial int DoneCount { get; }</c>
/// and <c>private int ComputeDoneCount() =&gt; Cards.Count(c =&gt; c.Done);</c>. The type must be a <c>partial</c> class.
/// </para>
/// <para>
/// In a component the cache belongs to the component: it is disposed with it, so a <c>[Computed]</c> that reads a
/// longer-lived signal (an app store, a context value) doesn't keep the component alive after it is removed. Read before
/// the component is built or after it is removed, the property works out its formula on each read, as a plain
/// expression property does. In another class the cache lives as long as the object.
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
