using System.Text;

namespace NetWasm.UI.Server;

/// <summary>HTML escaping and element rules for the server renderer (ASCII only, no Unicode tables).</summary>
internal static class HtmlText
{
    public static void EscapeText(StringBuilder sb, string text)
    {
        // Runs of plain text go in whole: most text has nothing to escape.
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var entity = text[i] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '\u00a0' => "&nbsp;",
                _ => null,
            };
            if (entity is not null)
            {
                sb.Append(text, start, i - start).Append(entity);
                start = i + 1;
            }
        }

        sb.Append(text, start, text.Length - start);
    }

    public static void EscapeAttribute(StringBuilder sb, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\u00a0': sb.Append("&nbsp;"); break;
                default: sb.Append(c); break;
            }
        }
    }

    public static string EscapeAttribute(string text)
    {
        var plain = true;
        foreach (var c in text)
        {
            if (c == '&' || c == '"' || c == '\u00a0')
            {
                plain = false;
                break;
            }
        }

        if (plain)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 8);
        EscapeAttribute(sb, text);
        return sb.ToString();
    }

    /// <summary>Decodes the few entities the serializer and typical templates use; others stay as written.</summary>
    public static string Unescape(string html)
    {
        if (html.IndexOf('&') < 0)
        {
            return html;
        }

        return html.Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&lt;", "<").Replace("&gt;", ">")
            .Replace("&nbsp;", "\u00a0").Replace("&amp;", "&");
    }

    /// <summary>
    /// Writes app text into a <c>script</c> or <c>style</c> element (<paramref name="tag"/>), whose content is source and
    /// not entity-decoded: an end tag of the element (any case) becomes <c>&lt;\/tag</c>, so a value cannot close the
    /// element and inject markup, and in a script <c>&lt;!--</c> becomes <c>&lt;\!--</c>.
    /// </summary>
    public static void EscapeRawText(StringBuilder sb, string text, string tag)
    {
        var script = tag == "script";
        var start = 0;
        for (var i = 0; i < text.Length - 1; i++)
        {
            if (text[i] != '<')
            {
                continue;
            }

            var next = text[i + 1];
            var breaks = (next == '/' && StartsWithAsciiIgnoreCase(text, i + 2, tag))
                || (script && next == '!' && i + 3 < text.Length && text[i + 2] == '-' && text[i + 3] == '-');
            if (breaks)
            {
                sb.Append(text, start, i + 1 - start).Append('\\');
                start = i + 1;
            }
        }

        sb.Append(text, start, text.Length - start);
    }

    private static bool StartsWithAsciiIgnoreCase(string s, int at, string lower)
    {
        if (at + lower.Length > s.Length)
        {
            return false;
        }

        for (var j = 0; j < lower.Length; j++)
        {
            var c = s[at + j];
            if ((c is >= 'A' and <= 'Z' ? (char)(c + 32) : c) != lower[j])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><c>script</c> and <c>style</c>: their text is source, never escaped.</summary>
    public static bool IsRawText(HtmlNode element) =>
        element.Kind == HtmlNodeKind.Element && !element.Svg && (element.Tag == "script" || element.Tag == "style");

    public static bool IsVoid(string tag) => tag switch
    {
        "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "link" or "meta" or "source" or "track" or "wbr" => true,
        _ => false,
    };

    /// <summary>The attribute a boolean DOM property reflects, or null for a property that is not written.</summary>
    public static string? BooleanAttribute(string property) => property switch
    {
        "checked" or "selected" or "disabled" or "hidden" or "required" or "multiple" or "open" or "inert" or "autofocus" or "muted" => property,
        "readOnly" => "readonly",
        _ => null,
    };
}
