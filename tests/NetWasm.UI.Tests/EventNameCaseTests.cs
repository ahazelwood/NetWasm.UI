using NetWasm.UI.Dom;
using NetWasm.UI.Generator;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>@on</c> names written in mixed case (Templates/EventCase.nwui): a standard DOM event listens under its lower-case
/// type, so <c>@onClick</c> fires; any other name is a custom event and keeps its case.
/// </summary>
public class EventNameCaseTests : RendererTest
{
    [Fact]
    public void Mixed_case_dom_event_on_an_element_listens_for_the_lower_case_event()
    {
        var c = new EventCase();
        App.Mount(c, "#app");
        var button = Dom.Query("button")!;

        Assert.Contains(button.Listeners.Values, l => l.Event == "click");
        Assert.DoesNotContain(button.Listeners.Values, l => l.Event == "Click");

        Fire(button, "click");
        Fire(button, "click");

        Assert.Equal(2, c.Clicks.Value);
    }

    [Fact]
    public void Mixed_case_event_keeps_its_modifiers()
    {
        var c = new EventCase();
        App.Mount(c, "#app");
        var input = Dom.Query("input")!;

        var listener = Assert.Single(input.Listeners.Values, l => l.Event == "keydown");
        Assert.Equal((byte)ListenerFlags.PreventDefault, (byte)(listener.Flags & (byte)ListenerFlags.PreventDefault));

        Fire(input, new DomEvent("keydown", key: "a"));

        Assert.Equal("a", c.Keys.Value);
    }

    [Fact]
    public void Mixed_case_event_in_a_foreach_row_is_delegated_under_the_lower_case_name()
    {
        var c = new EventCase();
        App.Mount(c, "#app");
        var rows = Dom.QueryAll("li");

        Assert.All(rows, r => Assert.Contains(r.RowListeners, l => l.Event == "dblclick"));

        Fire(rows[1], "dblclick");

        Assert.Equal("two", c.Picked.Value);
    }

    [Fact]
    public void Custom_event_names_keep_their_case()
    {
        var c = new EventCase();
        App.Mount(c, "#app");
        var section = Dom.Query("section")!;

        Assert.Contains(section.Listeners.Values, l => l.Event == "MyEvent");

        Fire(section, "MyEvent");

        Assert.Equal(1, c.Custom.Value);
    }

    [Fact]
    public void The_same_event_written_in_two_cases_is_a_duplicate_handler()
    {
        var result = TemplateCompiler.Compile(@"C:\p\Bad.nwui", "<button @onclick=\"A\" @onClick=\"B\">x</button>", "App", @"C:\p\");

        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Contains("Duplicate handler for 'click'", result.Diagnostic.Message);
    }

    [Fact]
    public void A_modifier_written_on_another_case_of_the_event_applies_to_it()
    {
        var result = TemplateCompiler.Compile("C:\\p\\M.nwui", "<a @onclick=\"A\" @onClick:preventDefault>x</a>", "App", "C:\\p\\");

        Assert.Null(result.Diagnostic);
        Assert.Contains("On(\"click\"", result.Source);
        Assert.DoesNotContain("\"Click\"", result.Source);
    }

    [Fact]
    public void Newer_element_events_listen_for_their_lower_case_type_in_any_case()
    {
        var result = TemplateCompiler.Compile(@"C:\p\N.nwui", "<div><dialog @onCommand=\"A\" @onCOMMAND:preventDefault></dialog><canvas @onContextLost=\"A\" @onContextRestored=\"A\"></canvas><div @onPointerRawUpdate=\"A\" @onScrollSnapChange=\"A\" @onScrollSnapChanging=\"A\"></div></div>", "App", @"C:\p\");

        Assert.Null(result.Diagnostic);
        // The handler sits on its own '#line' lines; without them, the call carries :preventDefault (flag 1).
        var compact = System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(result.Source!, "^#line.*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline),
            "\\s+",
            string.Empty);
        Assert.Contains("On(\"command\",A,(global::NetWasm.UI.Dom.ListenerFlags)1)", compact);
        foreach (var evt in new[] { "contextlost", "contextrestored", "pointerrawupdate", "scrollsnapchange", "scrollsnapchanging" })
        {
            Assert.Contains($"On(\"{evt}\"", result.Source);
        }

        Assert.DoesNotContain("\"Command\"", result.Source);
    }

    [Theory]
    [InlineData("Click", "click")]
    [InlineData("DBLCLICK", "dblclick")]
    [InlineData("KeyDown", "keydown")]
    [InlineData("PointerDown", "pointerdown")]
    [InlineData("FocusOut", "focusout")]
    [InlineData("Command", "command")]
    [InlineData("ContextLost", "contextlost")]
    [InlineData("CONTEXTRESTORED", "contextrestored")]
    [InlineData("PointerRawUpdate", "pointerrawupdate")]
    [InlineData("ScrollSnapChange", "scrollsnapchange")]
    [InlineData("scrollSnapChanging", "scrollsnapchanging")]
    [InlineData("click", "click")]
    [InlineData("MyEvent", "MyEvent")]
    [InlineData("my-event", "my-event")]
    [InlineData("sl-Change", "sl-Change")]
    [InlineData("-click", "-click")]
    public void Event_names_are_lower_cased_only_for_dom_events(string written, string expected) =>
        Assert.Equal(expected, TemplateEmitter.EventName(written));

    [Fact]
    public void Every_delegated_event_is_a_known_dom_event()
    {
        foreach (var evt in TemplateEmitter.DelegatedEvents)
        {
            Assert.Equal(evt, TemplateEmitter.EventName(evt.ToUpperInvariant()));
        }
    }
}
