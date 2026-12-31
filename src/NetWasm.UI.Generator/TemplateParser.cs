using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>Parses a <c>.nwui</c> template (HTML-like markup with Razor-style <c>@</c> transitions).</summary>
internal sealed class TemplateParser
{
    private static readonly HashSet<string> VoidElements = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    private static readonly Regex ForeachHeader = new(
        @"^\s*(?<type>.+?)\s+(?<name>@?[\p{L}_][\p{L}\p{N}_]*)\s+in\s+(?<expr>[\s\S]+?)\s*$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// How deep the constructs that nest C# in the generated code may nest: <c>@if</c>/<c>else</c>/<c>@foreach</c>
    /// blocks, components and <c>&lt;template&gt;</c> elements (slots, and native templates, whose content is
    /// built in code). Each one is a lambda or call inside the one around it, and the C# compiler binding that
    /// code is the tight bound: on a 1 MB stack it reports CS8078 for components nested about 100 deep and
    /// overflows for <c>@if</c> blocks about 170 deep. Past it the template gets an NWUI002 error at the
    /// element or block that went over. These levels count towards <see cref="MaxDepth"/> too.
    /// </summary>
    internal const int MaxCodeDepth = 64;

    /// <summary>
    /// How deep anything may nest: every element and block, including plain HTML/SVG elements. Static markup
    /// doesn't nest the generated C# (it becomes one HTML string plus a flat list of holes), so deeply nested
    /// <c>&lt;div&gt;</c>/<c>&lt;g&gt;</c> from pasted HTML or exported SVG is only bounded by the parser and
    /// emitter recursing once or more per level. On a 1 MB stack the stack checks below trip at about 390
    /// levels of <c>&lt;div&gt;</c> with a Debug build of the generator and about 680 with a Release build,
    /// so 256 leaves room on both and turns anything deeper into an NWUI002 error instead of a stack overflow,
    /// which can't be caught and takes the compiler down. <c>EnsureSufficientExecutionStack</c> in the parser
    /// and emitter is the backstop for hosts with smaller stacks.
    /// </summary>
    internal const int MaxDepth = 256;

    private readonly string s;
    private int pos;
    private int depth;
    private int codeDepth;

    // Each '@switch' parsed so far, by the position of its '@', with the position after its '}' (see ParseSwitch).
    private readonly Dictionary<int, (TSwitch Node, int End)> parsedSwitches = new();

    // Caches for AtCompleteCaseLabel: the end of the line from 'lineEndFrom' on, and the next ':' from 'colonFrom' on.
    private int lineEndFrom = int.MaxValue;
    private int lineEndAt = -1;
    private int colonFrom = int.MaxValue;
    private int colonAt = -1;

    // Tags of the top-level blocks packages own (NetWasmUITemplateBlocks); null when none are listed.
    private readonly ISet<string>? blockTags;

    private TemplateParser(string text, ISet<string>? blockTags)
    {
        s = text;
        this.blockTags = blockTags;
    }

    public static TemplateFile Parse(string text) => Parse(text, (ISet<string>?)null);

    /// <param name="blocks">
    /// <c>NetWasmUITemplateBlocks</c>: tag names separated by <c>;</c>. A top-level element with one of these tags,
    /// beside the root element, is a <see cref="TemplateBlock"/>: raw text left out of the component. Null or empty:
    /// none, as before.
    /// </param>
    public static TemplateFile Parse(string text, string? blocks) => Parse(text, BlockTags(blocks));

    private static TemplateFile Parse(string text, ISet<string>? blockTags)
    {
        var file = ParseOnce(text, blockTags);
        if (file.Blocks.Count > 0 && file.Nodes.TrueForAll(static n => n is TText t && string.IsNullOrWhiteSpace(t.Raw)))
        {
            // Only blocks and no root element: the template compiles as it did before the tag was listed, so a
            // template that is a single <docs> element stays one.
            file = ParseOnce(text, null);
        }

        return file;
    }

    private static TemplateFile ParseOnce(string text, ISet<string>? blockTags)
    {
        var parser = new TemplateParser(text, blockTags);
        var file = new TemplateFile();
        parser.ParseNodes(file.Nodes, file, inBlock: false, closingTag: null);
        return file;
    }

    /// <summary>
    /// The tag names of <c>NetWasmUITemplateBlocks</c>, matched ignoring case as in HTML (<c>style</c> lists
    /// <c>&lt;style&gt;</c>, <c>&lt;STYLE&gt;</c> and <c>&lt;Style&gt;</c>), separated by <c>;</c>, <c>,</c> or whitespace: the
    /// build passes the list with <c>,</c>, since <c>;</c> starts a comment in the <c>.editorconfig</c> the compiler reads
    /// it from. Null when there are none.
    /// </summary>
    internal static ISet<string>? BlockTags(string? blocks)
    {
        if (string.IsNullOrWhiteSpace(blocks))
        {
            return null;
        }

        var tags = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var part in blocks!.Split(new[] { ';', ',', ' ', '\t', '\r', '\n' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            var tag = part.Trim();
            if (tag.Length > 0)
            {
                tags.Add(tag);
            }
        }

        return tags.Count > 0 ? tags : null;
    }

    /// <summary>
    /// Parses markup until EOF, a '}' (when <paramref name="inBlock"/>) or a closing tag. With
    /// <paramref name="inSwitch"/> (the body of a <c>@switch</c> case) it also stops before the next <c>case</c> or
    /// <c>default</c> label, and skips a Razor-style <c>break;</c>.
    /// </summary>
    private void ParseNodes(List<TNode> nodes, TemplateFile? file, bool inBlock, TElement? closingTag, SwitchScope? inSwitch = null)
    {
        // Backstop after MaxDepth, for a host whose generator thread has a small stack: throws a
        // catchable InsufficientExecutionStackException (reported by TemplateCompiler) instead of overflowing.
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var text = new StringBuilder();
        var textStart = pos;

        // Where a word starts although no space precedes it: the start of the body ('case 1:break;') and right after a
        // comment ('<p/>@* x *@case 2:').
        var wordStart = pos;

        void FlushText()
        {
            // In a block ('@if (x) { <p/> }' on one line), spaces right after the '{' only separate; they aren't
            // content. (On several lines they collapse anyway, because they contain a newline.)
            if (inBlock && nodes.Count == 0 && text.ToString().Trim().Length == 0)
            {
                text.Clear();
            }

            if (text.Length > 0)
            {
                nodes.Add(new TText(text.ToString()) { Start = textStart });
                text.Clear();
            }
        }

        // The text read before a case body's end (the next label or a 'break;'): kept when it is content, dropped when it
        // is only the space that separates (on one line, "<p/> case 2:" or "<p/> break;" would otherwise give the
        // case a second, whitespace root).
        void EndCaseText(bool isContent)
        {
            if (!isContent)
            {
                text.Clear();
            }

            FlushText();
        }

        while (pos < s.Length)
        {
            var c = s[pos];
            if (text.Length == 0)
            {
                textStart = pos;
            }

            if (c == '<')
            {
                if (StartsWith("<!--"))
                {
                    var end = s.IndexOf("-->", pos + 4, System.StringComparison.Ordinal);
                    if (end < 0)
                    {
                        throw Error("Unterminated HTML comment.", pos, 4);
                    }

                    pos = end + 3;
                    wordStart = pos;
                    continue;
                }

                if (StartsWith("</"))
                {
                    FlushText();
                    if (closingTag is null)
                    {
                        var nameEnd = ScanTagName(pos + 2);
                        var name = s.Substring(pos + 2, nameEnd - pos - 2);
                        throw Error($"Unexpected closing tag '</{name}>'.{VoidClosingTagHint(name)}", pos, nameEnd - pos + 1);
                    }

                    return;
                }

                if (pos + 1 < s.Length && char.IsLetter(s[pos + 1]))
                {
                    FlushText();
                    if (file is not null && blockTags is not null && BlockTagAt(pos) is { } tag)
                    {
                        // A top-level block a package owns: raw text, not markup, and not part of the component.
                        file.Blocks.Add(ParseBlock(tag));
                        continue;
                    }

                    nodes.Add(ParseElement(file));
                    continue;
                }

                text.Append(c);
                pos++;
                continue;
            }

            if (c == '}' && inBlock)
            {
                if (text.ToString().Trim().Length == 0)
                {
                    // Likewise the spaces right before a block's '}' (or the switch's, after its last case).
                    text.Clear();
                }

                FlushText();
                return;
            }

            // In a case body, a label only counts where a word can start: after a space, markup, a comment or at the
            // start of the body (not inside text such as "showcase:").
            if (inSwitch is not null && c is 'c' or 'd' or 'b' or '@'
                && (pos == wordStart || char.IsWhiteSpace(s[pos - 1]) || s[pos - 1] is '>' or '}'))
            {
                var where = LabelPositionHere(nodes, text, out var hasText);
                if (LabelStartsHere(where, inSwitch))
                {
                    inSwitch.StoppedMidLine = where == LabelPosition.MidLine && s[pos] != '@';
                    EndCaseText(hasText);
                    return;
                }

                // Razor requires 'break;' after a case; here it is optional and means nothing. After text or an
                // expression it only counts when the switch's '}' or a label that counts there follows, so "take a
                // break; then …" stays text.
                if (StartsWithKeyword("break") && AtBreak(where != LabelPosition.AfterMarkup, inSwitch, out var labelMidLine) is var after && after > 0)
                {
                    EndCaseText(hasText);
                    pos = after;
                    if (where == LabelPosition.AfterMarkup)
                    {
                        continue;
                    }

                    // AtBreak checked that the '}' or a label follows: end the body here, so that the label is judged
                    // by where it stands after the 'break;' and not as if it came right after markup.
                    SkipWhitespaceAndComments();
                    inSwitch.StoppedMidLine = labelMidLine;
                    return;
                }
            }

            if (c == '@')
            {
                if (StartsWith("@@"))
                {
                    text.Append('@');
                    pos += 2;
                    continue;
                }

                if (StartsWith("@*"))
                {
                    var end = s.IndexOf("*@", pos + 2, System.StringComparison.Ordinal);
                    if (end < 0)
                    {
                        throw Error("Unterminated Razor comment '@* … *@'.", pos, 2);
                    }

                    pos = end + 2;
                    wordStart = pos;
                    continue;
                }

                // e-mail addresses and the like: "a@b" stays text.
                if (pos > 0 && char.IsLetterOrDigit(s[pos - 1]))
                {
                    text.Append(c);
                    pos++;
                    continue;
                }

                FlushText();
                ParseTransition(nodes, file);
                continue;
            }

            text.Append(c);
            pos++;
        }

        FlushText();
        if (inBlock)
        {
            throw Error("Missing '}' to close the block.", textStart, 1);
        }

        if (closingTag is not null)
        {
            throw Error($"Element <{closingTag.Tag}> is never closed.{VoidComponentHint(closingTag)}", closingTag.Start, closingTag.Tag.Length + 1);
        }
    }

    /// <summary>
    /// For a capitalized tag that is also the name of a void HTML element (<c>&lt;Input&gt;</c>, <c>&lt;Br&gt;</c>):
    /// why it needs a closing tag. A capital letter makes it a component, which is not void, so the HTML element has to be
    /// written in lower case. Not for <c>&lt;Link&gt;</c>, the router's component: <c>&lt;link&gt;</c> is no link to a page.
    /// Empty for any other tag.
    /// </summary>
    private static string VoidComponentHint(TElement element) =>
        element.IsComponent && VoidElements.Contains(element.Tag)
            ? $" A tag starting with a capital letter is a component, so <{element.Tag}> needs '/>' or '</{element.Tag}>'."
                + (element.Tag == "Link" ? string.Empty : $" For the HTML element, write <{element.Tag.ToLowerInvariant()}>.")
            : string.Empty;

    /// <summary>
    /// For a closing tag that doesn't match its start tag: why, when the cause is likely to be a tag written in another
    /// case (<c>&lt;p&gt;…&lt;/P&gt;</c>) or the closing tag of a void element (<c>&lt;link&gt;…&lt;/link&gt;</c>).
    /// Empty for any other mismatch.
    /// </summary>
    private static string ClosingTagHint(string open, string close) =>
        string.Equals(open, close, System.StringComparison.OrdinalIgnoreCase)
            ? $" Tag names are case-sensitive in .nwui templates, so <{open}> is closed by '</{open}>'."
            : VoidClosingTagHint(close);

    /// <summary>
    /// For the closing tag of a void HTML element (<c>&lt;/br&gt;</c>, <c>&lt;/link&gt;</c>): void elements have none.
    /// <c>&lt;link&gt;</c> is also what the router's <c>&lt;Link&gt;</c> becomes when written in lower case.
    /// </summary>
    private static string VoidClosingTagHint(string close)
    {
        if (!VoidElements.Contains(close))
        {
            return string.Empty;
        }

        var hint = $" <{close.ToLowerInvariant()}> is a void HTML element, so it has no closing tag; remove '</{close}>'.";
        return string.Equals(close, "link", System.StringComparison.OrdinalIgnoreCase)
            ? hint + " For a router link, write <Link href=\"…\">…</Link>."
            : hint;
    }

    private void ParseTransition(List<TNode> nodes, TemplateFile? file)
    {
        var at = pos;
        pos++; // '@'
        if (pos >= s.Length)
        {
            throw Error("Expected an expression after '@'.", at);
        }

        if (s[pos] == '(')
        {
            var end = CSharpScanner.SkipBalanced(s, pos);
            if (end < 0)
            {
                throw Error("Unbalanced parentheses in '@( … )'.", at, 2);
            }

            nodes.Add(new TExpr(new Directive(s.Substring(pos + 1, end - pos - 2), pos + 1)) { Start = at });
            pos = end;
            return;
        }

        if (!CSharpScanner.IsIdentStart(s[pos]))
        {
            throw Error("Unexpected '@'. Use '@@' for a literal '@'.", at);
        }

        var identEnd = CSharpScanner.ScanIdent(s, pos);
        var keyword = s.Substring(pos, identEnd - pos);
        switch (keyword)
        {
            case "if":
                pos = identEnd;
                nodes.Add(ParseIf(at, file));
                return;
            case "foreach":
                pos = identEnd;
                nodes.Add(ParseForeach(at, file));
                return;
            case "switch":
                pos = identEnd;
                nodes.Add(ParseSwitch(at));
                return;
            case "render":
                {
                    pos = identEnd;
                    SkipSpaces();
                    if (pos >= s.Length || s[pos] != '(')
                    {
                        throw Error("Expected '(' after '@render'.", at, 7);
                    }

                    var end = CSharpScanner.SkipBalanced(s, pos);
                    if (end < 0)
                    {
                        throw Error("Unbalanced parentheses in '@render( … )'.", at, 7);
                    }

                    var render = new TRender(new Directive(s.Substring(pos + 1, end - pos - 2), pos + 1)) { Start = at };
                    pos = end;

                    // '@render(Header) { … }': fallback content for when the slot renders nothing. Only spaces and tabs
                    // may separate the ')' from the '{', so text that starts with '{' on the next line stays text.
                    var save = pos;
                    SkipSpaces();
                    if (pos < s.Length && s[pos] == '{')
                    {
                        render.Fallback = new List<TNode>();
                        ParseBlock(render.Fallback, "@render( … )");
                    }
                    else
                    {
                        pos = save;
                    }

                    nodes.Add(render);
                    return;
                }

            case "code":
            case "using":
            case "namespace":
            case "prop":
            case "inject":
            case "event":
            case "typeparam":
                if (file is null)
                {
                    throw Error($"'@{keyword}' is only allowed at the top level of a template.", at, keyword.Length + 1);
                }

                pos = identEnd;
                ParseTopLevelDirective(keyword, at, file);
                return;
            case "else":
                throw Error("'@else' without a matching '@if'.", at, 5);
            case "case":
            case "default":
                throw Error($"'{keyword}' outside a '@switch' block.", at, keyword.Length + 1);
            case "for":
            case "while":
            case "do":
            case "functions":
            case "page":
                throw new TemplateException("NWUI003", $"'@{keyword}' is not supported in .nwui templates (supported: @if, @foreach, @switch, @render, @code, @prop, @inject, @event, @typeparam, @using, @namespace).", at, keyword.Length + 1);
        }

        var exprEnd = CSharpScanner.ScanImplicit(s, pos);
        if (exprEnd < 0)
        {
            throw Error("Unbalanced brackets in expression.", at);
        }

        nodes.Add(new TExpr(new Directive(s.Substring(pos, exprEnd - pos), pos)) { Start = at });
        pos = exprEnd;
    }

    private void ParseTopLevelDirective(string keyword, int at, TemplateFile file)
    {
        if (keyword == "code")
        {
            SkipWhitespace();
            if (pos >= s.Length || s[pos] != '{')
            {
                throw Error("Expected '{' after '@code'.", at, 5);
            }

            var end = CSharpScanner.SkipBalanced(s, pos);
            if (end < 0)
            {
                throw Error("Unbalanced braces in '@code { … }'.", at, 5);
            }

            file.CodeBlocks.Add(new Directive(s.Substring(pos + 1, end - pos - 2), pos + 1));
            pos = end;
            return;
        }

        SkipSpaces();
        var lineEnd = s.IndexOf('\n', pos);
        if (lineEnd < 0)
        {
            lineEnd = s.Length;
        }

        var value = s.Substring(pos, lineEnd - pos).Trim().TrimEnd(';').Trim();
        if (value.Length == 0)
        {
            throw Error($"Expected a name after '@{keyword}'.", at, keyword.Length + 1);
        }

        if (keyword == "prop")
        {
            // '@prop required string Title;' declares a C# required member: a parent must set it.
            var required = value.StartsWith("required ", System.StringComparison.Ordinal);
            if (required)
            {
                var rest = value.Substring(9).TrimStart();
                var decl = ParseProp(rest, s.IndexOf(rest, pos, System.StringComparison.Ordinal), at, keyword);
                if (decl.Default is not null)
                {
                    throw Error("A required '@prop' cannot have a default value: the parent always sets it.", decl.Default.Start, decl.Default.Code.Length);
                }

                file.Props.Add(new PropDecl(decl.Type, decl.Name, null, required: true));
            }
            else
            {
                file.Props.Add(ParseProp(value, pos, at, keyword));
            }

            pos = lineEnd;
            return;
        }

        if (keyword == "event")
        {
            var decl = ParseProp(value, pos, at, keyword);
            if (decl.Default is not null)
            {
                throw Error("'@event' cannot have a value; the parent sets the handler.", decl.Default.Start, decl.Default.Code.Length);
            }

            var name = decl.Name.Code;
            if (name.Length > 2 && name.StartsWith("On", System.StringComparison.Ordinal) && char.IsUpper(name[2]))
            {
                throw Error($"Name the event without 'On': '@event {decl.Type.Code} {name.Substring(2)};' emits the property '{name}'.", decl.Name.Start, name.Length);
            }

            if (!char.IsUpper(name[0]))
            {
                throw Error($"Event names start with a capital letter, e.g. '@event {decl.Type.Code} {char.ToUpperInvariant(name[0])}{name.Substring(1)};'.", decl.Name.Start, name.Length);
            }

            // '@onclick' on a component tag is a DOM listener (modifiers, a DomEvent argument, handlers add up), so an
            // event named after a DOM event could never be set from a template.
            if (TemplateEmitter.IsDomEvent(name))
            {
                throw Error($"'{name}' is a DOM event: '@on{name.ToLowerInvariant()}' on a component tag listens for the DOM event, so this event couldn't be set from a template. Choose another name, one that says what happened in the component (e.g. 'Picked' or 'Dismissed').", decl.Name.Start, name.Length);
            }

            foreach (var e in file.Events)
            {
                if (e.Name.Code == name)
                {
                    throw Error($"Event '{name}' is declared more than once.", decl.Name.Start, name.Length);
                }
            }

            file.Events.Add(new EventDecl(decl.Type, decl.Name));
            pos = lineEnd;
            return;
        }

        if (keyword == "inject")
        {
            var decl = ParseProp(value, pos, at, keyword);
            if (decl.Default is not null)
            {
                throw Error("'@inject' cannot have a default value; register the service with Services.Add/AddLazy instead.", at, 7);
            }

            file.Injects.Add(new InjectDecl(decl.Type, decl.Name));
            pos = lineEnd;
            return;
        }

        if (keyword == "typeparam")
        {
            var nameEnd = CSharpScanner.IsIdentStart(value[0]) ? CSharpScanner.ScanIdent(value, 0) : 0;
            var rest = value.Substring(nameEnd).Trim();
            if (nameEnd == 0 || (rest.Length > 0 && !rest.StartsWith("where ", System.StringComparison.Ordinal)))
            {
                throw Error("Expected '@typeparam TItem' or '@typeparam TItem where TItem : constraint'.", at, keyword.Length + 1);
            }

            var name = value.Substring(0, nameEnd);
            foreach (var (existing, _) in file.TypeParams)
            {
                if (existing.Code == name)
                {
                    throw Error($"Type parameter '{name}' is declared more than once.", pos, nameEnd);
                }
            }

            var valueStart = s.IndexOf(value, pos, System.StringComparison.Ordinal);
            file.TypeParams.Add((new Directive(name, valueStart), rest.Length == 0 ? null : new Directive(rest, valueStart + value.IndexOf(rest, nameEnd, System.StringComparison.Ordinal))));
            pos = lineEnd;
            return;
        }

        var d = new Directive(value, pos);
        if (keyword == "using")
        {
            file.Usings.Add(d);
        }
        else
        {
            file.Namespace = d;
        }

        pos = lineEnd;
    }

    /// <summary><c>Type Name</c> or <c>Type Name = default</c>; <paramref name="start"/> is the offset of <paramref name="decl"/>.</summary>
    private PropDecl ParseProp(string decl, int start, int at, string keyword)
    {
        var depth = 0;
        var eq = -1;
        for (var i = 0; i < decl.Length && eq < 0; i++)
        {
            switch (decl[i])
            {
                case '<' or '(' or '[' or '{':
                    depth++;
                    break;
                case '>' or ')' or ']' or '}':
                    depth--;
                    break;
                case '=' when depth == 0:
                    eq = i;
                    break;
            }
        }

        var left = (eq < 0 ? decl : decl.Substring(0, eq)).TrimEnd();
        var nameStart = left.Length;
        while (nameStart > 0 && CSharpScanner.IsIdentPart(left[nameStart - 1]))
        {
            nameStart--;
        }

        var name = left.Substring(nameStart);
        var type = left.Substring(0, nameStart).Trim();
        if (name.Length == 0 || !CSharpScanner.IsIdentStart(name[0]) || type.Length == 0)
        {
            throw Error(keyword == "prop"
                ? "Expected '@prop Type Name' or '@prop Type Name = default'."
                : $"Expected '@{keyword} Type Name'.", at, keyword.Length + 1);
        }

        Directive? defaultValue = null;
        if (eq >= 0)
        {
            var raw = decl.Substring(eq + 1);
            var code = raw.Trim();
            if (code.Length == 0)
            {
                throw Error($"Expected a default value after '=' in '@{keyword} {left}'.", start + eq, 1);
            }

            defaultValue = new Directive(code, start + eq + 1 + (raw.Length - raw.TrimStart().Length));
        }

        return new PropDecl(new Directive(type, start), new Directive(name, start + nameStart), defaultValue);
    }

    private TIf ParseIf(int at, TemplateFile? file)
    {
        var node = new TIf { Start = at };
        var branch = new Branch { Start = at, Condition = ParseParenthesized("@if") };
        node.AnimateExit = ParseAnimateExit();
        ParseBlock(branch.Body, "@if");
        node.Branches.Add(branch);

        while (true)
        {
            var save = pos;
            SkipWhitespace();
            if (StartsWith("@else"))
            {
                pos++;
            }

            if (!StartsWithKeyword("else"))
            {
                pos = save;
                return node;
            }

            var elseAt = pos;
            pos += 4;
            SkipWhitespace();
            if (StartsWithKeyword("if"))
            {
                pos += 2;
                var b = new Branch { Start = elseAt, Condition = ParseParenthesized("else if") };
                ParseBlock(b.Body, "else if");
                node.Branches.Add(b);
                continue;
            }

            var last = new Branch { Start = elseAt };
            ParseBlock(last.Body, "else");
            node.Branches.Add(last);
            return node;
        }
    }

    /// <summary>
    /// <c>@switch (expr) [animate-exit] { case P: body … default: body }</c>. A label is <c>case</c>, a C# pattern
    /// (with an optional <c>when</c> clause) and a colon. Labels in a row share the body that follows them.
    /// </summary>
    /// <remarks>
    /// A <c>default:</c> in the middle of a line of text is the default label only when the switch has no default in
    /// a firm position (see <see cref="LabelPosition"/>), and of several such candidates only the last one. That needs
    /// the whole switch, so the body is parsed once accepting every mid-line candidate and, when that was wrong, once
    /// more accepting only the right one (or none). Parsed switches are kept by position, so a nested switch is parsed
    /// once however often its parents are, and the cost stays linear.
    /// </remarks>
    private TSwitch ParseSwitch(int at)
    {
        if (parsedSwitches.TryGetValue(at, out var known))
        {
            pos = known.End;
            return known.Node;
        }

        var value = ParseParenthesized("@switch");
        var animateExit = ParseAnimateExit();
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '{')
        {
            throw Error("Expected '{' after '@switch (…)'.", System.Math.Min(pos, s.Length - 1));
        }

        // The cases nest the generated C# like an @if block's branches do (see MaxCodeDepth). A nested switch
        // parsed again comes from parsedSwitches above, so the counters move once per switch.
        Enter(pos, 1, code: true);
        pos++;
        var bodyStart = pos;
        var scope = new SwitchScope();
        var (node, defaults) = ParseSwitchBody(at, scope);
        var firm = defaults.FindAll(d => d.Firm);
        var midLine = defaults.FindAll(d => !d.Firm);
        if (midLine.Count > 0 && (firm.Count > 0 || midLine.Count > 1))
        {
            // A firm default wins over every mid-line one; otherwise the last mid-line one is the label. The others
            // are text, so parse the body again with only that one (or none) accepted.
            scope = new SwitchScope { MidLineDefault = firm.Count > 0 ? -1 : midLine[midLine.Count - 1].Start };
            pos = bodyStart;
            (node, defaults) = ParseSwitchBody(at, scope);
        }

        if (defaults.Count > 1)
        {
            throw Error("A '@switch' has more than one 'default' label.", defaults[1].Start, 7);
        }

        Leave(code: true);
        node.Value = value;
        node.AnimateExit = animateExit;
        parsedSwitches[at] = (node, pos);
        return node;
    }

    // The cases of a '@switch' after its '{', up to and including its '}', and where each 'default' label is.
    private (TSwitch Node, List<(int Start, bool Firm)> Defaults) ParseSwitchBody(int at, SwitchScope scope)
    {
        var node = new TSwitch { Start = at };
        var defaults = new List<(int Start, bool Firm)>();
        SwitchCase? pending = null;
        while (true)
        {
            // Comments may sit anywhere spaces may: before the first label, between labels, after the last case.
            SkipWhitespaceAndComments();
            if (pos >= s.Length)
            {
                throw Error("Missing '}' to close the '@switch' block.", at, 7);
            }

            if (s[pos] == '}')
            {
                if (pending is not null)
                {
                    throw Error("A 'case' label needs content after it.", pending.Start, 4);
                }

                pos++;
                break;
            }

            // Whether a case body just ended at this label in the middle of a line of text (read once, then reset).
            var midLine = scope.StoppedMidLine;
            scope.StoppedMidLine = false;
            if (StartsWith("@case") || StartsWith("@default"))
            {
                pos++; // '@case' reads like the other blocks; accept it.
                midLine = false;
            }

            var labelStart = pos;
            pending ??= new SwitchCase { Start = labelStart };
            if (StartsWithKeyword("case"))
            {
                pos += 4;
                pending.Labels.Add(ParsePattern(labelStart));
            }
            else if (StartsWithKeyword("default"))
            {
                pos += 7;
                SkipSpaces(); // 'default   :', as labels lined up in a column have
                if (pos >= s.Length || s[pos] != ':')
                {
                    throw Error("Expected ':' after 'default'.", labelStart, 7);
                }

                pos++;
                defaults.Add((labelStart, !midLine));
                pending.IsDefault = true;
            }
            else
            {
                throw Error("Expected 'case' or 'default' in a '@switch' block.", pos, 1);
            }

            // Another label straight after this one (comments between them allowed) shares the same body.
            SkipWhitespaceAndComments();
            if (AtSwitchLabel())
            {
                continue;
            }

            ParseNodes(pending.Body, null, inBlock: true, closingTag: null, inSwitch: scope);
            node.Cases.Add(pending);
            pending = null;
        }

        if (node.Cases.Count == 0)
        {
            throw Error("A '@switch' needs at least one 'case' or 'default'.", at, 7);
        }

        return (node, defaults);
    }

    /// <summary>The state a <c>@switch</c> shares with the parsing of its case bodies.</summary>
    private sealed class SwitchScope
    {
        /// <summary>
        /// Which mid-line <c>default:</c> is a label: null for every one (the first pass), -1 for none, otherwise
        /// the position of the one that is.
        /// </summary>
        public int? MidLineDefault { get; set; }

        /// <summary>Set by a case body that ended at a label standing in the middle of a line of text.</summary>
        public bool StoppedMidLine { get; set; }

        public bool AcceptsMidLineDefault(int at) => MidLineDefault is null || MidLineDefault == at;
    }

    /// <summary>
    /// Where a word in a case body stands, which decides how much it takes to be read as the next label. Prose in a
    /// text body may contain "case" or "default:", and the label must not swallow it.
    /// </summary>
    private enum LabelPosition
    {
        /// <summary>At the start of the body or right after markup: any <c>case</c>/<c>default</c> is a label, so a malformed one gets the label's error.</summary>
        AfterMarkup,

        /// <summary>After text, first on a new line: a complete label (<c>case</c> + a C# pattern + <c>:</c>, or <c>default:</c>).</summary>
        LineStart,

        /// <summary>
        /// In the middle of a line of text (or after an expression): a complete label whose pattern looks like code
        /// (<see cref="IsProse"/>), or a <c>default:</c> the switch accepts there.
        /// </summary>
        MidLine,
    }

    /// <summary>
    /// The position of the word at 'pos' in a case body; <paramref name="text"/> is the text read since the last node,
    /// and <paramref name="hasText"/> says whether it holds more than whitespace. Only the trailing whitespace is
    /// read (a word starts after it), so that a long text body full of "case" isn't copied once per word.
    /// </summary>
    private static LabelPosition LabelPositionHere(List<TNode> nodes, StringBuilder text, out bool hasText)
    {
        var i = text.Length - 1;
        var lineBreak = false;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            lineBreak |= text[i] == '\n';
            i--;
        }

        hasText = i >= 0;
        if (!hasText && !(nodes.Count > 0 && nodes[nodes.Count - 1] is TExpr))
        {
            return LabelPosition.AfterMarkup;
        }

        return lineBreak ? LabelPosition.LineStart : LabelPosition.MidLine;
    }

