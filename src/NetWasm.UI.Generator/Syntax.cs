using System.Collections.Generic;

namespace NetWasm.UI.Generator;

/// <summary>Raised by the parser/emitter; becomes a diagnostic pointing into the template.</summary>
internal sealed class TemplateException : System.Exception
{
    public TemplateException(string id, string message, int start, int length = 1)
        : base(message)
    {
        Id = id;
        Start = start;
        Length = length;
    }

    public string Id { get; }
    public int Start { get; }
    public int Length { get; }
}

internal sealed class TemplateFile
{
    public List<Directive> Usings { get; } = new();
    public Directive? Namespace { get; set; }
    public List<Directive> CodeBlocks { get; } = new();
    public List<PropDecl> Props { get; } = new();
    public List<InjectDecl> Injects { get; } = new();

    /// <summary><c>@event Action&lt;Item&gt; Choose;</c>: declared component events, each emitted as an <c>On…</c> property.</summary>
    public List<EventDecl> Events { get; } = new();

    /// <summary><c>@typeparam TItem [where TItem : …]</c>: the name and the optional constraint clause.</summary>
    public List<(Directive Name, Directive? Constraint)> TypeParams { get; } = new();
    public List<TNode> Nodes { get; } = new();

    /// <summary>
    /// Top-level blocks beside the root element whose tag a package listed in <c>NetWasmUITemplateBlocks</c>. They are
    /// not part of the component: the package that listed the tag reads them from the <c>.nwui</c> file.
    /// </summary>
    public List<TemplateBlock> Blocks { get; } = new();
}

/// <summary>
/// <c>NwUiElementAttribute</c> metadata on a <c>.nwui</c> file: an attribute (<c>name</c> or <c>name="value"</c>) that a
/// package puts on every element of that template, in its static HTML and on the elements <c>&lt;Link&gt;</c> and
/// <c>&lt;NavLink&gt;</c> create.
/// </summary>
internal sealed class ElementAttribute
{
    private ElementAttribute(string name, string? value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }

    /// <summary>The value; null for a bare attribute.</summary>
    public string? Value { get; }

    /// <summary>The attribute as it is written in the static HTML.</summary>
    public string Html => Value is null ? Name : Name + "=\"" + Value + "\"";

    /// <summary>
    /// Reads <c>name</c>, <c>name=value</c>, <c>name="value"</c> or <c>name='value'</c>; null when
    /// <paramref name="text"/> is null or blank (the feature is off). The name is an HTML attribute name; the value is
    /// plain text without quotes, <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c> or line breaks, so it needs no escaping.
    /// </summary>
    public static ElementAttribute? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var t = text!.Trim();
        var eq = t.IndexOf('=');
        var name = (eq < 0 ? t : t.Substring(0, eq)).Trim();
        string? value = null;
        if (eq >= 0)
        {
            value = t.Substring(eq + 1).Trim();
            if (value.Length >= 2 && (value[0] is '"' or '\'') && value[value.Length - 1] == value[0])
            {
                value = value.Substring(1, value.Length - 2);
            }
        }

        if (!IsName(name))
        {
            throw Invalid(text, $"'{name}' is not an attribute name");
        }

        if (value is not null)
        {
            foreach (var c in value)
            {
                if (c is '"' or '\'' or '&' or '<' or '>' || char.IsControl(c))
                {
                    throw Invalid(text, "the value can't contain quotes, '&', '<', '>' or line breaks");
                }
            }
        }

        return new ElementAttribute(name, value);
    }

    private static bool IsName(string name)
    {
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] is '_' or ':'))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c is '-' or '_' or ':' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static TemplateException Invalid(string text, string why) =>
        new("NWUI003", $"NwUiElementAttribute=\"{text}\" on this template is not a valid attribute: {why}. Use 'name' or 'name=\"value\"'.", 0, 0);
}

/// <summary>A top-level block owned by a package (<c>&lt;docs&gt;…&lt;/docs&gt;</c>): its tag, attributes and raw text.</summary>
internal sealed class TemplateBlock
{
    public TemplateBlock(string tag, int start, int end, string content, int contentStart)
    {
        Tag = tag;
        Start = start;
        End = end;
        Content = content;
        ContentStart = contentStart;
    }

    public string Tag { get; }

    /// <summary>Offset of the <c>&lt;</c> of the start tag in the template.</summary>
    public int Start { get; }

    /// <summary>Offset just after the end tag (or after <c>/&gt;</c> for an empty block).</summary>
    public int End { get; }

    /// <summary>The text between the start and end tags, unchanged: not template code.</summary>
    public string Content { get; }

    /// <summary>Offset of <see cref="Content"/> in the template.</summary>
    public int ContentStart { get; }

    /// <summary>Attributes as written: name, value (null for a bare attribute) and offset of the name.</summary>
    public List<(string Name, string? Value, int Start)> Attributes { get; } = new();
}

/// <summary><c>@inject Type Name</c></summary>
internal sealed class InjectDecl
{
    public InjectDecl(Directive type, Directive name)
    {
        Type = type;
        Name = name;
    }

    public Directive Type { get; }
    public Directive Name { get; }
}

/// <summary><c>@prop Type Name = default;</c>, or <c>@prop required Type Name;</c></summary>
internal sealed class PropDecl
{
    public PropDecl(Directive type, Directive name, Directive? defaultValue, bool required = false)
    {
        Type = type;
        Name = name;
        Default = defaultValue;
        Required = required;
    }

