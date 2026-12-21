using System;

namespace NetWasm.UI.Dom;

/// <summary>The boundary to the real (or fake) DOM. One call per flush.</summary>
public interface IDomHost
{
    /// <summary>
    /// Applies an encoded batch of ops. See <see cref="Op"/> for the format. <paramref name="ops"/> is a view
    /// of the renderer's buffer and is only valid during the call; copy it to keep it.
    /// </summary>
    void ApplyBatch(ReadOnlySpan<byte> ops);
}

/// <summary>
/// Optional synchronous DOM reads, implemented by hosts that can answer them (the browser host does). The renderer
/// flushes its pending ops before every read. Use the public wrappers: <see cref="Element.GetRect"/>,
/// <see cref="Element.Contains"/>, <see cref="Html.ActiveElementId"/> and <see cref="Html.Viewport"/>.
/// </summary>
public interface IDomQueries
{
    /// <summary><c>getBoundingClientRect()</c> of node <paramref name="id"/>; empty when it does not exist.</summary>
    Rect GetRect(int id);

    /// <summary>The node id of <c>document.activeElement</c>, or 0 when it is not a node the renderer created.</summary>
    int ActiveElementId();

    /// <summary>True when node <paramref name="childId"/> is <paramref name="parentId"/> or inside it.</summary>
    bool Contains(int parentId, int childId);

    /// <summary>The size of the viewport (<c>innerWidth</c>/<c>innerHeight</c>) at position 0, 0.</summary>
    Rect Viewport();
}

/// <summary>
/// Optional text read, implemented by hosts that can answer it (the browser host does). Use the public wrapper,
/// <see cref="Element.GetText"/>. Its own interface, apart from <see cref="IDomQueries"/>, so an app that never reads
/// text keeps none of it.
/// </summary>
public interface IDomTextQueries
{
    /// <summary>
    /// The text of node <paramref name="id"/> as a person reads it: its <c>textContent</c> without the text of
    /// <c>aria-hidden="true"</c> elements in it, with each run of white space made one space and the ends trimmed.
    /// Empty when the node does not exist.
    /// </summary>
    string GetText(int id);
}

/// <summary>
/// Optional read for slot fallback content (<c>@render(Header) { … }</c>), implemented by hosts that can answer it (the
/// browser host does). Without it, fallback content shows only when the slot isn't passed.
/// </summary>
public interface IDomContentQueries
{
    /// <summary>
    /// For each pair of node ids in <paramref name="anchors"/> (start, end, start, end, …), sets the matching entry of
    /// <paramref name="results"/> to true when an element, or text that isn't only whitespace, lies between the two
    /// sibling nodes. Comments (the anchors of empty conditionals, lists and components) don't count, nor does an
    /// element leaving through an exit animation (<c>inert</c> and <c>data-state="closed"</c>). True when either node
    /// doesn't exist or they aren't siblings. All regions that changed in an update are asked in one call.
    /// </summary>
    void HasContent(ReadOnlySpan<int> anchors, Span<bool> results);
}

/// <summary>
/// Optional read of document order, implemented by hosts that can answer it (the browser host does). Keyboard
/// navigation uses it to move through items in the order they are shown, after a keyed list moved them or a
/// conditional inserted one. Without it, the order stays as the caller has it. Use <see cref="Html.DocumentOrder"/>,
/// which sorts with it.
/// </summary>
public interface IDomOrderQueries
{
    /// <summary>
    /// -1 when node <paramref name="firstId"/> comes before node <paramref name="secondId"/> in the document (an
    /// ancestor comes before what is inside it), 1 when it comes after, and 0 when they are the same node, either
    /// does not exist, or they are not under the same root (<c>compareDocumentPosition</c>).
    /// </summary>
    int ComparePosition(int firstId, int secondId);
}

/// <summary>A rectangle in CSS pixels, relative to the viewport.</summary>
public readonly struct Rect : IEquatable<Rect>
{
    public Rect(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    /// <summary>Reads <c>[x, y, width, height]</c>; a shorter array gives zeros.</summary>
    public static Rect FromArray(double[]? values) =>
        values is { Length: >= 4 } v ? new Rect(v[0], v[1], v[2], v[3]) : default;

    public bool Equals(Rect other) => X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;

    public override bool Equals(object? obj) => obj is Rect other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y, Width, Height);

    public static bool operator ==(Rect left, Rect right) => left.Equals(right);

    public static bool operator !=(Rect left, Rect right) => !left.Equals(right);
}