    // Whether the next label starts at 'pos', a word start in a case body at the given position.
    private bool LabelStartsHere(LabelPosition where, SwitchScope scope)
    {
        if (s[pos] == '@' || where == LabelPosition.AfterMarkup)
        {
            // '@case' and '@default' are always labels (the escape for text that would not be one).
            return AtSwitchLabel();
        }

        if (StartsWithKeyword("default"))
        {
            return AtDefaultColon() && (where == LabelPosition.LineStart || scope.AcceptsMidLineDefault(pos));
        }

        return AtCompleteCaseLabel(requireCode: where == LabelPosition.MidLine);
    }

    // At 'default', spaces or tabs and a ':' (not '::').
    private bool AtDefaultColon()
    {
        if (!StartsWithKeyword("default"))
        {
            return false;
        }

        var p = pos + 7;
        while (p < s.Length && s[p] is ' ' or '\t')
        {
            p++;
        }

        return p < s.Length && s[p] == ':' && (p + 1 >= s.Length || s[p + 1] != ':');
    }

    // At 'case' or 'default' followed by a pattern or ':' (also with a leading '@').
    private bool AtSwitchLabel()
    {
        var save = pos;
        if (pos < s.Length && s[pos] == '@')
        {
            pos++;
        }

        var result = StartsWithKeyword("case") || StartsWithKeyword("default");
        pos = save;
        return result;
    }

