using System.Collections.Generic;
using System.Text;
using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Site.Code;

/// <summary>
/// A tiny syntax highlighter for C#, <c>.nwui</c>, JavaScript, CSS and shell snippets. ASCII-only on purpose: the
/// Unicode-aware char APIs pull large tables into the Wasm (see CONTRIBUTING.md). The client turns the tokens into
/// nodes (<see cref="Highlight"/>); the site generator, which highlights the code blocks of the docs at build time,
/// into HTML (<see cref="ToHtml"/>). Both use the same classes, so site.css styles both.
/// </summary>
public static class Highlighter
{
    /// <summary>A highlighted span of the source: <c>[Start, End)</c> with a <c>tk-*</c> class.</summary>
    public readonly struct Token(int start, int end, string css)
    {
        public int Start { get; } = start;
        public int End { get; } = end;
        public string Class { get; } = css;
    }

    /// <summary>
    /// The language the highlighter uses for a Markdown fence's info string (<c>csharp</c> → <c>cs</c>), or "" for
    /// one it shows as plain text.
    /// </summary>
    public static string LanguageOf(string fence)
    {
        switch (fence)
        {
            case "cs": case "csharp": case "c#":
                return "cs";
            case "nwui": case "razor": case "cshtml": case "html": case "xml": case "csproj": case "svg":
                return "nwui";
            case "sh": case "shell": case "bash": case "console": case "powershell": case "pwsh": case "ps1": case "cmd":
                return "sh";
            case "js": case "javascript": case "mjs": case "ts": case "typescript":
                return "js";
            case "css":
                return "css";
            case "json": case "jsonc":
                return "json";
            default:
                return "";
        }
    }

    /// <summary>The source as text and highlighted spans.</summary>
    public static Content[] Highlight(string src, string lang)
    {
        var tokens = Scan(src, lang);
        var parts = new List<Content>(tokens.Count * 2 + 1);
        var at = 0;
        foreach (var token in tokens)
        {
            if (token.Start > at)
            {
                parts.Add(src.Substring(at, token.Start - at));
            }

            parts.Add(Span(Class(token.Class), src.Substring(token.Start, token.End - token.Start)));
            at = token.End;
        }

        if (at < src.Length)
        {
            parts.Add(src.Substring(at));
        }

        return parts.ToArray();
    }

    /// <summary>The source as HTML: escaped text and <c>&lt;span class="tk-*"&gt;</c> elements.</summary>
    public static string ToHtml(string src, string lang)
    {
        var html = new StringBuilder(src.Length + src.Length / 2);
        var at = 0;
        foreach (var token in Scan(src, lang))
        {
            Escape(html, src, at, token.Start);
            html.Append("<span class=\"").Append(token.Class).Append("\">");
            Escape(html, src, token.Start, token.End);
            html.Append("</span>");
            at = token.End;
        }

        Escape(html, src, at, src.Length);
        return html.ToString();
    }

