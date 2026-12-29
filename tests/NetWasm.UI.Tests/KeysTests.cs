using NetWasm.UI.Dom;
using NetWasm.UI.Tests.Templates;

namespace NetWasm.UI.Tests;

/// <summary><see cref="Keys"/>, <c>DomEvent.Is</c> and <c>@onkeydown:keys</c>.</summary>
public class KeysTests : RendererTest
{
    private const EventModifiers None = EventModifiers.None, Ctrl = EventModifiers.Ctrl, Shift = EventModifiers.Shift, Alt = EventModifiers.Alt, Meta = EventModifiers.Meta;

    private static DomEvent Press(string key, EventModifiers modifiers = None, string type = "keydown") => new(type, key: key, modifiers: modifiers);

    [Theory]
    [InlineData("Enter", Keys.Enter, true)]
    [InlineData(" ", Keys.Space, true)]
    [InlineData("K", "k", true)]
    [InlineData("k", "K", true)]
    [InlineData("É", "é", true)]
    [InlineData("enter", Keys.Enter, false)]
    [InlineData("F1", Keys.F10, false)]
    [InlineData("", "k", false)]
    public void Is_compares_the_key_and_a_character_in_either_case(string pressed, string key, bool same)
    {
        Assert.Equal(same, Press(pressed).Is(key));
        Assert.Equal(same, Press(pressed, Ctrl | Shift).Is(key));
    }

    [Fact]
    public void Is_with_modifiers_wants_exactly_those()
    {
        Assert.True(Press("Enter", Ctrl).Is(Keys.Enter, Ctrl));
        Assert.True(Press("K", Ctrl | Shift).Is("k", Ctrl | Shift));
        Assert.True(Press("Enter").Is(Keys.Enter, None));
        Assert.False(Press("Enter", Ctrl | Shift).Is(Keys.Enter, Ctrl));
        Assert.False(Press("Enter").Is(Keys.Enter, Ctrl));
        Assert.False(Press("Tab", Ctrl).Is(Keys.Enter, Ctrl));
    }

    [Fact]
    public void CtrlOrMeta_is_either_of_the_two()
    {
        Assert.True(Press("k", Ctrl).CtrlOrMeta);
        Assert.True(Press("k", Meta | Shift).CtrlOrMeta);
        Assert.False(Press("k", Shift | Alt).CtrlOrMeta);
    }

    // The rules of ListenerFlags.PreventDefaultKeys (namesKey in dom.mjs).
    [Theory]
    [InlineData("Enter Space", " ", None, true)]
    [InlineData("Enter Space", "Enter", Shift, true)]
    [InlineData("Enter Space", "Enter", Ctrl, false)]
    [InlineData("Enter Space", "S", None, false)]
    [InlineData("Shift+Tab", "Tab", None, false)]
    [InlineData("Shift+Tab", "Tab", Shift, true)]
    [InlineData("Shift+Tab", "Tab", Shift | Alt, false)]
    [InlineData("Ctrl+K Meta+K", "k", Ctrl, true)]
    [InlineData("Ctrl+K Meta+K", "k", Meta, true)]
    [InlineData("Ctrl+K Meta+K", "k", Ctrl | Meta, false)]
    [InlineData("Ctrl+K Meta+K", "k", None, false)]
    [InlineData("Ctrl+Alt+ArrowUp", "ArrowUp", Ctrl | Alt, true)]
    [InlineData("Ctrl+Alt+ArrowUp", "ArrowUp", Alt, false)]
    [InlineData("+", "+", Shift, true)]
    [InlineData("Ctrl++", "+", Ctrl, true)]
    [InlineData("Ctrl++", "+", None, false)]
    [InlineData("Home End", "En", None, false)]
    [InlineData("Home", "", None, false)]
    public void A_key_list_follows_the_rules_of_preventKeys(string keys, string pressed, EventModifiers held, bool named) =>
        Assert.Equal(named, TemplateRuntime.IsKey(keys, Press(pressed, held)));

    [Fact]
    public void The_handler_runs_for_the_listed_keys_only()
    {
        var host = new KeysHost();
        App.Mount(host, "#app");
        FakeDomHost.FakeNode Input(string cls) => Dom.Query("input", n => n.Attributes.GetValueOrDefault("class") == cls)!;

        foreach (var (key, held) in new[] { ("Enter", None), ("a", None), ("Tab", None), ("Tab", Shift), ("K", Ctrl | Shift), ("+", Shift) })
        {
            host.Next = key + held;
            Fire(Input("all"), Press(key, held));
        }

        Assert.Equal(new[] { "EnterNone", "TabShift", "KCtrl, Shift", "+Shift" }, host.Log);
        host.Log.Clear();

        Fire(Input("event"), Press("a"));
        Fire(Input("event"), Press("Escape"));
        host.Next = "up";
        Fire(Input("up"), Press("+", None, "keyup"));
        Fire(Input("up"), Press("+", Ctrl, "keyup"));
        var row = Dom.QueryAll("li", _ => true)[1];
        Fire(row, Press("a"));
        Fire(row, Press("Enter"));
        Assert.Equal(new[] { "event Escape", "up", "y" }, host.Log);

        // The Enter that commits an input method's text isn't the app's.
        host.Log.Clear();
        Dom.LiveComposes = true;
        Fire(Input("all"), Press("Enter"));
        Fire(Input("event"), Press("Escape"));
        Fire(row, Press("Enter"));
        Assert.Empty(host.Log);
        Dom.LiveComposes = false;
        Fire(row, Press("Enter"));
        Assert.Equal(new[] { "y" }, host.Log);

        // The browser prevents the same keys, and no others.
        var (handler, listener) = Assert.Single(Input("event").Listeners);
        Assert.Equal((byte)ListenerFlags.PreventDefaultKeys, listener.Flags);
        Assert.Equal("Escape", Dom.ListenerKeys[handler]);
        Assert.Single(Dom.ListenerKeys);
    }
}
