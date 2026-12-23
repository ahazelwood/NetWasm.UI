using System;

namespace NetWasm.UI;

/// <summary>
/// Where an element is scrolled to, and how far it can scroll, in CSS pixels: what a listener added with
/// <see cref="Dom.ListenerFlags.ScrollPosition"/> gets in <see cref="DomEvent.Scroll"/>. For a document or window
/// listener it is the page's (<c>document.scrollingElement</c>).
/// </summary>
public readonly struct ScrollPosition : IEquatable<ScrollPosition>
{
    /// <summary>Horizontal before vertical in each pair, as in <see cref="Element.ScrollTo"/> and the DOM's <c>scrollTo(x, y)</c>.</summary>
    public ScrollPosition(double left, double top, double scrollWidth, double scrollHeight, double clientWidth, double clientHeight)
    {
        Left = left;
        Top = top;
        ScrollWidth = scrollWidth;
        ScrollHeight = scrollHeight;
        ClientWidth = clientWidth;
        ClientHeight = clientHeight;
    }

    /// <summary><c>scrollTop</c>: how far the content is scrolled up.</summary>
    public double Top { get; }

    /// <summary>
    /// <c>scrollLeft</c>, as the browser reports it: in a right-to-left element (<c>direction: rtl</c>) it is 0 at the
    /// start, the right edge, and negative toward the end.
    /// </summary>
    public double Left { get; }

    /// <summary><c>scrollHeight</c>: the height of the content, including what is scrolled out of view.</summary>
    public double ScrollHeight { get; }

    /// <summary><c>scrollWidth</c>.</summary>
    public double ScrollWidth { get; }

    /// <summary><c>clientHeight</c>: the height of the visible part, without borders and scrollbars.</summary>
    public double ClientHeight { get; }

    /// <summary><c>clientWidth</c>.</summary>
    public double ClientWidth { get; }

    /// <summary>The visible part's bottom edge in content coordinates: <see cref="Top"/> + <see cref="ClientHeight"/>.</summary>
    public double Bottom => Top + ClientHeight;

    /// <summary>
    /// How far there is still to scroll below the visible part: <see cref="ScrollHeight"/> - <see cref="ClientHeight"/> -
    /// <see cref="Top"/>. About 0 at the end, but not exactly: under zoom or a fractional device pixel ratio
    /// <see cref="Top"/> can be fractional while the heights are whole pixels, so at the end it can be 0.5 or -0.3.
    /// Test the end with a small threshold, such as <c>Remaining &lt;= 1</c>, and a near end with a larger one
    /// (loading more before the user gets there), never with <c>== 0</c>.
    /// </summary>
    public double Remaining => ScrollHeight - ClientHeight - Top;

    public bool Equals(ScrollPosition other) =>
        Top == other.Top && Left == other.Left && ScrollHeight == other.ScrollHeight && ScrollWidth == other.ScrollWidth
        && ClientHeight == other.ClientHeight && ClientWidth == other.ClientWidth;

    public override bool Equals(object? obj) => obj is ScrollPosition other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Top, Left, ScrollHeight, ScrollWidth, ClientHeight, ClientWidth);

    public static bool operator ==(ScrollPosition left, ScrollPosition right) => left.Equals(right);

    public static bool operator !=(ScrollPosition left, ScrollPosition right) => !left.Equals(right);
}
