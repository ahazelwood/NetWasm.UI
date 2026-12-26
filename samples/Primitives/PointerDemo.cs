using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Following one pointer (<see cref="DomEvent.PointerId"/>, <see cref="Element.SetPointerCapture"/>): a slider that keeps
/// its drag outside the track. It writes what it saw into a log the E2E tests read.
/// </summary>
public sealed class PointerDemo : Component
{
    private const int TrackWidth = 200;

    private readonly Signal<string> log = new("");
    private readonly Signal<int> position = new(0);
    private readonly Signal<bool> shown = new(true);

    // The pointer that drags, or null. Not -1 for "none": that is what an event without a pointer reports.
    private int? drag;
    private int lastPointer;
    private Element thumb = null!;

    protected override Node Build()
    {
        // The thumb can go while it is dragged. The browser then tells the document that the capture is lost, but in
        // Chromium and Firefox only if the capture had taken effect, which it does at the pointer's next event: so the
        // pointer's end counts too.
        OnDocument("lostpointercapture", EndWithoutThumb);
        OnDocument("pointerup", EndWithoutThumb);
        OnDocument("pointercancel", EndWithoutThumb);

        return Section(Id("pointer-demo"),
            H2("Pointer capture"),
            Div(Id("ptr-track"), Style($"position:relative;width:{TrackWidth}px;height:24px;background:#ddd"),
                When(() => shown.Value, Thumb)),
            new Element("output", Id("ptr-value"), Text(() => position.Value.ToString())),
            Button(Id("ptr-remove"), Type("button"), "Remove the thumb", OnClick(() => shown.Value = false)),
            Button(Id("ptr-has"), Type("button"), "Does the thumb hold it?", OnClick(() => Log("holds=" + thumb.HasPointerCapture(lastPointer)))),
            Button(Id("ptr-late"), Type("button"), "Read the pointer after an await", On("pointerdown", OnLate)),
            Button(Id("ptr-stale"), Type("button"), "Capture a pointer that is gone", OnClick(() => thumb.SetPointerCapture(lastPointer + 1000))),
            Button(Id("ptr-click"), Type("button"), "Which pointer clicked?", OnClick(e => Log("click pointer=" + (e.PointerId == -1 ? "none" : "some")))),
            Pre(Id("pointer-log"), Text(() => log.Value)));
    }

    private Element Thumb() => thumb = Div(Id("ptr-thumb"),
        Attr("role", "slider"), Attr("tabindex", "0"), Attr("aria-label", "Position"),
        Attr("aria-valuemin", "0"), Attr("aria-valuemax", TrackWidth.ToString()), Attr("aria-valuenow", () => position.Value.ToString()),
        // touch-action: a finger drags the thumb instead of scrolling the page, which would cancel the pointer.
        Style(() => $"position:absolute;left:{position.Value}px;width:24px;height:24px;background:#06c;touch-action:none"),
        On("pointerdown", e =>
        {
            if (drag is not null || e.Button != 0)
            {
                return;   // one pointer at a time: a second finger doesn't take the drag over
            }

            drag = lastPointer = e.PointerId;
            thumb.SetPointerCapture(e.PointerId);
            Log("down");
        }),
        On("pointermove", e =>
        {
            if (e.PointerId == drag)
            {
                position.Value = System.Math.Clamp(e.ClientX, 0, TrackWidth);
            }
        }),
        // However the drag ends (the pointer is lifted, cancelled, or released by Escape), this event comes.
        On("lostpointercapture", e => EndDrag(e, "thumb")),
        OnKeyDown(e =>
        {
            if (e.Key == "Escape" && drag is { } pointer)
            {
                thumb.ReleasePointerCapture(pointer);
            }
        }));

    private void EndWithoutThumb(DomEvent e)
    {
        if (!shown.Peek())
        {
            EndDrag(e, "document");
        }
    }

    private void EndDrag(DomEvent e, string at)
    {
        if (e.PointerId == drag)
        {
            drag = null;
            Log((e.Type == "lostpointercapture" ? "lost at " : "up at ") + at);
        }
    }

    private async void OnLate(DomEvent e)
    {
        await Task.Delay(1);
        try
        {
            Log("late pointer=" + e.PointerId);
        }
        catch (System.InvalidOperationException)
        {
            Log("late pointer threw");
        }
    }

    private void Log(string line) => log.Value += line + "\n";
}
