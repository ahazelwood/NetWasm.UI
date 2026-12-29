using System.Collections.Generic;
using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace NetWasmBench;

/// <summary>
/// The app of ScalingBench: the cases' view, a text area whose text is shown as it is typed, and pages of rows to
/// navigate between. ScalingDriver renders a page of rows on the server, for the app to hydrate.
/// </summary>
public sealed class ScalingApp : Component
{
    private readonly Signal<string> typed = new("");

    protected override Node Build() => Div(
        Nav(Link("/", Id("to-start"), "Start"), Link("/rows/1000", Id("to-1000"), "1,000 rows"), Link("/rows/10000", Id("to-10000"), "10,000 rows")),
        Routes(
            Route("/", ScalingCases.View),
            Route("/text", () => Div(Textarea(Bind(typed)), Span(Id("length"), Text(() => Number(typed.Value.Length))))),
            Route("/rows/{n}", p => Rows(int.Parse(p.Get("n")!, CultureInfo.InvariantCulture)))));

    private static Node Rows(int n)
    {
        var picked = new Signal<int>(-1);
        var ids = new int[n];
        for (var i = 0; i < n; i++)
        {
            ids[i] = i;
        }

        var shown = new Signal<IReadOnlyList<int>>(ids);
        return Section(
            H1(Number(n) + " rows"),
            P(Id("picked"), Text(() => Number(picked.Value))),
            Ul(Id("rows"), Each(shown, id => id, id => Li(
                Class(() => picked.Value == id ? "picked" : ""),
                Button(Type("button"), OnClick(() => picked.Value = id), "Row " + Number(id))))));
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
