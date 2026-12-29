using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// On a method in a template's <c>@code</c>: runs it when the component is built, and again whenever a reactive value it
/// read changes, as <c>new Effect(Method)</c> in <c>OnInit</c> does.
/// </summary>
/// <remarks>
/// The method takes no parameters and returns nothing. It first runs right after <c>OnInit</c>, before the elements
/// exist, and stops with the component. To run code only when one value changes, see <see cref="WatchAttribute"/>. The
/// attribute is only read at compile time and is not kept in the compiled app.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class EffectAttribute : Attribute
{
}
