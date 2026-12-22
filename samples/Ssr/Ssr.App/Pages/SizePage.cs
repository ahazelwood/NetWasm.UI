using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Ssr.App.Pages;

/// <summary>
/// A box whose size two handlers observe from <c>Build</c>. In the browser both observations start on the nodes the
/// client renders, and hydration has to move them to the server's node, which is the one that stays on the page.
/// </summary>
public sealed class SizePage : Component
{
    private readonly Signal<double> width = new(0);
    private readonly Signal<double> second = new(0);
    private readonly Signal<bool> both = new(true);

    protected override Node Build()
    {
        var box = Div(Id("size-box"), Style("width:200px;height:40px;background:#dde"));
        OnResize(box, rect => width.Value = rect.Width);
        return Section(
            H1("Size"),
            box,
            P("Width: ", Span(Id("width"), Text(() => Format(width.Value)))),
            P("Seen by the second handler: ", Span(Id("second-width"), Text(() => Format(second.Value)))),
            When(() => both.Value, () =>
            {
                OnResize(box, rect => second.Value = rect.Width);
                return Button(Id("stop-second"), Type("button"), OnClick(() => both.Value = false), "Stop the second handler");
            }));
    }

    private static string Format(double value) => value.ToString("0", CultureInfo.InvariantCulture);
}
