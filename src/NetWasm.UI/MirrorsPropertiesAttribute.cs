using System;

namespace NetWasm.UI;

/// <summary>
/// Put on an attribute class whose first constructor argument is a <see cref="Type"/>: it says that a source generator
/// gives each class carrying that attribute a settable property for each public property of that type, with the same
/// name. With model binding on, a template binds such a property as a property (<c>@bind="edit.Title"</c>), as it binds
/// one declared by hand. Without this, the template generator, which can't see another generator's output, wouldn't
/// know the property's type.
/// </summary>
/// <example>
/// <code>
/// [MirrorsProperties]
/// [AttributeUsage(AttributeTargets.Class)]
/// public sealed class EditModelAttribute(Type source) : Attribute
/// {
///     public Type Source { get; } = source;
/// }
/// </code>
/// </example>
/// <remarks>
/// <para>
/// The property's type is taken from the type named by the attribute, and a chain (<c>edit.Customer.Name</c>) follows
/// it through that type's properties, so a generator that mirrors a nested type with another class of its own still
/// binds. A member the type doesn't have (a generated <c>TitleSignal</c>, say) is passed to the binder as it is.
/// </para>
/// <para>
/// The template generator reads it from the attribute class's metadata, so unlike
/// <see cref="Reactive.ReactiveAttribute"/> it stays in the library that declares the attribute class. Apps that use no
/// such attribute keep none of it.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class MirrorsPropertiesAttribute : Attribute
{
}
