using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive.Models;

/// <summary>
/// Generates an edit model: a reactive, editable copy of a plain type the app can't make reactive itself (a DTO from
/// an API client, or a contracts project shared with the server). The edit model gets a reactive property for each
/// public property of the source, <c>From(source)</c>, <c>Apply(source)</c> (writes only what differs, so a refresh
/// re-renders only what changed), <c>ToDto()</c>, and change tracking: <c>IsDirty</c>, <c>ChangedMembers</c>,
/// <c>AcceptChanges()</c> and <c>RevertChanges()</c>.
/// </summary>
/// <example>
/// <code>
/// [EditModel(typeof(OrderDto))]
/// public partial class OrderEdit;
///
/// var order = OrderEdit.From(await api.GetOrderAsync(id));
/// order.Status = "shipped";            // tracked, like any [Reactive] property
/// await api.SaveAsync(order.ToDto());
/// order.AcceptChanges();
/// </code>
/// </example>
/// <remarks>
/// <para>
/// The edit model must be a <c>partial</c> class (not a record: its signals would break a record's value equality).
/// A property whose type has an edit model of its own (another <c>[EditModel]</c> in the same project) holds that edit
/// model; a list or array of such a type becomes a <see cref="SignalList{T}"/> of them, and a dictionary a
/// <see cref="SignalDictionary{TKey, TValue}"/>. Other lists and dictionaries hold the source's items. Copying is
/// bounded in depth, so a cyclic object graph fails with an exception instead of recursing forever.
/// </para>
/// <para>
/// With model binding on, a template binds an edit model's properties like any other (<c>@bind="order.Status"</c>):
/// the attribute is marked <see cref="MirrorsPropertiesAttribute"/>. Each value property also has its signal as
/// <c>StatusSignal</c>. The attribute is only read at compile time and is not kept in the compiled app.
/// </para>
/// </remarks>
[MirrorsProperties]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class EditModelAttribute : Attribute
{
    public EditModelAttribute(Type source) => Source = source;

    /// <summary>The type the edit model copies.</summary>
    public Type Source { get; }
}
