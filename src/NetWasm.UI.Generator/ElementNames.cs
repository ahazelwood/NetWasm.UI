using System.Collections.Generic;

namespace NetWasm.UI.Generator;

/// <summary>
/// The names of HTML, SVG and MathML elements, spelled as they are written, for suggestions such as "write &lt;div&gt;"
/// or "write &lt;linearGradient&gt;" when a capitalized tag was meant to be an element. Compile time only.
/// </summary>
internal static class ElementNames
{
    private static readonly string[] Html =
    {
        "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br",
        "button", "canvas", "caption", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn",
        "dialog", "div", "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3",
        "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label",
        "legend", "li", "link", "main", "map", "mark", "menu", "meta", "meter", "nav", "noscript", "object", "ol",
        "optgroup", "option", "output", "p", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s", "samp", "script",
        "search", "section", "select", "slot", "small", "source", "span", "strong", "style", "sub", "summary", "sup",
        "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "track", "u", "ul",
        "var", "video", "wbr",
    };

    private static readonly string[] Svg =
    {
        "animate", "animateMotion", "animateTransform", "circle", "clipPath", "defs", "desc", "ellipse", "feBlend",
        "feColorMatrix", "feComponentTransfer", "feComposite", "feConvolveMatrix", "feDiffuseLighting",
        "feDisplacementMap", "feDistantLight", "feDropShadow", "feFlood", "feFuncA", "feFuncB", "feFuncG", "feFuncR",
        "feGaussianBlur", "feImage", "feMerge", "feMergeNode", "feMorphology", "feOffset", "fePointLight",
        "feSpecularLighting", "feSpotLight", "feTile", "feTurbulence", "filter", "foreignObject", "g", "image", "line",
        "linearGradient", "marker", "mask", "metadata", "mpath", "path", "pattern", "polygon", "polyline",
        "radialGradient", "rect", "set", "stop", "svg", "switch", "symbol", "text", "textPath", "tspan", "use", "view",
    };

    private static readonly string[] MathMl =
    {
        "annotation", "maction", "math", "menclose", "merror", "mfrac", "mi", "mmultiscripts", "mn", "mo", "mover",
        "mpadded", "mphantom", "mprescripts", "mroot", "mrow", "ms", "mspace", "msqrt", "mstyle", "msub", "msubsup",
        "msup", "mtable", "mtd", "mtext", "mtr", "munder", "munderover", "semantics",
    };

    /// <summary>Elements that browsers still know, or know already, but that no message should suggest.</summary>
    private static readonly HashSet<string> NotSuggested = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "acronym", "applet", "basefont", "bgsound", "big", "blink", "center", "dir", "fencedframe", "font", "frame", "frameset",
        "image", "isindex", "keygen", "listing", "marquee", "menuitem", "nobr", "noembed", "noframes", "param", "plaintext",
        "rb", "rtc", "selectedcontent", "strike", "tt", "xmp",
        "altGlyph", "animateColor", "hkern", "tref", "vkern", "mfenced", "mglyph", "mlabeledtr",
    };

    private static readonly Dictionary<string, (string Name, string Kind)> ByName = Build();

    /// <summary>
    /// Whether <paramref name="tag"/>, in any case, is an element of HTML, SVG or MathML, or may be a custom element (it has
    /// a hyphen).
    /// </summary>
    public static bool IsElement(string tag) => tag.IndexOf('-') >= 0 || ByName.ContainsKey(tag) || NotSuggested.Contains(tag);

    /// <summary>The element whose name equals <paramref name="tag"/> ignoring case, with "HTML", "SVG" or "MathML".</summary>
    public static bool TryFind(string tag, out string name, out string kind)
    {
        if (ByName.TryGetValue(tag, out var found))
        {
            (name, kind) = found;
            return true;
        }

        name = kind = string.Empty;
        return false;
    }

    private static Dictionary<string, (string Name, string Kind)> Build()
    {
        // HTML first: a name that is both (a, script, style, title) is suggested as the HTML element.
        var result = new Dictionary<string, (string Name, string Kind)>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var (names, kind) in new[] { (Html, "HTML"), (Svg, "SVG"), (MathMl, "MathML") })
        {
            foreach (var n in names)
            {
                if (!result.ContainsKey(n))
                {
                    result.Add(n, (n, kind));
                }
            }
        }

        return result;
    }
}
