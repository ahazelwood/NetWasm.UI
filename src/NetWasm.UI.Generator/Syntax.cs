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
/// One attribute of the <c>NwUiElementAttributes</c> metadata on a <c>.nwui</c> file: attributes that packages put on every
/// element of that template, in its static HTML and on the elements <c>&lt;Link&gt;</c> and <c>&lt;NavLink&gt;</c> create.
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
    /// Reads the attributes as they are written in HTML, separated by whitespace: <c>name</c>, <c>name=value</c>,
    /// <c>name="value"</c> or <c>name='value'</c>, so that each package can add its own
    /// (<c>%(NwUiElementAttributes) data-x</c>). Empty when <paramref name="text"/> is null or blank (the feature is
    /// off). Names are HTML attribute names, each at most once in any case; values are plain text without quotes, <c>&amp;</c>,
    /// <c>&lt;</c>, <c>&gt;</c>, <c>;</c>, <c>#</c> or line breaks, so they need no escaping and survive the
    /// <c>.editorconfig</c> the compiler reads them from (where <c>;</c> and <c>#</c> start a comment).
    /// </summary>
    public static IReadOnlyList<ElementAttribute> ParseList(string? text)
    {
        var result = new List<ElementAttribute>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var t = text!;
        var i = 0;
        while (true)
        {
            while (i < t.Length && char.IsWhiteSpace(t[i]))
            {
                i++;
            }

            if (i >= t.Length)
            {
                return result;
            }

            var nameStart = i;
            while (i < t.Length && !char.IsWhiteSpace(t[i]) && t[i] != '=')
            {
                i++;
            }

            var name = t.Substring(nameStart, i - nameStart);
            if (!IsName(name))
            {
                throw Invalid(t, $"'{name}' is not an attribute name");
            }

            string? value = null;
            if (i < t.Length && t[i] == '=')
            {
                i++;
                if (i < t.Length && t[i] is '"' or '\'')
                {
                    var quote = t[i];
                    var end = t.IndexOf(quote, i + 1);
                    if (end < 0)
                    {
                        throw Invalid(t, $"the value of '{name}' has no closing quote");
                    }

                    value = t.Substring(i + 1, end - i - 1);
                    i = end + 1;
                }
                else
                {
                    var valueStart = i;
                    while (i < t.Length && !char.IsWhiteSpace(t[i]))
                    {
                        i++;
                    }

                    value = t.Substring(valueStart, i - valueStart);
                }

                foreach (var c in value)
                {
                    if (c is '"' or '\'' or '&' or '<' or '>' or ';' or '#' || char.IsControl(c))
                    {
                        throw Invalid(t, $"the value of '{name}' can't contain quotes, '&', '<', '>', ';', '#' or line breaks");
                    }
                }
            }

            foreach (var a in result)
            {
                // HTML attribute names ignore case, so 'Data-X data-x' gives the same attribute twice.
                if (string.Equals(a.Name, name, System.StringComparison.OrdinalIgnoreCase))
                {
                    throw Invalid(t, $"'{name}' is given twice");
                }
            }

            result.Add(new ElementAttribute(name, value));
        }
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
        new("NWUI003", $"NwUiElementAttributes=\"{text}\" on this template is not valid: {why}. Write attributes as in HTML, separated by spaces: 'name' or 'name=\"value\"'.", 0, 0);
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

    /// <summary>The C# value was written with the optional '@', which <see cref="Code"/> leaves out.</summary>
    public bool HasAt { get; set; }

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

    /// <summary>The text of the block, braces included: which names it uses (see <c>TemplateEmitter.EmitIf</c>).</summary>
    public string Source { get; set; } = string.Empty;
    public List<TNode> Body { get; } = new();
    public int Start { get; set; }
}

internal sealed class TForeach : TNode
{
    public string? Type { get; set; }
    public string Variable { get; set; } = string.Empty;

    /// <summary>
    /// <c>var (key, value)</c> or <c>(string key, int value)</c> of a loop that takes its items apart, or <c>Item? item</c>:
    /// what is declared from each item, as a statement of the loop's body; null otherwise.
    /// <see cref="Variable"/> is a name of the generated code then.
    /// </summary>
    public Directive? Parts { get; set; }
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
