using NetWasm.UI;
using static NetWasm.UI.Html;

namespace MinimalCounter;

public sealed class RoutedApp : Component
{
    protected override Node Build() =>
        Div(
            Link("/", "Counter"),
            Link("/about", "About"),
            Routes(
                () => P("Not found"),
                Route("/", () => new CounterApp().Render()),
                Route("/about", () => P("About"))));
}
