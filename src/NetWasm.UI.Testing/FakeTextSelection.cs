using System;
using System.Collections.Generic;
using System.Text;
using FakeNode = NetWasm.UI.Testing.FakeDomHost.FakeNode;

namespace NetWasm.UI.Testing;

/// <summary>
/// The page's text selection in the fake DOM: two points, each a node and an offset into its text, so it stays with the
/// text when something before it changes. What reads it follows textselection.mjs.
/// </summary>
internal sealed record FakeTextSelection(FakeNode Start, int StartOffset, FakeNode End, int EndOffset, bool Backward)
{
    /// <summary>The part inside <paramref name="element"/>; null when none of it is, or its nodes were removed.</summary>
    public static SelectionRange? Read(FakeNode document, FakeNode element)
    {
        if (document.TextSelection is not { } s)
        {
            return null;
        }

        // One walk over the page: where each point is in its text, and which part of that text is the element's.
        int at = 0, start = -1, end = -1, first = -1, last = -1;
        bool startsAfter = false, endsBefore = false;
        foreach (var (node, enter) in Walk(document))
        {
            if (node == element)
            {
                if (enter)
                {
                    first = at;
                    endsBefore = end >= 0;
                }
                else
                {
                    last = at;
                    startsAfter = start < 0;
                }
            }

            if (!enter)
            {
                continue;
            }

            if (node == s.Start)
            {
                start = at + s.StartOffset;
            }

            if (node == s.End)
            {
                end = at + s.EndOffset;
            }

            at += TextOf(node).Length;
        }

        return start < 0 || end < 0 || last < 0 || startsAfter || endsBefore ? null
            : new SelectionRange(Math.Clamp(start, first, last) - first, Math.Clamp(end, first, last) - first, s.Backward);
    }

    /// <summary>Like <c>selectText</c>: numbers past the end mean the end, and an end before the start is a caret there.</summary>
    public static void Select(FakeNode document, FakeNode element, SelectionRange range)
    {
        var startAt = Math.Min(range.Start, range.End);
        (FakeNode Node, int Offset)? start = null, end = null;
        (FakeNode Node, int Offset) last = (element, 0);
        var at = 0;
        foreach (var (node, enter) in Walk(element))
        {
            if (!enter || node.Kind != "text")
            {
                continue;
            }

            var to = at + node.Text.Length;
            if (start is null && startAt <= to)
            {
                start = (node, startAt - at);
            }

            if (end is null && range.End <= to)
            {
                end = (node, range.End - at);
            }

            last = (node, node.Text.Length);
            at = to;
        }

        var (from, until) = (start ?? last, end ?? last);
        document.TextSelection = new FakeTextSelection(from.Node, from.Offset, until.Node, until.Offset, range.IsBackward);
    }

    /// <summary>The selected text; empty when there is none, or its nodes were removed.</summary>
    public static string Text(FakeNode document)
    {
        if (Read(document, document) is not { } range)
        {
            return "";
        }

        var text = new StringBuilder();
        foreach (var (node, enter) in Walk(document))
        {
            if (enter)
            {
                text.Append(TextOf(node));
            }
        }

        return text.ToString(range.Start, range.End - range.Start);
    }

    private static string TextOf(FakeNode node) => node.Kind == "text" ? node.Text : "";

    // Every node of the tree on the way in and on the way out. Its own stack, so a deep tree can't overflow the thread's.
    private static IEnumerable<(FakeNode Node, bool Enter)> Walk(FakeNode root)
    {
        var stack = new Stack<(FakeNode Node, bool Enter)>();
        stack.Push((root, true));
        while (stack.TryPop(out var step))
        {
            yield return step;
            if (step.Enter)
            {
                stack.Push((step.Node, false));
                for (var i = step.Node.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push((step.Node.Children[i], true));
                }
            }
        }
    }
}
