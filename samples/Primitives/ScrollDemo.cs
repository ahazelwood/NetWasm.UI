using System.Globalization;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// A scrolling box whose scroll listener gets the position with each event (ListenerFlags.ScrollPosition), and buttons
/// that scroll it in code (Element.ScrollTo, ScrollBy).
/// </summary>
public sealed class ScrollDemo : Component
{
    private readonly Signal<string> position = new("");

    protected override Node Build()
    {
        var box = Div(Id("scroll-box"), Style("height:100px;overflow:auto"),
            On("scroll", e =>
            {
                if (e.Scroll is { } at)
                {
                    position.Value = at.Top.ToString(CultureInfo.InvariantCulture) + " " + at.Remaining.ToString(CultureInfo.InvariantCulture);
                }
            }, ListenerFlags.Passive | ListenerFlags.ScrollPosition),
            Div(Style("height:1000px"), "Tall content"));

        return Section(Id("scroll-demo"),
            H2("Scrolling"),
            box,
            Button(Id("scroll-to"), "Scroll to 300", OnClick(() => box.ScrollTo(0, 300))),
            Button(Id("scroll-by"), "Scroll back 100", OnClick(() => box.ScrollBy(0, -100))),
            P("Top and what is left to scroll: ", Span(Id("scroll-position"), Text(() => position.Value))));
    }
}
