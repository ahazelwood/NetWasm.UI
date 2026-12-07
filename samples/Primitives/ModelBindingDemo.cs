using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;
using static NetWasm.UI.Primitives.FileEvents;

namespace Primitives;

/// <summary>Binders that take a <see cref="Model{T}"/>, built in C#: a select, a multiple select, text with Trim and contenteditable; and drop zones for files.</summary>
public sealed class ModelBindingDemo : Component
{
    private static readonly IReadOnlyList<Fruit> Fruits =
        new[] { new Fruit("Apple", "🍎"), new Fruit("Banana", "🍌"), new Fruit("Cherry", "🍒") };

    private readonly Signal<Fruit> favourite = new(Fruits[1]);
    private readonly Signal<IReadOnlyList<Fruit>> basket = new(new[] { Fruits[0], Fruits[2] });
    private readonly Signal<string> name = new("");
    private readonly Signal<string> late = new("Kiwi");
    private readonly Signal<IReadOnlyList<string>> lateOptions = new(System.Array.Empty<string>());
    private readonly Signal<string> note = new("Hello");
    private readonly Signal<string> item = new("Milk");
    private readonly Signal<string> datum = new("Seven");
    private readonly Signal<string> caption = new("Save");
    private readonly Signal<string> rich = new("One");
    private readonly Signal<string> quote = new("Said");
    private readonly Signal<string> draft = new("");
    private readonly Signal<string> dropped = new("");
    private readonly Signal<bool> over = new(false);
    private readonly Signal<string> droppedSmall = new("");
    private readonly Signal<string> zoned = new("");
    private int batches;

    protected override Node Build()
    {
        // The select's binding comes before its options on purpose: its value is applied again when they arrive.
        return Section(Id("model-demo"),
            H2("Model binding"),
            Html.Select(Id("favourite"), Spread(BindSelect<Fruit>(favourite, () => Fruits, f => f.Name)),
                Each(() => Fruits, f => f.Name, f => Option(Value(f.Name), f.Emoji + " " + f.Name))),
            Span(Id("favourite-picked"), Text(() => favourite.Value.Name)),
            // Its options come in a later update than its value, when the button is clicked.
            Html.Select(Id("late"), Spread(BindSelect<string>(late, () => lateOptions.Value, s => s)),
                Each(() => lateOptions.Value, s => s, s => Option(Value(s), s))),
            Button(Id("late-add"), Type("button"), "Add options",
                OnClick(() => lateOptions.Value = new[] { "Apple", "Kiwi", "Plum" })),
            Html.Select(Id("basket"), Spread(BindMultiple<Fruit>(basket, () => Fruits, f => f.Name)),
                Each(() => Fruits, f => f.Name, f => Option(Value(f.Name), f.Name))),
            Span(Id("basket-picked"), Text(() => string.Join(",", Names(basket.Value)))),
            Button(Id("basket-clear"), Type("button"), "Clear", OnClick(() => basket.Value = System.Array.Empty<Fruit>())),
            Input(Id("trimmed"), Spread(Bind(((Model<string>)name).Modify(Trim())))),
            Span(Id("trimmed-value"), Text(() => "[" + name.Value + "]")),
            Div(Id("editable"), Attr("contenteditable", "plaintext-only"), Spread(BindText(note))),
            Span(Id("editable-value"), Text(() => Lines(note.Value))),
            Button(Id("editable-reset"), Type("button"), "Reset", OnClick(() => note.Value = "Reset")),
            // Elements with a value property of their own: the binder still reads their text.
            Ul(Li(Id("editable-li"), Attr("contenteditable", "true"), Spread(BindText(item)))),
            Span(Id("editable-li-value"), Text(() => item.Value)),
            El("data", Id("editable-data"), Attr("value", "7"), Attr("contenteditable", "true"), Spread(BindText(datum))),
            Span(Id("editable-data-value"), Text(() => datum.Value)),
            Button(Id("editable-button"), Type("button"), Attr("value", "v"), Attr("contenteditable", "true"), Spread(BindText(caption))),
            Span(Id("editable-button-value"), Text(() => caption.Value)),
            // contenteditable="true": a new line is a <div> or <br>, which the binder reads as \n.
            Div(Id("editable-rich"), Attr("contenteditable", "true"), Spread(BindText(rich))),
            Span(Id("editable-rich-value"), Text(() => Lines(rich.Value))),
            Button(Id("editable-rich-reset"), Type("button"), "Two lines", OnClick(() => rich.Value = "First\nSecond")),
            El("blockquote", Id("editable-quote"), Attr("contenteditable", "true"), Spread(BindText(quote))),
            Span(Id("editable-quote-value"), Text(() => Lines(quote.Value))),
            // An async After that fails once the handler has returned; this page has no ErrorBoundary or App.OnError.
            Input(Id("failing-save"), Spread(Bind(draft, new BindOptions { AfterAsync = FailToSave }))),
            // A drop zone for files, also taking pasted files; "over" styles it while files are dragged over it.
            Div(Id("drop-zone"), Attr("tabindex", "0"), Attr("data-over", () => over.Value ? "true" : "false"),
                Spread(OnDropFiles(files => dropped.Value = "dropped " + Describe(files), over)),
                Spread(OnPasteFiles(files => dropped.Value = "pasted " + Describe(files))),
                "Drop or paste files here"),
            Span(Id("drop-zone-files"), Text(() => dropped.Value)),
            // A drop zone that reads at most two files from dropped folders, and says when there were more.
            Div(Id("drop-zone-small"), Spread(OnDropFiles(files => droppedSmall.Value = Describe(files), null,
                tooMany: () => droppedSmall.Value += " (too many)", maxFiles: 2)), "Drop a folder of up to two files"),
            Span(Id("drop-zone-small-files"), Text(() => droppedSmall.Value)),
            // The DropZone primitive: a drop area with a button that opens the file picker. Each batch is counted, so
            // picking the same file twice shows that the picker takes it again.
            new DropZone
            {
                Attributes = new Content[] { Id("dropzone") },
                Accept = ".txt",
                MaxFiles = 2,
                OnFiles = files => zoned.Value = ++batches + " " + Describe(files),
                OnTooMany = () => zoned.Value += " (too many)",
                ChildContent = new Slot(() => Text("Drop up to two text files, or ")),
            },
            Span(Id("dropzone-files"), Text(() => zoned.Value)));
    }

    // Line breaks as \n, so a test can read them from the page.
    private static string Lines(string? text) => (text ?? "").Replace("\n", "\\n");

    private static async System.Threading.Tasks.Task FailToSave()
    {
        await System.Threading.Tasks.Task.Yield();
        throw new System.InvalidOperationException("Saving the draft failed");
    }

    private static string Describe(IReadOnlyList<BrowserFile> files)
    {
        var parts = new List<string>();
        foreach (var f in files)
        {
            // RelativePath is the name for a file on its own, and "folder/…/name" for a file of a dropped folder.
            parts.Add(f.RelativePath + ":" + f.Size);
        }

        return string.Join(",", parts);
    }

    // A value modifier is plain C#: a static method returning a ModelModifier<T>.
    private static ModelModifier<string> Trim() => new(static v => v.Trim());

    private static IEnumerable<string> Names(IReadOnlyList<Fruit> fruits)
    {
        foreach (var f in fruits)
        {
            yield return f.Name;
        }
    }
}
