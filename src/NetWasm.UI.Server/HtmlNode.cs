using System;
using System.Collections.Generic;
using System.Text;

namespace NetWasm.UI.Server;

internal enum HtmlNodeKind : byte
{
    Element,
    Text,
    Comment,
}

/// <summary>A node of the server-side DOM that <see cref="HtmlDomHost"/> builds and serializes to HTML.</summary>
internal sealed class HtmlNode
{
    public HtmlNode(HtmlNodeKind kind, string tag = "", string text = "", bool raw = false, bool svg = false)
    {
        Kind = kind;
        Tag = tag;
        Text = text;
        Raw = raw;
        Svg = svg;
    }

    public HtmlNodeKind Kind { get; }

    public string Tag { get; }

    public bool Svg { get; }

    /// <summary>Text or comment data.</summary>
    public string Text { get; set; }

    /// <summary>True when <see cref="Text"/> is markup from a template (already escaped); false for text the app set.</summary>
    public bool Raw { get; set; }

    /// <summary>Attributes in the order set; values are escaped for a double-quoted attribute.</summary>
    public List<KeyValuePair<string, string>>? Attributes { get; private set; }

    // True while Attributes is a template's list, which the template and all its clones read: a change copies it first.
    private bool sharesAttributes;

    // In a template: the index of this node among its holes, or -1.
    private int hole = -1;

    /// <summary>DOM properties (<c>value</c>, <c>checked</c>, ...) that serialize as attributes.</summary>
    public Dictionary<string, object>? Properties { get; set; }

    // The children, as a doubly linked list. A keyed list inserts each row before a node next to it (its end anchor,
    // or the row it placed just before), and a link costs the same wherever that node is; a List<HtmlNode> had to
    // search for the node's index, which made adding rows to a long list quadratic on the server.
    public HtmlNode? FirstChild { get; private set; }

    public HtmlNode? LastChild { get; private set; }

    public HtmlNode? PreviousSibling { get; private set; }

    public HtmlNode? NextSibling { get; private set; }

    /// <summary>For a <c>&lt;select multiple&gt;</c>: the values set with <c>Op.SetSelectedValues</c>, if any.</summary>
    public HashSet<string>? SelectedValues { get; set; }

    public HtmlNode? Parent { get; private set; }