    /// <summary>
    /// In the middle of a line, the longest pattern looked for after "case". Longer ones still work at the start of a
    /// line or after markup; the cap keeps text full of the word "case" from being scanned again for each one.
    /// </summary>
    private const int MaxMidLinePattern = 256;

    /// <summary>
    /// After text in a case body: whether a whole <c>case</c> label starts here, <c>case</c> + a pattern that parses
    /// as C# + <c>:</c>, all on one line. With <paramref name="requireCode"/> (in the middle of a line) the pattern
    /// must also look like code rather than words (<see cref="IsProse"/>): "in case of doubt:" stays text, while
    /// "case 1: One case 2: Two" has two cases.
    /// </summary>
    private bool AtCompleteCaseLabel(bool requireCode)
    {
        if (!StartsWithKeyword("case"))
        {
            return false;
        }

        // Only this line can hold the pattern. Look for a ':' first, cheaply, before scanning C# on a copy of it.
        var start = pos + 4;
        var limit = LineEnd(start);
        if (requireCode)
        {
            limit = System.Math.Min(limit, start + MaxMidLinePattern);
        }

        var firstColon = NextColon(start);
        if (firstColon < 0 || firstColon >= limit)
        {
            return false;
        }

        var line = s.Substring(start, limit - start);
        var q = 0;
        while (true)
        {
            var colon = CSharpScanner.ScanUntil(line, q, ':');
            if (colon < 0)
            {
                return false;
            }

            if (colon + 1 < line.Length && line[colon + 1] == ':')
            {
                q = colon + 2; // 'global::'
                continue;
            }

            var pattern = line.Substring(0, colon);
            if (pattern.Trim().Length == 0)
            {
                return false;
            }

            if (SyntaxFactory.ParseStatement("switch (x) { case " + pattern + ": break; }") is not SwitchStatementSyntax { Sections.Count: 1 } statement
                || statement.ContainsDiagnostics
                || statement.Sections[0].Labels.Count != 1)
            {
                return false;
            }

            return !requireCode || !IsProse(statement.Sections[0].Labels[0]);
        }
    }

