namespace NetWasm.UI;

/// <summary>
/// Names of keys as <see cref="DomEvent.Key"/> has them, so that code reads <c>e.Key is Keys.Enter or Keys.Space</c>
/// instead of <c>e.Key is "Enter" or " "</c>. A key that types a character is that character, such as <c>"a"</c>: it
/// needs no name here.
/// </summary>
/// <remarks>
/// Constants, not an enum: a browser can send any text as a key, and an enum would need a table from text to value in
/// every app that uses it. The compiler copies a constant into the code, so this class adds nothing to an app.
/// </remarks>
public static class Keys
{
    public const string Enter = "Enter";

    /// <summary>The space bar, whose key is the character it types.</summary>
    public const string Space = " ";

    public const string Escape = "Escape";
    public const string Tab = "Tab";
    public const string Backspace = "Backspace";
    public const string Delete = "Delete";
    public const string Insert = "Insert";

    public const string ArrowUp = "ArrowUp";
    public const string ArrowDown = "ArrowDown";
    public const string ArrowLeft = "ArrowLeft";
    public const string ArrowRight = "ArrowRight";
    public const string Home = "Home";
    public const string End = "End";
    public const string PageUp = "PageUp";
    public const string PageDown = "PageDown";

    /// <summary>The key that opens the context menu.</summary>
    public const string ContextMenu = "ContextMenu";

    /// <summary>The Ctrl key itself, pressed or released. For a key pressed with it, see <see cref="DomEvent.Ctrl"/>.</summary>
    public const string Control = "Control";

    /// <summary>The Shift key itself. For a key pressed with it, see <see cref="DomEvent.Shift"/>.</summary>
    public const string Shift = "Shift";

    /// <summary>The Alt key itself (Option on a Mac). For a key pressed with it, see <see cref="DomEvent.Alt"/>.</summary>
    public const string Alt = "Alt";

    /// <summary>The Cmd key of a Mac or the Windows key itself. For a key pressed with it, see <see cref="DomEvent.Meta"/>.</summary>
    public const string Meta = "Meta";

    public const string F1 = "F1";
    public const string F2 = "F2";
    public const string F3 = "F3";
    public const string F4 = "F4";
    public const string F5 = "F5";
    public const string F6 = "F6";
    public const string F7 = "F7";
    public const string F8 = "F8";
    public const string F9 = "F9";
    public const string F10 = "F10";
    public const string F11 = "F11";
    public const string F12 = "F12";
}