    public void SetAttribute(string name, string escapedValue)
    {
        var list = OwnAttributes() ?? (Attributes = new List<KeyValuePair<string, string>>());
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Key == name)
            {
                list[i] = new KeyValuePair<string, string>(name, escapedValue);
                return;
            }
        }

        list.Add(new KeyValuePair<string, string>(name, escapedValue));
    }

    public void RemoveAttribute(string name)
    {
        // Looked up first: a clone that hasn't the attribute goes on sharing the template's list.
        for (var i = 0; i < (Attributes?.Count ?? 0); i++)
        {
            if (Attributes![i].Key == name)
            {
                OwnAttributes()!.RemoveAt(i);
                return;
            }
        }
    }

    public string? GetAttribute(string name)
    {
        if (Attributes is { } list)
        {
            foreach (var pair in list)
            {
                if (pair.Key == name)
                {
                    return pair.Value;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Adds <paramref name="child"/> before <paramref name="before"/>, or last when it is null, taking it from where it
    /// was. A node inserted before itself stays where it is.
    /// </summary>
    public void Insert(HtmlNode child, HtmlNode? before)
    {
        if (before is not null && before.Parent != this)
        {
            throw new InvalidOperationException("Insert: the reference is not a child of this node.");
        }

        if (ReferenceEquals(child, before))
        {
            return;
        }

        child.Detach();
        var previous = before is null ? LastChild : before.PreviousSibling;
        child.Parent = this;
        child.PreviousSibling = previous;
        child.NextSibling = before;
        if (previous is null)
        {
            FirstChild = child;
        }
        else
        {
            previous.NextSibling = child;
        }

        if (before is null)
        {
            LastChild = child;
        }
        else
        {
            before.PreviousSibling = child;
        }
    }

    /// <summary>Takes the node out of its parent, if it has one.</summary>
    public void Detach()
    {
        if (Parent is not { } parent)
        {
            return;
        }

        if (PreviousSibling is null)
        {
            parent.FirstChild = NextSibling;
        }
        else
        {
            PreviousSibling.NextSibling = NextSibling;
        }

        if (NextSibling is null)
        {
            parent.LastChild = PreviousSibling;
        }
        else
        {
            NextSibling.PreviousSibling = PreviousSibling;
        }

        Parent = null;
        PreviousSibling = null;
        NextSibling = null;
    }

    /// <summary>Takes out every child.</summary>
    public void RemoveChildren()
    {
        while (FirstChild is { } child)
        {
            child.Detach();
        }
    }

    private List<KeyValuePair<string, string>>? OwnAttributes()
    {
        if (sharesAttributes)
        {
            Attributes = new List<KeyValuePair<string, string>>(Attributes!);
            sharesAttributes = false;
        }

        return Attributes;
    }

    /// <summary>
    /// Makes this node and what is in it a template: its clones share the attribute lists, and find the copies of
    /// <paramref name="holes"/>. Before any other thread sees it; a template is only read after that.
    /// </summary>
    public void Seal(List<HtmlNode> holes)
    {
        for (var h = 0; h < holes.Count; h++)
        {
            holes[h].hole = h;
        }

        ShareAttributes();
    }

    private void ShareAttributes()
    {
        sharesAttributes = Attributes is not null;
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            child.ShareAttributes();
        }
    }

    /// <summary>
    /// A copy of this node and what is in it. For a template (see <see cref="Seal"/>), the copy of each hole goes to its
    /// place in <paramref name="holes"/>.
    /// </summary>
    public HtmlNode DeepClone(HtmlNode[]? holes)
    {
        var copy = new HtmlNode(Kind, Tag, Text, Raw, Svg) { sharesAttributes = sharesAttributes };
        copy.Attributes = sharesAttributes || Attributes is null ? Attributes : new List<KeyValuePair<string, string>>(Attributes);
        if (holes is not null && hole >= 0)
        {
            holes[hole] = copy;
        }

        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            copy.Insert(child.DeepClone(holes), null);
        }

        return copy;
    }

    // ---- serialization ----

    public string ToHtml()
    {
        var sb = new StringBuilder();
        Write(sb, null);
        return sb.ToString();
    }

    // selectValue and selectValues: the value, or the set of values, selected in the <select> this node is in, if set.
    internal void Write(StringBuilder sb, string? selectValue, HashSet<string>? selectValues = null)
    {
        switch (Kind)
        {
            case HtmlNodeKind.Text:
                // Template markup is written as is. A text node from the app inside <script>/<style> is the element's
                // source, so it is not entity-escaped, but it must not end the element early.
                if (Raw)
                {
                    sb.Append(Text);
                }
                else if (Parent is { } p && HtmlText.IsRawText(p))
                {
                    HtmlText.EscapeRawText(sb, Text, p.Tag);
                }
                else
                {
                    HtmlText.EscapeText(sb, Text);
                }

                return;
            case HtmlNodeKind.Comment:
                sb.Append("<!--").Append(Text).Append("-->");
                return;
        }

        sb.Append('<').Append(Tag);
        var value = Properties is { } props && props.TryGetValue("value", out var v) ? v as string : null;

        // A file input's value is the browser's (the file binders clear it after each pick): nothing to write.
        if (value is not null && !Svg && Tag == "input" && GetAttribute("type") is { } type
            && string.Equals(type, "file", System.StringComparison.OrdinalIgnoreCase))
        {
            value = null;
        }
        var isTextArea = !Svg && Tag == "textarea";
        if (Attributes is { } attributes)
        {
            foreach (var pair in attributes)
            {
                if (value is not null && pair.Key == "value" && !isTextArea)
                {
                    continue;
                }

                if (pair.Key == "selected" && (selectValue is not null || selectValues is not null))
                {
                    continue;
                }

                if (ClearedByProperty(pair.Key))
                {
                    continue;
                }

                WriteAttribute(sb, pair.Key, pair.Value);
            }
        }

        if (value is not null && !isTextArea && Tag != "select")
        {
            sb.Append(" value=\"");
            HtmlText.EscapeAttribute(sb, value);
            sb.Append('"');
        }

        if (Properties is { } properties)
        {
            foreach (var pair in properties)
            {
                if (pair.Value is true && HtmlText.BooleanAttribute(pair.Key) is { } name && GetAttribute(name) is null)
                {
                    sb.Append(' ').Append(name);
                }
            }
        }

        if (Tag == "option" && (selectValue is not null ? OptionValue() == selectValue : selectValues?.Contains(OptionValue()) == true))
        {
            sb.Append(" selected");
        }

        sb.Append('>');
        if (!Svg && HtmlText.IsVoid(Tag))
        {
            return;
        }

        if (isTextArea && value is not null)
        {
            if (value.Length > 0 && value[0] == '\n')
            {
                sb.Append('\n');
            }

            HtmlText.EscapeText(sb, value);
        }
        else if (FirstChild is not null)
        {
            var select = Tag == "select";
            var childValues = select ? SelectedValues : Tag == "optgroup" ? selectValues : null;
            var childValue = childValues is not null ? null : select ? value : Tag == "optgroup" ? selectValue : null;
            WriteChildren(sb, childValue, childValues);
        }

        sb.Append("</").Append(Tag).Append('>');
    }

    private void WriteChildren(StringBuilder sb, string? selectValue, HashSet<string>? selectValues)
    {
        // The HTML parser joins adjacent text and drops empty text; a <!--nw--> keeps the nodes apart for hydration.
        // <pre> and <textarea> drop one leading newline.
        if (HtmlText.IsRawText(this))
        {
            // Escaped as one text: an end tag split across nodes (template "<" then app "/style>") must not close it.
            var source = new StringBuilder();
            for (var child = FirstChild; child is not null; child = child.NextSibling)
            {
                if (child.Kind == HtmlNodeKind.Text)
                {
                    source.Append(child.Text);
                }
                else
                {
                    child.Write(source, null);
                }
            }

            HtmlText.EscapeRawText(sb, source.ToString(), Tag);
            return;
        }

        var rawText = !Svg && (Tag == "textarea" || Tag == "title");
        var dropsNewline = !Svg && (Tag == "pre" || Tag == "textarea" || Tag == "listing");
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.Kind == HtmlNodeKind.Text)
            {
                if (child.PreviousSibling is null && dropsNewline && child.Text.Length > 0 && child.Text[0] == '\n')
                {
                    sb.Append('\n');
                }

                if (!rawText && (child.Text.Length == 0 || child.PreviousSibling is { Kind: HtmlNodeKind.Text }))
                {
                    sb.Append("<!--nw-->");
                }
            }

            child.Write(sb, selectValue, selectValues);
        }
    }

    private string OptionValue()
    {
        if (Properties is { } props && props.TryGetValue("value", out var v) && v is string s)
        {
            return s;
        }

        if (GetAttribute("value") is { } attribute)
        {
            return HtmlText.Unescape(attribute);
        }

        var sb = new StringBuilder();
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.Kind == HtmlNodeKind.Text)
            {
                sb.Append(child.Raw ? HtmlText.Unescape(child.Text) : child.Text);
            }
        }

        return sb.ToString().Trim();
    }

    // A boolean attribute from the template (<input checked>) that a property set to false turns off.
    private bool ClearedByProperty(string attribute)
    {
        if (Properties is { } properties)
        {
            foreach (var pair in properties)
            {
                if (pair.Value is false && HtmlText.BooleanAttribute(pair.Key) == attribute)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void WriteAttribute(StringBuilder sb, string name, string value)
    {
        sb.Append(' ').Append(name);
        if (value.Length > 0)
        {
            sb.Append("=\"").Append(value).Append('"');
        }
    }
}