    /// <summary>
    /// Whether a label's pattern reads as words: plain names (<c>case closed:</c>, <c>case of doubt:</c>, a type and a
    /// variable to C#), also joined by <c>not</c>, <c>and</c>, <c>or</c> (<c>case not sure:</c>, <c>case you or I:</c>),
    /// without a <c>when</c> clause. It looks like code once a part is code: a literal, a dotted or generic name, a
    /// relational, parenthesised, property or list pattern, <c>var</c> or <c>_</c> (<c>case not null:</c>,
    /// <c>case &gt; 0 and &lt; 10:</c>, <c>case 1 or 2:</c>).
    /// </summary>
    private static bool IsProse(SwitchLabelSyntax label) => label switch
    {
        CaseSwitchLabelSyntax c => IsWord(c.Value),
        CasePatternSwitchLabelSyntax { WhenClause: null } p => IsProsePattern(p.Pattern),
        _ => false,
    };

    private static bool IsProsePattern(PatternSyntax pattern) => pattern switch
    {
        ConstantPatternSyntax c => IsWord(c.Expression),
        TypePatternSyntax t => IsWord(t.Type),
        DeclarationPatternSyntax { Designation: SingleVariableDesignationSyntax } d => IsWord(d.Type),
        UnaryPatternSyntax u => IsProsePattern(u.Pattern),
        BinaryPatternSyntax b => IsProsePattern(b.Left) && IsProsePattern(b.Right),
        _ => false,
    };

