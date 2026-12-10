using System;
using System.Collections.Generic;

namespace NetWasm.UI.Server;

/// <summary>
/// The server's version of dom.mjs <c>defineTemplate</c>/<c>cloneTemplate</c>: parses template markup (the .nwui
/// generator's compile-time HTML) and finds the same holes, in document order: the root, <c>$</c> elements,
/// <c>&lt;!--$--&gt;</c> (an empty text node) and <c>&lt;!--@--&gt;</c> (an insertion point). Text and attribute values
/// stay as written (they are HTML already), and other comments are kept, as the browser keeps them.
/// </summary>
internal sealed class HtmlTemplate
{
    private readonly HtmlNode root;
    private readonly List<HtmlNode> holes;

    private HtmlTemplate(HtmlNode root, List<HtmlNode> holes)
    {
        this.root = root;
        this.holes = holes;
    }

    public static HtmlTemplate Parse(string html, bool svg)
    {
        var top = new HtmlNode(HtmlNodeKind.Element, svg ? "svg" : "#fragment", svg: svg);
        var stack = new List<HtmlNode> { top };
        var holes = new List<HtmlNode>();
        var i = 0;
        while (i < html.Length)
        {
            var parent = stack[stack.Count - 1];
            if (html[i] != '<')
            {
                var next = html.IndexOf('<', i);
                var end = next < 0 ? html.Length : next;
                var text = html.Substring(i, end - i);
                i = end;
                if (!IsLayoutWhitespace(text))
                {
                    parent.Insert(new HtmlNode(HtmlNodeKind.Text, text: text, raw: true), null);
                }

                continue;
            }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0)
                {
                    end = html.Length;
                }

                var body = html.Substring(i + 4, end - i - 4);
                i = Math.Min(end + 3, html.Length);
                if (body == "$")
                {
                    var hole = new HtmlNode(HtmlNodeKind.Text);
                    parent.Insert(hole, null);
                    holes.Add(hole);
                }
                else if (body == "@")
                {
                    var hole = new HtmlNode(HtmlNodeKind.Comment);
                    parent.Insert(hole, null);
                    holes.Add(hole);
                }
                else
                {
                    parent.Insert(new HtmlNode(HtmlNodeKind.Comment, text: body), null);
                }

                continue;
            }

            if (i + 1 < html.Length && html[i + 1] == '/')
            {
                var close = html.IndexOf('>', i);
                if (close < 0)
                {
                    close = html.Length - 1;
                }

                var tag = Trim(html.Substring(i + 2, close - i - 2));
                i = close + 1;
                for (var s = stack.Count - 1; s > 0; s--)
                {
                    if (EqualsAsciiIgnoreCase(stack[s].Tag, tag))
                    {
                        stack.RemoveRange(s, stack.Count - s);
                        break;
                    }
                }

                continue;
            }

            i++;
            var nameStart = i;
            while (i < html.Length && !IsSpace(html[i]) && html[i] != '>' && html[i] != '/')
            {
                i++;
            }

            var rawName = html.Substring(nameStart, i - nameStart);
            var lower = ToLowerAscii(rawName);
            var inSvg = parent.Svg ? !EqualsAsciiIgnoreCase(parent.Tag, "foreignObject") : lower == "svg";
            var el = new HtmlNode(HtmlNodeKind.Element, inSvg ? rawName : lower, svg: inSvg);
            var marked = false;
            while (i < html.Length && html[i] != '>')
            {
                if (IsSpace(html[i]) || html[i] == '/')
                {
                    i++;
                    continue;
                }

                var attrStart = i;
                while (i < html.Length && !IsSpace(html[i]) && html[i] != '>' && html[i] != '=' && html[i] != '/')
                {
                    i++;
                }

                var name = html.Substring(attrStart, i - attrStart);
                var value = string.Empty;
                if (i < html.Length && html[i] == '=')
                {
                    i++;
                    if (html[i] is '"' or '\'')
                    {
                        var quote = html[i];
                        var endQuote = html.IndexOf(quote, i + 1);
                        value = html.Substring(i + 1, endQuote - i - 1);
                        i = endQuote + 1;
                        if (quote == '\'')
                        {
                            value = value.Replace("\"", "&quot;");
                        }
                    }
                    else
                    {
                        var valueStart = i;
                        while (i < html.Length && !IsSpace(html[i]) && html[i] != '>')
                        {
                            i++;
                        }

                        value = html.Substring(valueStart, i - valueStart).Replace("\"", "&quot;");
                    }
                }

                if (name == "$")
                {
                    marked = true;
                }
                else
                {
                    el.SetAttribute(inSvg ? name : ToLowerAscii(name), value);
                }
            }