    private static void Escape(StringBuilder html, string src, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            var c = src[i];
            switch (c)
            {
                case '<': html.Append("&lt;"); break;
                case '>': html.Append("&gt;"); break;
                case '&': html.Append("&amp;"); break;
                case '"': html.Append("&quot;"); break;
                default: html.Append(c); break;
            }
        }
    }

    /// <summary>The highlighted spans of <paramref name="src"/>, in order.</summary>
    public static List<Token> Scan(string src, string lang)
    {
        var tokens = new List<Token>();
        var markup = lang == "nwui";
        var shell = lang == "sh";
        var js = lang == "js";
        var css = lang == "css";
        var json = lang == "json";
        var code = lang == "cs" || js;
        if (!markup && !shell && !code && !css && !json)
        {
            return tokens;
        }

        var i = 0;

        void Emit(int start, int end, string cls)
        {
            tokens.Add(new Token(start, end, cls));
            i = end;
        }

        while (i < src.Length)
        {
            var c = src[i];

            if (markup && StartsWith(src, i, "@*"))
            {
                var end = IndexOf(src, "*@", i + 2);
                Emit(i, end < 0 ? src.Length : end + 2, "tk-com");
            }
            else if (markup && StartsWith(src, i, "<!--"))
            {
                var end = IndexOf(src, "-->", i + 4);
                Emit(i, end < 0 ? src.Length : end + 3, "tk-com");
            }
            else if (code && StartsWith(src, i, "//"))
            {
                Emit(i, LineEnd(src, i), "tk-com");
            }
            else if ((code || css) && StartsWith(src, i, "/*"))
            {
                var end = IndexOf(src, "*/", i + 2);
                Emit(i, end < 0 ? src.Length : end + 2, "tk-com");
            }
            else if (shell && c == '#' && (i == 0 || src[i - 1] == '\n' || src[i - 1] == ' '))
            {
                Emit(i, LineEnd(src, i), "tk-com");
            }
            else if ((c == '"' && !shell) || (c == '\'' && (js || css || (code && !markup))) || (c == '`' && js))
            {
                var end = i + 1;
                while (end < src.Length && src[end] != c && (src[end] != '\n' || c == '`'))
                {
                    end += src[end] == '\\' ? 2 : 1;
                }

                Emit(i, end < src.Length ? end + 1 : src.Length, json && IsKey(src, end + 1) ? "tk-ty" : "tk-str");
            }
            else if (markup && c == '@' && i + 1 < src.Length && IsIdentStart(src[i + 1]))
            {
                var end = IdentEnd(src, i + 1);
                if (src.Substring(i + 1, end - i - 1) == "code")
                {
                    code = true;
                }

                Emit(i, end, "tk-dir");
            }
            else if (markup && c == '<' && i + 1 < src.Length && (IsIdentStart(src[i + 1]) || src[i + 1] == '/'))
            {
                var end = i + 1;
                if (src[end] == '/')
                {
                    end++;
                }

                while (end < src.Length && (IsIdentPart(src[end]) || src[end] == '-' || src[end] == '.' || src[end] == ':'))
                {
                    end++;
                }

                var first = src[i + 1] == '/' ? i + 2 : i + 1;
                Emit(i, end, first < src.Length && src[first] >= 'A' && src[first] <= 'Z' ? "tk-cmp" : "tk-tag");
            }
            else if (IsIdentStart(c) && (i == 0 || !IsIdentPart(src[i - 1])))
            {
                var end = IdentEnd(src, i);
                var word = src.Substring(i, end - i);
                if (code && (js ? IsJsKeyword(word) : IsKeyword(word)))
                {
                    Emit(i, end, "tk-kw");
                }
                else if (code && c >= 'A' && c <= 'Z')
                {
                    Emit(i, end, "tk-ty");
                }
                else if (json && (word == "true" || word == "false" || word == "null"))
                {
                    Emit(i, end, "tk-kw");
                }
                else if (shell && (i == 0 || src[i - 1] == '\n') && (word == "dotnet" || word == "npm" || word == "git" || word == "wasmtime"))
                {
                    Emit(i, end, "tk-kw");
                }
                else
                {
                    i = end;
                }
            }
            else if ((code || json || css) && c >= '0' && c <= '9' && (i == 0 || !IsIdentPart(src[i - 1])))
            {
                var end = i + 1;
                while (end < src.Length && ((src[end] >= '0' && src[end] <= '9') || src[end] == '.' || src[end] == '_'))
                {
                    end++;
                }

                Emit(i, end, "tk-num");
            }
            else
            {
                i++;
            }
        }

        return tokens;
    }

    // A JSON string followed by ':' is a key.
    private static bool IsKey(string s, int i)
    {
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t'))
        {
            i++;
        }

        return i < s.Length && s[i] == ':';
    }

    private static bool IsJsKeyword(string word)
    {
        switch (word)
        {
            case "import": case "export": case "from": case "function": case "const": case "let": case "var":
            case "return": case "if": case "else": case "for": case "of": case "in": case "while": case "new":
            case "async": case "await": case "true": case "false": case "null": case "undefined": case "this":
            case "class": case "extends": case "typeof": case "default": case "throw": case "try": case "catch":
                return true;
            default:
                return false;
        }
    }
    private static bool IsIdentStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

    private static bool IsIdentPart(char c) => IsIdentStart(c) || (c >= '0' && c <= '9');

    private static int IdentEnd(string s, int i)
    {
        while (i < s.Length && IsIdentPart(s[i]))
        {
            i++;
        }

        return i;
    }

    private static int LineEnd(string s, int i)
    {
        while (i < s.Length && s[i] != '\n')
        {
            i++;
        }

        return i;
    }

    private static bool StartsWith(string s, int i, string value)
    {
        if (i + value.Length > s.Length)
        {
            return false;
        }

        for (var k = 0; k < value.Length; k++)
        {
            if (s[i + k] != value[k])
            {
                return false;
            }
        }

        return true;
    }

    private static int IndexOf(string s, string value, int from)
    {
        for (var i = from; i <= s.Length - value.Length; i++)
        {
            if (StartsWith(s, i, value))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsKeyword(string word)
    {
        switch (word)
        {
            case "using": case "namespace": case "public": case "private": case "protected": case "internal":
            case "static": case "readonly": case "sealed": case "partial": case "override": case "class":
            case "new": case "return": case "var": case "void": case "int": case "string": case "bool":
            case "if": case "else": case "foreach": case "for": case "in": case "while": case "true":
            case "false": case "null": case "this": case "async": case "await": case "get": case "set":
            case "out": case "is": case "not": case "const": case "extern": case "double": case "char":
            case "switch": case "case": case "break": case "default": case "throw": case "try": case "catch":
            case "record": case "struct": case "interface": case "enum": case "object": case "long": case "float":
            case "byte": case "params": case "ref": case "init": case "required": case "virtual": case "abstract":
            case "event": case "delegate": case "base": case "yield": case "when": case "as": case "finally": case "typeof":
            case "nameof": case "where": case "continue": case "do": case "decimal": case "uint": case "ulong":
                return true;
            default:
                return false;
        }
    }
}