    // A plain word: a name, or 'this'/'base', which C# reads as expressions ("this and that").
    private static bool IsWord(ExpressionSyntax e) => e is IdentifierNameSyntax or ThisExpressionSyntax or BaseExpressionSyntax;

    // The end of the line 'from' is on, remembered while the scan stays on that line (one search per line in all).
    private int LineEnd(int from)
    {
        if (from < lineEndFrom || from > lineEndAt)
        {
            lineEndFrom = from;
            lineEndAt = s.IndexOf('\n', from);
            if (lineEndAt < 0)
            {
                lineEndAt = s.Length;
            }
        }

        return lineEndAt;
    }

    // The next ':' at or after 'from' (or -1), remembered likewise.
    private int NextColon(int from)
    {
        if (from < colonFrom || (colonAt >= 0 && from > colonAt))
        {
            colonFrom = from;
            colonAt = s.IndexOf(':', from);
        }

        return colonAt;
    }

    /// <summary>
    /// At <c>break</c> in a case body: the position after its <c>;</c>, or -1 when it isn't one. With
    /// <paramref name="requireEnd"/> (after text or an expression) the switch's <c>}</c> or a label that counts there
    /// must follow; <paramref name="labelMidLine"/> then says whether that label is on the same line.
    /// </summary>
    private int AtBreak(bool requireEnd, SwitchScope scope, out bool labelMidLine)
    {
        labelMidLine = false;
        var p = pos + 5;
        while (p < s.Length && char.IsWhiteSpace(s[p]))
        {
            p++;
        }

        if (p >= s.Length || s[p] != ';')
        {
            return -1;
        }

        p++;
        if (!requireEnd)
        {
            return p;
        }

        var save = pos;
        pos = p;
        SkipWhitespaceAndComments();
        var newLine = s.IndexOf('\n', p, pos - p) >= 0;
        var where = newLine ? LabelPosition.LineStart : LabelPosition.MidLine;
        var atEnd = pos < s.Length && (s[pos] == '}' || LabelStartsHere(where, scope));
        labelMidLine = !newLine && pos < s.Length && s[pos] != '@';
        pos = save;
        return atEnd ? p : -1;
    }

