using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// What an event hit (<see cref="DomEvent.TargetMatches"/>, <see cref="DomEvent.TargetAttribute"/>): a card whose
/// controls don't start a drag, and one listener for a table's rows. And the Caps Lock hint of a password field
/// (<see cref="DomEvent.CapsLock"/>). The logs are what the E2E tests read.
/// </summary>
public sealed class TargetDemo : Component
{
    // Static markup, as a .nwui file compiles to: its elements have no id in .NET, so TargetId is 0 for them.
    private static readonly Template CardContent = new(
        "<div><p id=\"target-text\">Drag me</p>" +
        "<button id=\"target-button\" type=\"button\"><b id=\"target-label\">Not a drag</b></button>" +
        "<div class=\"card\"><i id=\"target-inner\">Inner card</i></div></div>");

    private static readonly Template Rows = new(
        "<tbody><tr data-row=\"7\"><td id=\"target-cell\"><span id=\"target-span\">Seven</span></td></tr>" +
        "<tr><td id=\"target-plain\">No number</td></tr></tbody>");

    private readonly Signal<bool> capsLock = new(false);
    private readonly Signal<string> log = new("");

    protected override Node Build()
    {
        Element card = null!;
        return Section(Id("target-demo"),
            H2("What was hit"),
            card = Div(Id("target-card"), Class("card"),
                On("pointerdown", e => Log(e.TargetMatches("button, a, .card", within: card) ? "control" : "drag")),
                CardContent.Clone().Root),
            Table(
                OnClick(e => Log($"row {e.TargetAttribute("data-row", "tr") ?? "none"} of {e.TargetAttribute("id") ?? "none"}")),
                Rows.Clone().Root),
            Button(Id("target-invalid"), Type("button"), "Ask with an invalid selector", OnClick(e =>
            {
                try
                {
                    Log("invalid " + e.TargetMatches("[", within: card));
                }
                catch (System.Exception)
                {
                    Log("invalid threw");
                }
            })),
            Div(Id("target-host"), On("click", e => Log("host " + (e.TargetAttribute("id") ?? "none")))),
            Input(Id("target-password"), Type("password"), Attr("aria-describedby", "target-caps"),
                // Both events: platforms differ on which one tells the new state when Caps Lock itself is pressed.
                On("keydown", e => capsLock.Value = e.CapsLock),
                On("keyup", e => capsLock.Value = e.CapsLock),
                On("blur", _ => capsLock.Value = false)),
            P(Id("target-caps"), Attr("role", "status"), Text(() => capsLock.Value ? "Caps Lock is on" : "")),
            Pre(Id("target-log"), Text(() => log.Value)));
    }

    private void Log(string line) => log.Value += line + "\n";
}
