using System.Globalization;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests.Templates;

/// <summary>
/// A generic <see cref="ModelEditor"/>: a parent's <c>@bind-Value</c> both fixes <typeparamref name="TValue"/> and
/// passes the value, so an inferred tag must hand it a <see cref="Model{T}"/>. Shows the type it was made with.
/// </summary>
public sealed class GModelEditor<TValue> : Component
{
    public Model<TValue> Value { get; set; }

    protected override Node Build() =>
        Span(
            Input(Attr("class", "g-model-editor"), Spread(Bind(Value.Map(
                v => System.Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty,
                s => (TValue)System.Convert.ChangeType(s, typeof(TValue), CultureInfo.InvariantCulture))))),
            Span(Class("g-model-type"), Text(typeof(TValue).Name)));
}