    // After 'case': the pattern up to the ':' at bracket depth 0, skipping '::' (as in 'global::').
    private Directive ParsePattern(int labelStart)
    {
        var start = pos;
        var p = pos;
        while (true)
        {
            var colon = CSharpScanner.ScanUntil(s, p, ':');
            if (colon < 0)
            {
                throw Error("Expected ':' after the 'case' pattern.", labelStart, 4);
            }

            if (colon + 1 < s.Length && s[colon + 1] == ':')
            {
                p = colon + 2;
                continue;
            }

            var raw = s.Substring(start, colon - start);
            var code = raw.Trim();
            if (code.Length == 0)
            {
                throw Error("Expected a pattern after 'case'.", labelStart, 4);
            }

            pos = colon + 1;
            return new Directive(code, start + (raw.Length - raw.TrimStart().Length));
        }
    }

    // 'var (key, value) in …' or '(string key, int value) in …'. A ')' followed by a name ends a tuple type instead.
    private static readonly Regex ForeachParts = new(@"^\s*(?<parts>(var\s*)?\()", RegexOptions.CultureInvariant);

    private static readonly Regex ForeachPartsIn = new(@"\G\s*in\b\s*(?<expr>[\s\S]+?)\s*$", RegexOptions.CultureInvariant);

    private TForeach ParseForeach(int at, TemplateFile? file)
    {
        var header = ParseParenthesized("@foreach");
        if (ForeachParts.Match(header.Code) is { Success: true } open
            && CSharpScanner.SkipBalanced(header.Code, open.Length - 1) is var close and > 0
            && ForeachPartsIn.Match(header.Code, close) is { Success: true } rest)
        {
            var start = open.Groups["parts"].Index;
            var parts = new TForeach
            {
                Start = at,
                Variable = "__nwItem",
                Parts = new Directive(header.Code.Substring(start, close - start), header.Start + start),
                Collection = new Directive(rest.Groups["expr"].Value, header.Start + rest.Groups["expr"].Index),
                AnimateExit = ParseAnimateExit(),
            };
            ParseBlock(parts.Body, "@foreach");
            return parts;
        }

        var m = ForeachHeader.Match(header.Code);
        if (!m.Success)
        {
            throw Error("Expected '@foreach (var item in items) { … }'.", header.Start, header.Code.Length);
        }

        var type = m.Groups["type"].Value.Trim();
        var expr = m.Groups["expr"];
        if (type.EndsWith("?", System.StringComparison.Ordinal))
        {
            // 'Item? item' over a list of Item is fine in C#. A lambda parameter of that type isn't, for a list of Item, so
            // it is declared from the item.
            var from = m.Groups["type"].Index;
            var name = m.Groups["name"];
            var nullable = new TForeach
            {
                Start = at,
                Variable = "__nwItem",
                Parts = new Directive(header.Code.Substring(from, name.Index + name.Length - from), header.Start + from),
                Collection = new Directive(expr.Value, header.Start + expr.Index),
                AnimateExit = ParseAnimateExit(),
            };
            ParseBlock(nullable.Body, "@foreach");
            return nullable;
        }

        var node = new TForeach
        {
            Start = at,
            Type = type == "var" ? null : type,
            Variable = m.Groups["name"].Value,
            Collection = new Directive(expr.Value, header.Start + expr.Index),
            AnimateExit = ParseAnimateExit(),
        };
        ParseBlock(node.Body, "@foreach");
        return node;
    }

    // The optional 'animate-exit' between a block's header and its '{'.
    private bool ParseAnimateExit()
    {
        const string Keyword = "animate-exit";
        var save = pos;
        SkipWhitespace();
        if (StartsWith(Keyword) && (pos + Keyword.Length >= s.Length || !CSharpScanner.IsIdentPart(s[pos + Keyword.Length])))
        {
            pos += Keyword.Length;
            return true;
        }

        pos = save;
        return false;
    }

