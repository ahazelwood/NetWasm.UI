using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// A [Computed] property on a child component: the page shows it, and "Change and read" changes what it reads and then
/// reads it twice, showing both values and how many times the formula ran for the two reads. "Remove" takes the child
/// off the page, which disposes its cache; a read after that still gives the current value.
/// </summary>
public sealed partial class ComputedDemo : Component
{
    private readonly Signal<int> source = new(1);
    private readonly Signal<bool> shown = new(true);
    private readonly Signal<string> readout = new("");
    private readonly Doubler doubler;

    public ComputedDemo() => doubler = new Doubler(source);

    protected override Node Build() =>
        Section(Id("computed-demo"),
            H2("Computed properties"),
            Div(When(() => shown.Value, () => Div(doubler), () => P(Id("computed-removed"), "Removed"))),
            Button(Id("computed-change-read"), Type("button"), "Change and read", OnClick(ChangeAndRead)),
            Button(Id("computed-remove"), Type("button"), "Remove", OnClick(() => shown.Value = false)),
            P("Two reads, then formula runs: ", Span(Id("computed-readout"), Text(() => readout.Value))));

    private void ChangeAndRead()
    {
        source.Value++;
        var before = doubler.Runs;
        var first = doubler.Doubled;
        var second = doubler.Doubled;
        readout.Value = first.ToString(CultureInfo.InvariantCulture) + " " + second.ToString(CultureInfo.InvariantCulture) + " "
            + (doubler.Runs - before).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Twice the source, cached in the component it is on.</summary>
    private sealed partial class Doubler(Signal<int> source) : Component
    {
        public int Runs { get; private set; }

        [Computed] public partial int Doubled { get; }

        private int ComputeDoubled()
        {
            Runs++;
            return source.Value * 2;
        }

        protected override Node Build() => P("Doubled: ", Span(Id("computed-shown"), Text(() => Doubled.ToString(CultureInfo.InvariantCulture))));
    }
}