    public Directive Type { get; }
    public Directive Name { get; }
    public Directive? Default { get; }

    /// <summary>Declared with C#'s <c>required</c>: a parent tag that leaves it out doesn't compile.</summary>
    public bool Required { get; }
}

/// <summary>
/// <c>@event Action&lt;Item&gt; Choose;</c>: the component raises <c>Choose</c> through the property <c>OnChoose</c>, and a
/// parent's <c>@onchoose="…"</c> sets that property instead of listening for a DOM event.
/// </summary>
internal sealed class EventDecl
{
    public EventDecl(Directive type, Directive name)
    {
        Type = type;
        Name = name;
    }

    /// <summary>The delegate type, such as <c>Action&lt;Item&gt;</c>.</summary>
    public Directive Type { get; }

    /// <summary>The event name without <c>On</c>, such as <c>Choose</c>.</summary>
    public Directive Name { get; }
}

/// <summary>A piece of user C# with its offset in the template (for #line mapping).</summary>
internal sealed class Directive
{
    public Directive(string code, int start)
    {
        Code = code;
        Start = start;
    }

    public string Code { get; }
    public int Start { get; }
}

internal abstract class TNode
{
    public int Start { get; set; }
}

internal sealed class TText : TNode
{
    public TText(string raw) => Raw = raw;
    public string Raw { get; }
}

/// <summary><c>@expr</c> / <c>@(expr)</c> in content: reactive text.</summary>
internal sealed class TExpr : TNode
{
    public TExpr(Directive code) => Code = code;
    public Directive Code { get; }
}

/// <summary><c>@render(expr)</c>: any Content-convertible value, inserted as-is.</summary>
internal sealed class TRender : TNode
{
    public TRender(Directive code) => Code = code;
    public Directive Code { get; }

    /// <summary>
    /// <c>@render(Header) { … }</c>: content shown whenever the slot renders nothing (it isn't set, or nothing inside it
    /// renders an element or text). Null when there is no block.
    /// </summary>
    public List<TNode>? Fallback { get; set; }
}

internal sealed class TElement : TNode
{
    public TElement(string tag) => Tag = tag;
    public string Tag { get; }
    public int TagStart { get; set; }
    public bool IsComponent => Tag.Length > 0 && char.IsUpper(Tag[0]);
    public List<TAttribute> Attributes { get; } = new();
    public List<TNode> Children { get; } = new();

    /// <summary>
    /// For a copy holding only some of an element's attributes (the ones left after static attributes go into the
    /// template markup): the element as written, with all of them.
    /// </summary>
    public TElement? Origin { get; set; }
}

internal sealed class TAttribute
{
    public TAttribute(string name, int start)
    {
        Name = name;
        Start = start;
    }

    public string Name { get; }
    public int Start { get; }
    public bool HasValue { get; set; }

    /// <summary>For ordinary attributes: literal text and <c>@expr</c> pieces.</summary>
    public List<Segment> Segments { get; } = new();

    /// <summary>For directive attributes (<c>@onclick</c>, <c>@bind</c>…): the C# value.</summary>
    public Directive? Code { get; set; }

    public bool IsDirective => Name.StartsWith("@", System.StringComparison.Ordinal);
}

internal sealed class Segment
{
    public Segment(bool isCode, string text, int start)
    {
        IsCode = isCode;
        Text = text;
        Start = start;
    }

    public bool IsCode { get; }
    public string Text { get; }
    public int Start { get; }
}

internal sealed class TIf : TNode
{
    public List<Branch> Branches { get; } = new();

    /// <summary><c>@if (…) animate-exit { … }</c>: branches animate out (<c>Show.AnimateExit</c>).</summary>
    public bool AnimateExit { get; set; }
}

internal sealed class Branch
{
    /// <summary>Null for the final <c>else</c>.</summary>
    public Directive? Condition { get; set; }
    public List<TNode> Body { get; } = new();
    public int Start { get; set; }
}

internal sealed class TForeach : TNode
{
    public string? Type { get; set; }
    public string Variable { get; set; } = string.Empty;
    public Directive Collection { get; set; } = null!;
    public List<TNode> Body { get; } = new();

    /// <summary><c>@foreach (…) animate-exit { … }</c>: removed items animate out (<c>For.AnimateExit</c>).</summary>
    public bool AnimateExit { get; set; }
}

/// <summary>
/// <c>@switch (expr) { case A: &lt;x/&gt; case B or C: &lt;y/&gt; default: &lt;z/&gt; }</c>: one branch shown at a time, like an
/// <c>@if</c> chain. Each case has one root node; consecutive labels share the next body.
/// </summary>
internal sealed class TSwitch : TNode
{
    public Directive Value { get; set; } = null!;
    public List<SwitchCase> Cases { get; } = new();

    /// <summary><c>@switch (…) animate-exit { … }</c>: branches animate out.</summary>
    public bool AnimateExit { get; set; }
}

internal sealed class SwitchCase
{
    /// <summary>The patterns of the <c>case</c> labels (with any <c>when</c> clause); empty for <c>default</c> alone.</summary>
    public List<Directive> Labels { get; } = new();

    /// <summary>Whether a <c>default:</c> label leads to this body.</summary>
    public bool IsDefault { get; set; }

    public List<TNode> Body { get; } = new();
    public int Start { get; set; }
}
