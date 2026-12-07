using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace NetWasm.UI.Generator;

/// <summary>Parses a <c>.nwui</c> template (HTML-like markup with Razor-style <c>@</c> transitions).</summary>
internal sealed class TemplateParser
{
    private static readonly HashSet<string> VoidElements = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    private static readonly Regex ForeachHeader = new(
        @"^\s*(?<type>.+?)\s+(?<name>@?[A-Za-z_][A-Za-z0-9_]*)\s+in\s+(?<expr>[\s\S]+?)\s*$",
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

    private TemplateParser(string text) => s = text;

    public static TemplateFile Parse(string text)
    {
        var parser = new TemplateParser(text);
        var file = new TemplateFile();
        parser.ParseNodes(file.Nodes, file, inBlock: false, closingTag: null, inSwitch: false);
        return file;
    }

    /// <summary>
    /// Parses markup until EOF, a '}' (when <paramref name="inBlock"/>) or a closing tag. With
    /// <paramref name="inSwitch"/> (the body of a <c>@switch</c> case) it also stops before the next <c>case</c> or
    /// <c>default</c> label, and skips a Razor-style <c>break;</c>.
    /// </summary>
    private void ParseNodes(List<TNode> nodes, TemplateFile? file, bool inBlock, TElement? closingTag, bool inSwitch = false)
    {
        // Backstop after MaxDepth, for a host whose generator thread has a small stack: throws a
        // catchable InsufficientExecutionStackException (reported by TemplateCompiler) instead of overflowing.
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var text = new StringBuilder();
        var textStart = pos;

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

            // In a case body, a label only counts where a word can start (not inside text such as "showcase:").
            if (inSwitch && c is 'c' or 'd' or 'b' or '@' && (pos == 0 || char.IsWhiteSpace(s[pos - 1]) || s[pos - 1] is '>' or '}') && text.ToString().Trim().Length == 0)
            {
                if (AtSwitchLabel())
                {
                    // Likewise the space before the next label (on one line, "<p/> case 2:" would otherwise give the
                    // case a second, whitespace node).
                    text.Clear();
                    return;
                }

                if (StartsWithKeyword("break"))
                {
                    // Razor requires 'break;' after a case; here it is optional and means nothing.
                    var after = pos + 5;
                    while (after < s.Length && char.IsWhiteSpace(s[after]))
                    {
                        after++;
                    }

                    if (after < s.Length && s[after] == ';')
                    {
                        FlushText();
                        pos = after + 1;
                        continue;
                    }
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
    /// written in lower case. Empty for any other tag.
    /// </summary>
    private static string VoidComponentHint(TElement element) =>
        element.IsComponent && VoidElements.Contains(element.Tag)
            ? $" A tag starting with a capital letter is a component, so <{element.Tag}> needs '/>' or '</{element.Tag}>'. For the HTML element, write <{element.Tag.ToLowerInvariant()}>."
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
                throw new TemplateException("NWUI003", $"'@{keyword}' is not supported in .nwui templates (supported: @if, @foreach, @switch, @render, @code, @prop, @inject, @typeparam, @using, @namespace).", at, keyword.Length + 1);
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
            file.Props.Add(ParseProp(value, pos, at, keyword));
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
    private TSwitch ParseSwitch(int at)
    {
        var node = new TSwitch { Start = at, Value = ParseParenthesized("@switch") };
        node.AnimateExit = ParseAnimateExit();
        SkipWhitespace();
        if (pos >= s.Length || s[pos] != '{')
        {
            throw Error("Expected '{' after '@switch (…)'.", System.Math.Min(pos, s.Length - 1));
        }

        pos++;
        SwitchCase? pending = null;
        while (true)
        {
            SkipWhitespace();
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

            if (StartsWith("@case") || StartsWith("@default"))
            {
                pos++; // '@case' reads like the other blocks; accept it.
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
                SkipWhitespace();
                if (pos >= s.Length || s[pos] != ':')
                {
                    throw Error("Expected ':' after 'default'.", labelStart, 7);
                }

                pos++;
                foreach (var c in node.Cases)
                {
                    if (c.IsDefault)
                    {
                        throw Error("A '@switch' has more than one 'default' label.", labelStart, 7);
                    }
                }

                pending.IsDefault = true;
            }
            else
            {
                throw Error("Expected 'case' or 'default' in a '@switch' block.", pos, 1);
            }

            // Another label straight after this one shares the same body.
            SkipWhitespace();
            if (AtSwitchLabel())
            {
                continue;
            }

            ParseNodes(pending.Body, null, inBlock: true, closingTag: null, inSwitch: true);
            node.Cases.Add(pending);
            pending = null;
        }

        if (node.Cases.Count == 0)
        {
            throw Error("A '@switch' needs at least one 'case' or 'default'.", at, 7);
        }

        return node;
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

    private TForeach ParseForeach(int at, TemplateFile? file)
    {
        var header = ParseParenthesized("@foreach");
        var m = ForeachHeader.Match(header.Code);
        if (!m.Success)
        {
            throw Error("Expected '@foreach (var item in items) { … }'.", header.Start, header.Code.Length);
        }

        var type = m.Groups["type"].Value.Trim();
        var expr = m.Groups["expr"];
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
            pos++;
        }

        var end = CSharpScanner.ScanUntil(s, pos, quote);
        if (end < 0)
        {
            throw Error($"Unterminated value for '{attr.Name}'.", attr.Start, attr.Name.Length);
        }

        var d = new Directive(s.Substring(pos, end - pos), pos);
        pos = end + 1;
        if (d.Code.Trim().Length == 0)
        {
            throw Error($"'{attr.Name}' needs a C# value.", attr.Start, attr.Name.Length);
        }

        return d;
    }

    private Directive ParseUnquotedCode(TAttribute attr)
    {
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
                $"Blocks and components are nested more than {MaxCodeDepth} levels deep (counting @if, @foreach, components and <template>); split it into components.",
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
