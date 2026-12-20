using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI;
using NetWasm.UI.Browser;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Widgets;

public static partial class Program
{
    private static NetWasmApplication? app;

    /// <summary>Mounts a counter widget directly into the root the page gave this instance's DOM host.</summary>
    [JSExport("start")]
    public static void Start(string label)
    {
        app = NetWasmApp.CreateBuilder().Build();
        app.Mount(new CounterWidget(label), "");
    }

    [JSExport("stop")]
    public static void Stop() => app?.Stop();
}

public sealed class CounterWidget(string label) : Component
{
    private readonly Signal<int> count = new(0);

    protected override Node Build() =>
        Div(Class("widget"),
            Span(Class("label"), label),
            Span(Class("count"), Text(() => count.Value.ToString())),
            Button(Class("inc"), "+1", OnClick(() => count.Value++)));
}
