using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Generates a reactive copy of a plain type the app can't make reactive itself: a DTO from a package, an API client,
/// or a contracts project shared with the server. The view gets a reactive property for each public property of the
/// source, <c>From(source)</c>, <c>Apply(source)</c> (writes only what differs, so a refresh re-renders only what
/// changed), <c>ToDto()</c>, and change tracking: <c>IsDirty</c>, <c>ChangedMembers</c>, <c>AcceptChanges()</c> and
/// <c>RevertChanges()</c>.
/// </summary>
/// <example>
/// <code>
/// [ReactiveView(typeof(OrderDto))]
/// public partial class OrderView;
///
/// var order = OrderView.From(await api.GetOrderAsync(id));
/// order.Status = "shipped";            // tracked, like any [Reactive] property
/// await api.SaveAsync(order.ToDto());
/// order.AcceptChanges();
/// </code>
/// </example>
/// <remarks>
/// A property whose type has a view of its own (another <c>[ReactiveView]</c> in the same project) holds that view;
/// a list or array of such a type becomes a <see cref="SignalList{T}"/> of views, and a dictionary a
/// <see cref="SignalDictionary{TKey, TValue}"/>. Other lists and dictionaries hold the source's items. Copying is
/// bounded in depth, so a cyclic object graph fails with an exception instead of recursing forever. The attribute is
/// only read at compile time and is not kept in the compiled app.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class ReactiveViewAttribute : Attribute
{
    public ReactiveViewAttribute(Type source) => Source = source;

    /// <summary>The type the view copies.</summary>
    public Type Source { get; }
}
