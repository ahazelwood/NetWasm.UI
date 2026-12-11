using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests.Templates;

/// <summary>
/// A component that edits a value it doesn't own: it declares a <see cref="Model{T}"/>, and a parent binds it with
/// <c>@bind-Value</c> to a signal or to any assignable value.
/// </summary>
public sealed class ModelEditor : Component
{
    public Model<string> Value { get; set; }

    protected override Node Build() => Input(Attr("class", "model-editor"), Spread(Bind(Value)));
}
