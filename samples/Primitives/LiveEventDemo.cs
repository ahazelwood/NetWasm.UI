using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Handlers that act on the live event (<see cref="DomEvent.PreventDefault"/> and the members that read it): a drop
/// zone that takes only its own type, a field that takes a paste only when it uses it, a field whose Enter is its
/// own, and the cases where the call can't cancel: an event kept past its handler, a handler that awaits, a passive
/// listener, and an event queued while a batch is applied. Each handler writes what it saw into a log the E2E tests
/// read.
/// </summary>
public sealed class LiveEventDemo : Component
{
    // The custom type the drop zone takes; text and links dragged in from elsewhere keep their default.
    private const string RowType = "application/x-row";

    private readonly Signal<string> log = new("");
    private DomEvent kept;

    protected override Node Build()
    {
        var queuedField = Input(Id("live-queued-field"), On("focus", e => Log("queued prevented=" + e.PreventDefault())));
        return Section(Id("live-demo"),
            H2("Live event"),
            Input(Id("live-check"), Type("checkbox"), On("click", OnCheck)),
            Button(Id("live-kept"), Type("button"), "Use the kept event", On("click", _ => Log("kept=" + Late(kept)))),
            Button(Id("live-await"), Type("button"), "Cancel after an await", On("click", OnAwait)),
            // A passive listener promised not to cancel: the browser ignores the call, so the box still toggles.
            Input(Id("live-passive"), Type("checkbox"),
                On("click", e => Log("passive prevented=" + e.PreventDefault()), ListenerFlags.Passive)),
            // Focusing the field happens while the click's batch is applied, so its focus event is queued.
            Input(Id("live-queue"), Type("checkbox"), On("click", _ => queuedField.Focus())),
            queuedField,
            Textarea(Id("live-paste"), On("paste", OnPaste)),
            Div(Id("live-drop"), On("dragover", OnDragOver), On("drop", OnDrop), "Drop rows here"),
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

    // The rest of an async handler runs after its dispatch ended: the call is too late there.
    private async void OnAwait(DomEvent e)
    {
        await Task.Delay(1);
        Log("await=" + Late(e));
    }

    // A copy used past its handler can't act on a later event: false in Release, a throw in a Debug build.
    private static string Late(DomEvent e)
    {
        try
        {
            return e.PreventDefault().ToString();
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
        Log($"paste text={text} first2={e.ReadClipboardText(2)} prevented={prevented}");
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

    // Enter is this field's own; Tab, Escape and the rest keep their default actions.
    private void OnKey(DomEvent e) =>
        Log($"key key={e.Key} prevented={e.Key == "Enter" && e.PreventDefault()}");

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
