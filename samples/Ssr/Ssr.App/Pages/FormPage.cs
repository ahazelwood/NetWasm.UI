using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace Ssr.App.Pages;

/// <summary>
/// Bound form controls. The server writes their values into the HTML (the selected options, the checked box, the
/// editable text), and the browser app keeps them when it hydrates: the controls stay bound both ways.
/// </summary>
public sealed class FormPage : Component
{
    public enum Size
    {
        Small,
        Medium,
        Large,
    }

    private readonly Signal<string> name = new("Ada");
    private readonly Signal<bool> subscribe = new(true);
    private readonly Signal<Size> size = new(Size.Large);
    private readonly Signal<IReadOnlyList<string>> toppings = new(new[] { "cheese", "olives" });
    private readonly Signal<string> note = new("first line\nsecond line");
    private readonly Signal<BrowserFile?> photo = new(null);
    private readonly Signal<string> edits = new("");

    protected override Node Build() =>
        Section(
            H1("Form"),
            P("The values come from the server; the controls are bound once the app has hydrated."),
            Label("Name ", Input(Id("name"), Spread(Bind(name)))),
            Label(Input(Id("subscribe"), Attr("type", "checkbox"), Spread(Bind(subscribe))), " Subscribe"),
            Select(Id("size"), Spread(BindSelect<Size>(size)),
                Option(Attr("value", "Small"), "Small"),
                Option(Attr("value", "Medium"), "Medium"),
                Option(Attr("value", "Large"), "Large")),
            Select(Id("toppings"), Attr("multiple", ""), Spread(BindMultiple(toppings)),
                Option(Attr("value", "cheese"), "Cheese"),
                Option(Attr("value", "ham"), "Ham"),
                Option(Attr("value", "olives"), "Olives")),
            Div(Id("note"), Attr("contenteditable", ""), Spread(BindText(note))),
            Label("Photo ", Input(Id("photo"), Attr("type", "file"), Spread(BindFile(photo)))),
            P(Id("photo-name"), Text(() => photo.Value?.Name ?? "none")),
            P(Id("echo"), Text(() =>
                $"{name.Value}|{subscribe.Value}|{size.Value}|{string.Join(",", toppings.Value)}|{note.Value.Replace("\n", "/")}")),
            // Not bound: each lists its events, so an event that no edit caused shows.
            Unbound("checkbox"),
            Unbound("radio"),
            Unbound("range"),
            Unbound("color"),
            P(Id("edits"), Text(() => edits.Value)));

    private Element Unbound(string type) =>
        Input(Id("own-" + type), Attr("type", type), Attr("aria-label", type),
            OnInput(e => edits.Value += $"{type} input {e.Value};"),
            OnChange(e => edits.Value += $"{type} change {e.Value};"));
}
