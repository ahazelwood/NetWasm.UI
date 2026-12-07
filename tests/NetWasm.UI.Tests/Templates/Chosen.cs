using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests.Templates;

/// <summary>
/// A generic C# component whose only inferring property is an <c>init</c>-only <c>Prop&lt;T&gt;</c>: an inferred tag
/// given a signal must infer <c>T</c> as the signal's value type, and must set it in the generated method.
/// </summary>
public sealed class Chosen<T> : Component
{
    public Prop<T> Value { get; init; }

    public string Label { get; set; } = string.Empty;

    protected override Node Build() =>
        Span(Class("chosen"), Text(() => Label + typeof(T).Name + "=" + Value.Value));
}
