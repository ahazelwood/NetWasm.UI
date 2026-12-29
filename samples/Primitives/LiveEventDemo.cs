using System.Collections.Generic;
using System.Globalization;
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
/// listener, and an event queued while a batch is applied. More handlers read its position, scroll, wheel, touch and
/// key data. Each handler writes what it saw into a log the E2E tests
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
        // The page's own position, for an event whose target is the document or window rather than an element.
        OnDocument("live-page", e => Log("document " + Scrolled(e.TargetScroll)));
        OnWindow("live-page-window", e => Log("window " + Scrolled(e.TargetScroll)));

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
            // Both ways to read a scroll position in one listener; the wheel comes from the box's child, so its target
            // is not the element that scrolls.
            Div(Id("live-scroll"), Style("height:60px;width:100px;overflow:auto"),
                On("scroll", OnScroll, ListenerFlags.ScrollPosition), On("wheel", OnWheel, ListenerFlags.ScrollPosition),
                Div(Id("live-scroll-child"), Style("height:300px;width:250px"), "Tall")),
            Div(Id("live-point"), Style("height:60px;width:200px"), On("click", OnPoint), "Click for coordinates"),
            Div(Id("live-touch"), On("touchstart", OnTouch), On("touchend", OnTouch), "Touch here"),
            Input(Id("live-key"), On("keydown", OnKey)),
            // What @onkeydown:keys="Enter" of a template compiles to.
            Input(Id("live-keys"), On("keydown", TemplateRuntime.OnKeys("Enter", () => Log("keys Enter")))),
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

    // Enter is this field's own; Tab, Escape and the rest keep their default actions.
    private void OnKey(DomEvent e) =>
        Log($"key key={e.Key} code={e.Code} prevented={e.Key == "Enter" && e.PreventDefault()}");

    private void OnScroll(DomEvent e) =>
        Log($"scroll {Scrolled(e.TargetScroll)} same={e.Scroll == e.TargetScroll} prevented={e.PreventDefault()}");

    private void OnWheel(DomEvent e)
    {
        var (x, y, mode) = e.WheelDelta;
        Log($"wheel {Number(x)},{Number(y)} mode={mode} child top={Number(e.TargetScroll.Top)} box top={Number(e.Scroll!.Value.Top)}");
    }

    private void OnPoint(DomEvent e) =>
        Log($"point {Number(e.Offset.X)},{Number(e.Offset.Y)} page {Number(e.Page.X)},{Number(e.Page.Y)}");

    private void OnTouch(DomEvent e) => Log($"{e.Type} all={Points(e.Touches)} changed={Points(e.ChangedTouches)}");

    private static string Points(IReadOnlyList<TouchPoint> points)
    {
        var text = new string[points.Count];
        for (var i = 0; i < text.Length; i++)
        {
            var p = points[i];
            text[i] = $"{p.Identifier}@{Number(p.ClientX)},{Number(p.ClientY)}/{Number(p.PageX)},{Number(p.PageY)}";
        }

        return string.Join(" ", text);
    }

    private static string Scrolled(ScrollPosition at) =>
        string.Join(" ", Number(at.Left), Number(at.Top), Number(at.ScrollWidth), Number(at.ScrollHeight), Number(at.ClientWidth), Number(at.ClientHeight));

    // As JavaScript writes it, so a test can compare the text with the browser's own numbers.
    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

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
