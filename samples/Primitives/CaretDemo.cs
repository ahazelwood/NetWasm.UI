using System.Text;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Working with the caret (<see cref="Element.GetSelectionRange"/>, <see cref="Element.SetSelectionRange"/>): chips that
/// Backspace removes only from the start of the field, and a field that groups digits without losing the caret. Also the
/// selection of the page's own text (<see cref="Element.GetTextSelection"/>, <see cref="SelectedText"/>). The buttons write what they read into a log the E2E tests read.
/// </summary>
public sealed class CaretDemo : Component
{
    private readonly Signal<string> log = new("");
    private readonly Signal<string> chips = new("red,green");
    private readonly Signal<string> query = new("");
    private readonly Signal<string> card = new("");

    private Element chipInput = null!;
    private Element cardInput = null!;

    protected override Node Build()
    {
        var number = Input(Id("sel-number"), Type("number"), Attr("value", "42"), Attr("aria-label", "A number"));
        var notes = Textarea(Id("sel-notes"), Attr("aria-label", "Notes"));
        var label = Span(Id("sel-chips"), Text(() => chips.Value));
        var quote = P(Id("sel-quote"), "Select ", new Element("b", "any part"), " of this.");
        var next = P(Id("sel-next"), "The next paragraph.");
        var editor = Div(Id("sel-editor"), Attr("contenteditable", "true"), Attr("role", "textbox"), Attr("aria-label", "Editor"), "edit me");
        return Section(Id("caret-demo"),
            H2("Caret and selection"),
            label,
            chipInput = Input(Id("sel-chip-input"), Attr("aria-label", "Add a color"),
                Value(() => query.Value), OnInput(e => query.Value = e.Value), OnKeyDown(OnChipKey)),
            cardInput = Input(Id("sel-card"), Attr("aria-label", "Card number"), Attr("inputmode", "numeric"),
                Value(() => card.Value), OnInput(OnCard)),
            number,
            notes,
            Button(Id("sel-read"), Type("button"), "Read the selections", OnClick(() =>
                Log($"number={Show(number)} notes={Show(notes)} span={Show(label)}"))),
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
            Button(Id("sel-turn"), Type("button"), "Turn the notes' selection around", OnClick(() =>
            {
                if (notes.GetSelectionRange() is { } range)
                {
                    notes.SetSelectionRange(new SelectionRange(range.Start, range.End, !range.IsBackward));
                }
            })),
            quote,
            next,
            editor,
            Button(Id("sel-text-read"), Type("button"), "Read the text selection", OnClick(() =>
                Log($"quote={Show(quote.GetTextSelection())} next={Show(next.GetTextSelection())} editor={Show(editor.GetTextSelection())} text=[{SelectedText()}]"))),
            Button(Id("sel-text-set"), Type("button"), "Select in the quote", OnClick(() => quote.SetTextSelection(new SelectionRange(4, 10, isBackward: true)))),
            Button(Id("sel-editor-end"), Type("button"), "Caret to the end of the editor", OnClick(() =>
            {
                editor.Focus();
                editor.SetTextSelection(999, 999);
            })),
            Pre(Id("caret-log"), Text(() => log.Value)));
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

    private static string Show(Element element) => Show(element.GetSelectionRange());

    private static string Show(SelectionRange? selection) =>
        selection is { } range ? range.Start + "-" + range.End + (range.IsBackward ? "<" : "") : "none";

    private void Log(string line) => log.Value += line + "\n";
}