            var selfClosing = i > 0 && html[i - 1] == '/';
            i++;
            var isRoot = stack.Count == 1 && top.Children is null;
            parent.Insert(el, null);
            if (marked && !isRoot)
            {
                holes.Add(el);
            }

            if (!inSvg && (lower is "script" or "style" or "textarea" or "title"))
            {
                // Raw text up to the element's end tag.
                var close = IndexOfAsciiIgnoreCase(html, "</" + lower, i);
                var end = close < 0 ? html.Length : close;
                if (end > i)
                {
                    el.Insert(new HtmlNode(HtmlNodeKind.Text, text: html.Substring(i, end - i), raw: true), null);
                }

                i = close < 0 ? html.Length : Math.Max(html.IndexOf('>', close) + 1, close + 2);
                continue;
            }

            if ((inSvg && selfClosing) || (!inSvg && HtmlText.IsVoid(lower)))
            {
                continue;
            }

            stack.Add(el);
        }

        if (top.Children is not { Count: 1 } children || children[0].Kind != HtmlNodeKind.Element)
        {
            throw new InvalidOperationException("NetWasm.UI: a template needs exactly one root element: " + html);
        }

        var root = children[0];
        root.Parent = null;
        holes.Insert(0, root);
        return new HtmlTemplate(root, holes);
    }

    /// <summary>Deep-copies the template and returns the copies of its holes (root first).</summary>
    public HtmlNode[] Clone()
    {
        var map = new Dictionary<HtmlNode, HtmlNode>(holes.Count * 2);
        root.DeepClone(null, map);
        var result = new HtmlNode[holes.Count];
        for (var h = 0; h < holes.Count; h++)
        {
            result[h] = map[holes[h]];
        }

        return result;
    }

    // As dom.mjs: whitespace-only text that spans lines is layout, not content.
    private static bool IsLayoutWhitespace(string text)
    {
        var newline = false;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                newline = true;
            }
            else if (!IsSpace(c))
            {
                return false;
            }
        }

        return newline;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static string Trim(string s)
    {
        var start = 0;
        var end = s.Length;
        while (start < end && IsSpace(s[start]))
        {
            start++;
        }

        while (end > start && IsSpace(s[end - 1]))
        {
            end--;
        }

        return s.Substring(start, end - start);
    }

    internal static string ToLowerAscii(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                var chars = s.ToCharArray();
                for (var j = i; j < chars.Length; j++)
                {
                    if (chars[j] is >= 'A' and <= 'Z')
                    {
                        chars[j] = (char)(chars[j] + 32);
                    }
                }

                return new string(chars);
            }
        }

        return s;
    }

    internal static bool EqualsAsciiIgnoreCase(string a, string b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (Lower(a[i]) != Lower(b[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static int IndexOfAsciiIgnoreCase(string s, string value, int start)
    {
        for (var i = start; i <= s.Length - value.Length; i++)
        {
            var j = 0;
            while (j < value.Length && Lower(s[i + j]) == Lower(value[j]))
            {
                j++;
            }

            if (j == value.Length)
            {
                return i;
            }
        }

        return -1;
    }

    internal static int LastIndexOfAsciiIgnoreCase(string s, string value)
    {
        for (var i = s.Length - value.Length; i >= 0; i--)
        {
            var j = 0;
            while (j < value.Length && Lower(s[i + j]) == Lower(value[j]))
            {
                j++;
            }

            if (j == value.Length)
            {
                return i;
            }
        }

        return -1;
    }

    private static char Lower(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
}
