using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests.Templates;

/// <summary>A generic C# component with a reactive list prop: a template infers T from <c>Items="@…"</c>.</summary>
public sealed class Pills<T> : Component
    where T : notnull
{
    public Prop<IReadOnlyList<T>> Items { get; set; } = Array.Empty<T>();

    public string Separator { get; set; } = ",";

    protected override Node Build() =>
        Span(Class("pills"), Text(() => string.Join(Separator, Items.Value)));
}
