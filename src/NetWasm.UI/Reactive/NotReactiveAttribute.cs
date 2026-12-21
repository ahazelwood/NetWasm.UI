using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Leaves one <c>partial</c> property of a <c>[Reactive]</c> class out: the generator gives it a plain field, so
/// reading it is not tracked and writing it re-runs nothing. For state that changes often and that no binding shows
/// (a draft, a cache, a timestamp).
/// </summary>
/// <example>
/// <code>
/// [Reactive]
/// public partial class Editor
/// {
///     public partial string Text { get; set; }
///     [NotReactive] public partial string? Draft { get; set; }
/// }
/// </code>
/// </example>
/// <remarks>The attribute is only read at compile time and is not kept in the compiled app.</remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class NotReactiveAttribute : Attribute
{
}
