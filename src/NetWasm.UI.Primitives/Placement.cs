using System;
using NetWasm.UI.Dom;

namespace NetWasm.UI.Primitives;

/// <summary>Where <see cref="Placement.Compute"/> puts a floating panel: its top-left corner and the side and alignment it ended up on.</summary>
internal readonly struct PlacementResult
{
    public PlacementResult(double x, double y, string side, string align, double availableWidth, double availableHeight)
    {
        X = x;
        Y = y;
        Side = side;
        Align = align;
        AvailableWidth = availableWidth;
        AvailableHeight = availableHeight;
    }

    /// <summary>The panel's left edge, in viewport pixels (for <c>position: fixed</c>).</summary>
    public double X { get; }

    /// <summary>The panel's top edge, in viewport pixels.</summary>
    public double Y { get; }

    /// <summary><c>top</c>, <c>right</c>, <c>bottom</c> or <c>left</c>: the requested side, or the opposite one after a flip.</summary>
    public string Side { get; }

    /// <summary><c>start</c>, <c>center</c> or <c>end</c>: the requested alignment, or the mirrored one after a flip.</summary>
    public string Align { get; }

    /// <summary>The room between the anchor and the viewport edge (less the padding) across the side: the panel's useful maximum width.</summary>
    public double AvailableWidth { get; }

    /// <summary>The room between the anchor and the viewport edge (less the padding) on the side: the panel's useful maximum height.</summary>
    public double AvailableHeight { get; }
}

/// <summary>
/// Positions a floating panel next to an anchor inside the viewport. Pure: it takes rectangles and returns a
/// position, so it is tested without a browser, and <see cref="AnchoredPanel"/> feeds it with DOM reads.
/// </summary>
/// <remarks>
/// <para>The panel goes on <c>side</c> of the anchor, <c>sideOffset</c> pixels away, lined up with the anchor's
/// <c>start</c> (left or top), <c>center</c> or <c>end</c> (right or bottom) edge and moved <c>alignOffset</c> pixels
/// inwards along it (towards the end for <c>start</c> and <c>center</c>, towards the start for <c>end</c>).</para>
/// <para>With <c>avoidCollisions</c>, in this order: it flips to the opposite side when it does not fit and the
/// opposite side has more room; it mirrors a <c>start</c> or <c>end</c> alignment when that overflows and the mirror
/// fits; it shifts along the side to stay inside the viewport less <c>padding</c>, but never so far that it no
/// longer touches the anchor (so it follows an anchor that scrolls away); and while the anchor is in view and
/// neither side has room, it is clamped into the viewport across the side as well, covering the anchor. A panel
/// larger than the viewport is pinned to the top or left padding.</para>
/// </remarks>
internal static class Placement
{
    public static PlacementResult Compute(
        Rect anchor,
        double width,
        double height,
        Rect viewport,
        string? side,
        string? align,
        double sideOffset = 0,
        double alignOffset = 0,
        double padding = 0,
        bool avoidCollisions = true)
    {
        side = NormalizeSide(side);
        align = NormalizeAlign(align);
        var vertical = side == "top" || side == "bottom";

        // The main axis runs away from the anchor (y for top and bottom); the cross axis runs along its edge.
        var size = vertical ? height : width;
        var crossSize = vertical ? width : height;
        var anchorStart = vertical ? anchor.Top : anchor.Left;
        var anchorEnd = vertical ? anchor.Bottom : anchor.Right;
        var crossStart = vertical ? anchor.Left : anchor.Top;
        var crossEnd = vertical ? anchor.Right : anchor.Bottom;
        var low = (vertical ? viewport.Top : viewport.Left) + padding;
        var high = (vertical ? viewport.Bottom : viewport.Right) - padding;
        var crossLow = (vertical ? viewport.Left : viewport.Top) + padding;
        var crossHigh = (vertical ? viewport.Right : viewport.Bottom) - padding;
        var after = side == "bottom" || side == "right";

        if (avoidCollisions)
        {
            var room = Room(after, anchorStart, anchorEnd, sideOffset, low, high);
            var opposite = Room(!after, anchorStart, anchorEnd, sideOffset, low, high);
            if (size > room && opposite > room)
            {
                after = !after;
                side = Opposite(side);
            }
        }

        var main = after ? anchorEnd + sideOffset : anchorStart - sideOffset - size;
        var cross = Align(align, crossStart, crossEnd, crossSize, alignOffset);

        if (avoidCollisions)
        {
            if (align == "start" && cross + crossSize > crossHigh)
            {
                var mirrored = Align("end", crossStart, crossEnd, crossSize, alignOffset);
                if (mirrored >= crossLow)
                {
                    align = "end";
                    cross = mirrored;
                }
            }
            else if (align == "end" && cross < crossLow)
            {
                var mirrored = Align("start", crossStart, crossEnd, crossSize, alignOffset);
                if (mirrored + crossSize <= crossHigh)
                {
                    align = "start";
                    cross = mirrored;
                }
            }

            // Shift along the anchor into the viewport, but keep touching the anchor.
            cross = Clamp(cross, crossLow, crossHigh - crossSize);
            cross = Math.Min(Math.Max(cross, crossStart - crossSize), crossEnd);

            // Neither side has room: while the anchor is in view, keep the panel on screen even if it covers the anchor.
            if (anchorEnd >= low && anchorStart <= high)
            {
                main = Clamp(main, low, high - size);
            }
        }

        var available = Math.Max(0, Room(after, anchorStart, anchorEnd, sideOffset, low, high));
        var availableCross = Math.Max(0, crossHigh - crossLow);
        return vertical
            ? new PlacementResult(cross, main, side, align, availableCross, available)
            : new PlacementResult(main, cross, side, align, available, availableCross);
    }

    /// <summary><c>top</c>, <c>right</c>, <c>bottom</c> or <c>left</c>; anything else is <c>bottom</c>.</summary>
    public static string NormalizeSide(string? side) =>
        side == "top" || side == "right" || side == "left" ? side : "bottom";

    /// <summary><c>start</c>, <c>center</c> or <c>end</c>; anything else is <c>center</c>.</summary>
    public static string NormalizeAlign(string? align) =>
        align == "start" || align == "end" ? align : "center";

    private static string Opposite(string side) => side switch
    {
        "top" => "bottom",
        "bottom" => "top",
        "left" => "right",
        _ => "left",
    };

    private static double Room(bool after, double anchorStart, double anchorEnd, double sideOffset, double low, double high) =>
        after ? high - (anchorEnd + sideOffset) : anchorStart - sideOffset - low;

    private static double Align(string align, double start, double end, double size, double offset) => align switch
    {
        "start" => start + offset,
        "end" => end - size - offset,
        _ => start + ((end - start) - size) / 2 + offset,
    };

    // Pins to min when the range is empty (the panel is larger than the viewport).
    private static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(value, max));
}
