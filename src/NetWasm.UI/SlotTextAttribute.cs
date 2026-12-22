using System;

namespace NetWasm.UI;

/// <summary>
/// Marks a <see cref="Slot"/> property whose <see cref="Slot.Text"/> the component reads. For such a property, a
/// template passes content that is only text as <see cref="Slot(string)"/>
/// (<c>&lt;SelectItem Value="fr"&gt;France&lt;/SelectItem&gt;</c>), so the component has the text while building and on
/// the server. Other slots keep the lambda form, so apps whose components don't read the text compile as before.
/// </summary>
/// <example>
/// <code>
/// public sealed class Option : Component
/// {
///     [SlotText] public Slot? ChildContent { get; set; }
///
///     protected override Node Build() => Span(ChildContent?.Text ?? "…");
/// }
/// </code>
/// </example>
/// <remarks>
/// The template generator reads it from this project's components and from referenced libraries, so unlike
/// <see cref="Reactive.ReactiveAttribute"/> it stays in the compiled library.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class SlotTextAttribute : Attribute
{
}
