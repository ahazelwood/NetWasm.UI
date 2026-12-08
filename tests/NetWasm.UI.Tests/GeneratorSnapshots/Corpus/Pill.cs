using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Snapshots;

/// <summary>Snapshot corpus: a service for <c>@inject</c>.</summary>
public interface IClock
{
    string Now { get; }
}

/// <summary>Snapshot corpus: a hand-written generic component with a reactive prop.</summary>
public sealed class Pill<TValue> : Component
{
    public TValue Value { get; set; } = default!;

    public Prop<string> Label { get; set; } = "";

    protected override Node Build() => Span(Text(() => $"{Label.Value}: {Value}"));
}
