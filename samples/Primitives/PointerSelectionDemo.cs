using System.Text;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Following one pointer (<see cref="DomEvent.PointerId"/>, <see cref="Element.SetPointerCapture"/>) and working with the
/// caret (<see cref="Element.GetSelectionRange"/>, <see cref="Element.SetSelectionRange"/>): a slider that keeps its drag
/// outside the track, chips that Backspace removes only from the start of the field, and a field that groups digits
/// without losing the caret. Each part writes what it saw into a log the E2E tests read.
/// </summary>
public sealed class PointerSelectionDemo : Component
{
    private const int TrackWidth = 200;

    private readonly Signal<string> log = new("");
    private readonly Signal<int> position = new(0);
    private readonly Signal<bool> shown = new(true);
    private readonly Signal<string> chips = new("red,green");
    private readonly Signal<string> query = new("");
    private readonly Signal<string> card = new("");

    // The pointer that drags, or null. Not -1 for "none": that is what an event without a pointer reports.
    private int? drag;
    private int lastPointer;
    private Element thumb = null!;
    private Element chipInput = null!;
    private Element cardInput = null!;

    protected override Node Build()
    {
        var number = Input(Id("sel-number"), Type("number"), Attr("value", "42"));
        var notes = Textarea(Id("sel-notes"));

        // The thumb can go while it is dragged. The browser then tells the document that the capture is lost, but in
        // Chromium and Firefox only if the capture had taken effect, which it does at the pointer's next event: so the
        // pointer's end counts too.
        OnDocument("lostpointercapture", EndWithoutThumb);
        OnDocument("pointerup", EndWithoutThumb);
        OnDocument("pointercancel", EndWithoutThumb);

        return Section(Id("pointer-selection-demo"),
            H2("Pointer and caret"),
            Div(Id("ptr-track"), Style($"position:relative;width:{TrackWidth}px;height:24px;background:#ddd"),
                When(() => shown.Value, Thumb)),
            new Element("output", Id("ptr-value"), Text(() => position.Value.ToString())),
            Button(Id("ptr-remove"), Type("button"), "Remove the thumb", OnClick(() => shown.Value = false)),
            Button(Id("ptr-late"), Type("button"), "Read the pointer after an await", On("pointerdown", OnLate)),
            Button(Id("ptr-stale"), Type("button"), "Capture a pointer that is gone", OnClick(() => thumb.SetPointerCapture(lastPointer + 1000))),
            Button(Id("ptr-click"), Type("button"), "Which pointer clicked?", OnClick(e => Log("click pointer=" + (e.PointerId == -1 ? "none" : "some")))),

            Span(Id("sel-chips"), Text(() => chips.Value)),
            chipInput = Input(Id("sel-chip-input"), Attr("aria-label", "Add a color"),
                Value(() => query.Value), OnInput(e => query.Value = e.Value), OnKeyDown(OnChipKey)),
            cardInput = Input(Id("sel-card"), Attr("aria-label", "Card number"), Attr("inputmode", "numeric"),
                Value(() => card.Value), OnInput(OnCard)),
            number,
            notes,
            Button(Id("sel-read"), Type("button"), "Read the selections", OnClick(() =>
                Log($"number={Show(number)} notes={Show(notes)} button={Show(thumb)}"))),
            Button(Id("sel-read-late"), Type("button"), "Read after an await", OnClick(async () =>
            {
                await Task.Delay(1);
                Log("late notes=" + Show(notes));   // the element's selection, not the event's: any time is fine
            })),
            Button(Id("sel-set-number"), Type("button"), "Select in the number field", OnClick(() =>
            {
                number.SetSelectionRange(0, 1);
                Log("set number");
            })),
            Button(Id("sel-set-notes"), Type("button"), "Select in the notes", OnClick(() => notes.SetSelectionRange(2, 999))),
            Pre(Id("pointer-selection-log"), Text(() => log.Value)));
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

    // Keydown comes before the key acts, so this is the caret the user pressed Backspace at. With text after the caret,
    // or a selection to delete, Backspace belongs to the field.
    private void OnChipKey(DomEvent e)
    {
        if (e.Key == "Backspace" && chipInput.GetSelectionRange() is { Start: 0, End: 0 })
        {
            var cut = chips.Value.LastIndexOf(',');
            chips.Value = cut < 0 ? "" : chips.Value.Substring(0, cut);
        }
    }

    // Digits in groups of four, with the caret kept after the same digit.
    private void OnCard(DomEvent e)
    {
        var caret = cardInput.GetSelectionRange()?.Start ?? e.Value.Length;
        var text = new StringBuilder();
        var at = 0;
        var digits = 0;
        for (var i = 0; i < e.Value.Length; i++)
        {
            if (char.IsAsciiDigit(e.Value[i]))
            {
                if (digits > 0 && digits % 4 == 0)
                {
                    text.Append(' ');
                }

                digits++;
                text.Append(e.Value[i]);
                if (i < caret)
                {
                    at = text.Length;
                }
            }
        }

        // First what the field holds now: when a letter was typed, the formatted text is what the signal had already, and
        // without a change nothing would take the letter out of the field again.
        card.Value = e.Value;
        card.Value = text.ToString();

        // Once the new value is in the field, which moves the caret to the end.
        Scheduler.AfterFlush(() => cardInput.SetSelectionRange(at, at));
    }

    private static string Show(Element element) =>
        element.GetSelectionRange() is { } range ? range.Start + "-" + range.End : "none";

    private void Log(string line) => log.Value += line + "\n";
}