    private Directive ParseParenthesized(string what)
    {
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '(')
        {
            throw Error($"Expected '(' after '{what}'.", System.Math.Min(pos, s.Length - 1));
        }

        var end = CSharpScanner.SkipBalanced(s, pos);
        if (end < 0)
        {
            throw Error($"Unbalanced parentheses after '{what}'.", pos);
        }

        var d = new Directive(s.Substring(pos + 1, end - pos - 2), pos + 1);
        pos = end;
        return d;
    }

    private void ParseBlock(List<TNode> body, string what)
    {
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '{')
        {
            throw Error($"Expected '{{' after '{what}'.", System.Math.Min(pos, s.Length - 1));
        }

        Enter(pos, 1, code: true);
        pos++;
        ParseNodes(body, null, inBlock: true, closingTag: null);
        Leave(code: true);
        pos++; // '}'
    }

    private TElement ParseElement(TemplateFile? file)
    {
        var start = pos;
        pos++; // '<'
        var nameEnd = ScanTagName(pos);
        var element = new TElement(s.Substring(pos, nameEnd - pos)) { Start = start, TagStart = pos };
        pos = nameEnd;

        while (true)
        {
            SkipWhitespace();
            if (pos >= s.Length)
            {
                throw Error($"Unterminated start tag <{element.Tag}>.", start, element.Tag.Length + 1);
            }

            if (StartsWith("/>"))
            {
                pos += 2;
                return element;
            }

            if (s[pos] == '>')
            {
                pos++;
                break;
            }

            element.Attributes.Add(ParseAttribute(element));
        }

        if (!element.IsComponent && VoidElements.Contains(element.Tag))
        {
            return element;
        }

        // Components and <template> (a slot, or a native template whose content is built in code) nest the
        // generated C#; other elements become part of one HTML string.
        var code = element.IsComponent || string.Equals(element.Tag, "template", System.StringComparison.OrdinalIgnoreCase);
        Enter(start, element.Tag.Length + 1, code);
        ParseNodes(element.Children, null, inBlock: false, closingTag: element);
        Leave(code);

        // At "</"
        var closeStart = pos;
        pos += 2;
        var closeEnd = ScanTagName(pos);
        var closeName = s.Substring(pos, closeEnd - pos);
        if (closeName != element.Tag)
        {
            var hint = VoidComponentHint(element);
            if (hint.Length > 0)
            {
                // The cause is the start tag, not the parent's closing tag where the parser noticed.
                throw Error($"Element <{element.Tag}> is never closed.{hint}", start, element.Tag.Length + 1);
            }

            throw Error($"Expected '</{element.Tag}>' but found '</{closeName}>'.{ClosingTagHint(element.Tag, closeName)}", closeStart, closeEnd - closeStart + 1);
        }

        pos = closeEnd;
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '>')
        {
            throw Error($"Expected '>' to end '</{element.Tag}'.", closeStart, closeEnd - closeStart);
        }

        pos++;
        return element;
    }

    private TAttribute ParseAttribute(TElement element)
    {
        var start = pos;
        while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != '=' && s[pos] != '>' && !StartsWith("/>"))
        {
            pos++;
        }

        if (pos == start)
        {
            throw Error($"Expected an attribute name in <{element.Tag}>.", start);
        }

        var attr = new TAttribute(s.Substring(start, pos - start), start);
        if (attr.Name == "$")
        {
            // The markup marks an element that C# fills in with this attribute (see Template), so the page would take the
            // element for one of those and every later one for its neighbour.
            throw Error("'$' can't be an attribute: NetWasm.UI marks the elements it fills in with it. Remove it; C# starts with '@'.", start);
        }

        var save = pos;
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '=')
        {
            pos = save;
            return attr;
        }

        pos++;
        SkipWhitespace();
        attr.HasValue = true;
        if (pos >= s.Length)
        {
            throw Error($"Expected a value for attribute '{attr.Name}'.", start, attr.Name.Length);
        }

        var quote = s[pos];
        if (attr.IsDirective)
        {
            attr.Code = quote is '"' or '\'' ? ParseQuotedCode(attr, quote) : ParseUnquotedCode(attr);
            return attr;
        }

        if (quote is '"' or '\'')
        {
            pos++;
            ParseSegments(attr, quote);
        }
        else if (quote == '@')
        {
            attr.Segments.Add(ParseCodeSegment(attr));
        }
        else
        {
            var vStart = pos;
            while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != '>' && !StartsWith("/>"))
            {
                pos++;
            }

            attr.Segments.Add(new Segment(false, s.Substring(vStart, pos - vStart), vStart));
        }

        return attr;
    }

    /// <summary>Directive values are C#: <c>@onclick="() => Say(&quot;hi&quot;)"</c>. A leading '@' is optional.</summary>
    private Directive ParseQuotedCode(TAttribute attr, char quote)
    {
        pos++;
        if (pos < s.Length && s[pos] == '@')
        {
            attr.HasAt = true;
            pos++;
        }

        // A key list is no C#: in "Shift+@" the '@' and the quote after it don't start a string. After one '@' it is meant
        // as C#, which the emitter rejects.
        var keys = attr.Name.EndsWith(":keys", System.StringComparison.Ordinal);
        var end = keys && (!attr.HasAt || (pos < s.Length && s[pos] == '@')) ? s.IndexOf(quote, pos) : CSharpScanner.ScanUntil(s, pos, quote);
        if (end < 0)
        {
            throw Error($"Unterminated value for '{attr.Name}'.", attr.Start, attr.Name.Length);
        }

        var d = new Directive(s.Substring(pos, end - pos), pos);
        pos = end + 1;
        if (!keys && d.Code.Trim().Length == 0)
        {
            throw Error($"'{attr.Name}' needs a C# value.", attr.Start, attr.Name.Length);
        }

        return d;
    }

    private Directive ParseUnquotedCode(TAttribute attr)
    {
        attr.HasAt = s[pos] == '@';
        var seg = ParseCodeSegment(attr);
        return new Directive(seg.Text, seg.Start);
    }

    private Segment ParseCodeSegment(TAttribute attr)
    {
        var at = pos;
        if (s[pos] == '@')
        {
            pos++;
        }

        if (pos < s.Length && s[pos] == '(')
        {
            var end = CSharpScanner.SkipBalanced(s, pos);
            if (end < 0)
            {
                throw Error($"Unbalanced parentheses in '{attr.Name}'.", at);
            }

            var seg = new Segment(true, s.Substring(pos + 1, end - pos - 2), pos + 1);
            pos = end;
            return seg;
        }

        if (pos < s.Length && CSharpScanner.IsIdentStart(s[pos]))
        {
            var end = CSharpScanner.ScanImplicit(s, pos);
            if (end < 0)
            {
                throw Error($"Unbalanced brackets in '{attr.Name}'.", at);
            }

            var seg = new Segment(true, s.Substring(pos, end - pos), pos);
            pos = end;
            return seg;
        }

        throw Error($"Expected a C# expression for '{attr.Name}'.", at);
    }

    private void ParseSegments(TAttribute attr, char quote)
    {
        var literal = new StringBuilder();
        var literalStart = pos;
        while (true)
        {
            if (pos >= s.Length)
            {
                throw Error($"Unterminated value for attribute '{attr.Name}'.", attr.Start, attr.Name.Length);
            }

            var c = s[pos];
            if (c == quote)
            {
                pos++;
                break;
            }

            if (c == '@' && StartsWith("@@"))
            {
                literal.Append('@');
                pos += 2;
                continue;
            }

            if (c == '@' && pos + 1 < s.Length && (s[pos + 1] == '(' || CSharpScanner.IsIdentStart(s[pos + 1]))
                && (pos == 0 || !char.IsLetterOrDigit(s[pos - 1])))
            {
                if (literal.Length > 0)
                {
                    attr.Segments.Add(new Segment(false, literal.ToString(), literalStart));
                    literal.Clear();
                }

                attr.Segments.Add(ParseCodeSegment(attr));
                literalStart = pos;
                continue;
            }

            literal.Append(c);
            pos++;
        }

        if (literal.Length > 0 || attr.Segments.Count == 0)
        {
            attr.Segments.Add(new Segment(false, literal.ToString(), literalStart));
        }
    }

    /// <summary>The tag at <paramref name="at"/> (a <c>&lt;</c>) when it is one of <see cref="blockTags"/>; null otherwise.</summary>
    private string? BlockTagAt(int at)
    {
        var end = ScanTagName(at + 1);
        var tag = s.Substring(at + 1, end - at - 1);
        return blockTags!.Contains(tag) ? tag : null;
    }

    /// <summary>
    /// A top-level <c>&lt;tag …&gt;…&lt;/tag&gt;</c> (or <c>&lt;tag … /&gt;</c>) whose tag a package listed. Its content is
    /// raw text up to the first <c>&lt;/tag</c> in any case, as for <c>&lt;style&gt;</c> in HTML, so <c>@</c> and <c>{</c> in it are
    /// not template code. Attributes are names with optional quoted or unquoted literal values.
    /// </summary>
    private TemplateBlock ParseBlock(string tag)
    {
        var start = pos;
        var tagLength = tag.Length + 1;
        pos += tagLength;
        var attributes = new List<(string Name, string? Value, int Start)>();
        while (true)
        {
            SkipWhitespace();
            if (pos >= s.Length)
            {
                throw Error($"Unterminated start tag <{tag}>.", start, tagLength);
            }

            if (s[pos] == '>')
            {
                pos++;
                break;
            }

            if (StartsWith("/>"))
            {
                pos += 2;
                var empty = new TemplateBlock(tag, start, pos, string.Empty, pos);
                empty.Attributes.AddRange(attributes);
                return empty;
            }

            var nameStart = pos;
            while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] is not ('=' or '>' or '/' or '"' or '\''))
            {
                pos++;
            }

            if (pos == nameStart)
            {
                throw Error($"Unexpected '{s[pos]}' in <{tag}>.", pos, 1);
            }

            var name = s.Substring(nameStart, pos - nameStart);
            string? value = null;
            SkipWhitespace();
            if (pos < s.Length && s[pos] == '=')
            {
                pos++;
                SkipWhitespace();
                if (pos < s.Length && s[pos] is '"' or '\'')
                {
                    var quote = s[pos];
                    var end = s.IndexOf(quote, pos + 1);
                    if (end < 0)
                    {
                        throw Error($"Unterminated value of '{name}' in <{tag}>.", nameStart, name.Length);
                    }

                    value = s.Substring(pos + 1, end - pos - 1);
                    pos = end + 1;
                }
                else
                {
                    var valueStart = pos;
                    while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != '>')
                    {
                        pos++;
                    }

                    value = s.Substring(valueStart, pos - valueStart);
                }
            }

            attributes.Add((name, value, nameStart));
        }

        var contentStart = pos;
        var closing = "</" + tag;
        var close = s.IndexOf(closing, pos, System.StringComparison.OrdinalIgnoreCase);
        while (close >= 0 && ScanTagName(close + 2) != close + closing.Length)
        {
            // '</docs-extra' doesn't close <docs>.
            close = s.IndexOf(closing, close + 1, System.StringComparison.OrdinalIgnoreCase);
        }

        if (close < 0)
        {
            throw Error($"<{tag}> is never closed: add '</{tag}>'.", start, tagLength);
        }

        var content = s.Substring(contentStart, close - contentStart);
        pos = close + closing.Length;
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '>')
        {
            throw Error($"Expected '>' to end '</{tag}'.", close, closing.Length);
        }

        pos++;
        var block = new TemplateBlock(tag, start, pos, content, contentStart);
        block.Attributes.AddRange(attributes);
        return block;
    }

    private int ScanTagName(int i)
    {
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '-' or ':' or '.' or '_'))
        {
            i++;
        }

        return i;
    }

    private bool StartsWith(string value) => string.CompareOrdinal(s, pos, value, 0, value.Length) == 0;

    private bool StartsWithKeyword(string keyword) =>
        StartsWith(keyword) && (pos + keyword.Length >= s.Length || !CSharpScanner.IsIdentPart(s[pos + keyword.Length]));

    private void SkipWhitespace()
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos]))
        {
            pos++;
        }
    }

    // Whitespace, '@* … *@' and '<!-- … -->'.
    private void SkipWhitespaceAndComments()
    {
        while (true)
        {
            SkipWhitespace();
            if (StartsWith("@*"))
            {
                var end = s.IndexOf("*@", pos + 2, System.StringComparison.Ordinal);
                if (end < 0)
                {
                    throw Error("Unterminated Razor comment '@* … *@'.", pos, 2);
                }

                pos = end + 2;
                continue;
            }

            if (StartsWith("<!--"))
            {
                var end = s.IndexOf("-->", pos + 4, System.StringComparison.Ordinal);
                if (end < 0)
                {
                    throw Error("Unterminated HTML comment.", pos, 4);
                }

                pos = end + 3;
                continue;
            }

            return;
        }
    }

    private void SkipSpaces()
    {
        while (pos < s.Length && (s[pos] == ' ' || s[pos] == '\t'))
        {
            pos++;
        }
    }

    // One more level of nesting, opened by the element or block at start; code is true for the constructs
    // that also nest the generated C# (see MaxCodeDepth and MaxDepth).
    private void Enter(int start, int length, bool code)
    {
        if (++depth > MaxDepth)
        {
            throw new TemplateException(
                "NWUI002",
                $"Markup is nested more than {MaxDepth} levels deep; split it into components.",
                start,
                length);
        }

        if (code && ++codeDepth > MaxCodeDepth)
        {
            throw new TemplateException(
                "NWUI002",
                $"Blocks and components are nested more than {MaxCodeDepth} levels deep (counting @if, @foreach, @switch, components and <template>); split it into components.",
                start,
                length);
        }
    }

    private void Leave(bool code)
    {
        depth--;
        if (code)
        {
            codeDepth--;
        }
    }

    private static TemplateException Error(string message, int start, int length = 1) =>
        new("NWUI001", message, start, length);
}
