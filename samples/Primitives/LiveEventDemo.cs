using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Handlers that act on the live event (<see cref="DomEvent.PreventDefault"/> and the members that read it): a drop
/// zone that takes only its own type, a field that takes a paste only when it uses it, a scroll position, a field
/// whose Enter is its own, and an event kept past its handler. Each handler writes what it saw into a log the E2E
/// tests read.
/// </summary>
public sealed class LiveEventDemo : Component
{
    // The custom type the drop zone takes; text and links dragged in from elsewhere keep their default.
    private const string RowType = "application/x-row";

    private readonly Signal<string> log = new("");
    private DomEvent kept;

    protected override Node Build()
    {
        return Section(Id("live-demo"),
            H2("Live event"),
            Input(Id("live-check"), Type("checkbox"), On("click", OnCheck)),
            Button(Id("live-kept"), Type("button"), "Use the kept event", On("click", _ => Log("kept=" + Late()))),
            Textarea(Id("live-paste"), On("paste", OnPaste)),
            Div(Id("live-drop"), On("dragover", OnDragOver), On("drop", OnDrop), "Drop rows here"),
            Div(Id("live-scroll"), Style("height:60px;overflow:auto"), On("scroll", OnScroll),
                Div(Style("height:300px"), "Tall")),
            Input(Id("live-key"), On("keydown", OnKey)),
            Button(Id("live-after"), Type("button"), "After the field"),
            Pre(Id("live-log"), Text(() => log.Value)));
    }

    private void Log(string line) => log.Value += line + "\n";

    private void OnCheck(DomEvent e)
    {
        kept = e;
        Log("check prevented=" + e.PreventDefault());
    }

    // A copy kept past its handler can't act on a later event: false in Release, a throw in a Debug build.
    private string Late()
    {
        try
        {
            return kept.PreventDefault().ToString();
        }
        catch (System.InvalidOperationException)
        {
            return "threw";
        }
    }

    // Takes the paste only when it starts with "x"; anything else is pasted by the browser as usual.
    private void OnPaste(DomEvent e)
    {
        var text = e.ClipboardText;
        var prevented = text.StartsWith("x", System.StringComparison.Ordinal) && e.PreventDefault();
        Log($"paste text={text} first2={e.ReadClipboardText(2)} trusted={e.IsTrusted} prevented={prevented}");
    }

    private void OnDragOver(DomEvent e)
    {
        var types = e.DataTransferTypes;
        var prevented = Contains(types, RowType) && e.PreventDefault();
        Log("dragover types=" + string.Join(",", types) + " prevented=" + prevented);
    }

    private void OnDrop(DomEvent e)
    {
        var prevented = e.PreventDefault();
        Log("drop text=" + e.DataTransferText + " prevented=" + prevented);
    }

    private void OnScroll(DomEvent e)
    {
        var s = e.TargetScroll;
        Log($"scroll top={s.Top} height={s.Height} client={s.ClientHeight}");
    }

    // Enter is this field's own; Tab, Escape and the rest keep their default actions.
    private void OnKey(DomEvent e) =>
        Log($"key key={e.Key} code={e.Code} prevented={e.Key == "Enter" && e.PreventDefault()}");

    // IReadOnlyList has no Contains of its own, and one loop is cheaper in Wasm than bringing in LINQ for one call.
    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
            {
                return true;
            }
        }

        return false;
    }
}
