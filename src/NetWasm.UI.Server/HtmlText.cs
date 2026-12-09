using System.Text;

namespace NetWasm.UI.Server;

/// <summary>HTML escaping and element rules for the server renderer (ASCII only, no Unicode tables).</summary>
internal static class HtmlText
{
    public static void EscapeText(StringBuilder sb, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\u00a0': sb.Append("&nbsp;"); break;
                default: sb.Append(c); break;
            }
        }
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
