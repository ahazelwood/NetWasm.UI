namespace NetWasm.UI.Testing;

// A small CSS selector subset: compounds of tag, #id, .class, [attr] and [attr=value] (quoted or not), joined by the
// descendant combinator (whitespace), and lists of those (commas).
internal sealed class Selector
{
    // One entry per selector of the list: its compounds, outermost first.
    private readonly List<List<Compound>> alternatives;

    private Selector(List<List<Compound>> alternatives) => this.alternatives = alternatives;

    public static Selector Parse(string selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selector);
        var parts = new List<Compound>();
        var alternatives = new List<List<Compound>> { parts };
        var pos = 0;
        while (true)
        {
            while (pos < selector.Length && char.IsWhiteSpace(selector[pos]))
            {
                pos++;
            }

            if (pos == selector.Length)
            {
                break;
            }

            if (selector[pos] == ',')
            {
                if (parts.Count == 0)
                {
                    throw Invalid(selector);
                }

                parts = new List<Compound>();
                alternatives.Add(parts);
                pos++;
                continue;
            }

            parts.Add(Compound.Parse(selector, ref pos));
        }

        // As in a browser, a list can't have an empty entry ("a, ").
        return parts.Count == 0 ? throw Invalid(selector) : new Selector(alternatives);
    }

    public IReadOnlyList<TestElement> FindAll(FakeDomHost.FakeNode scope, FakeDomHost.FakeNode document) =>
        scope.Descendants().Where(n => n.Kind == "element" && Matches(n, scope)).Select(n => new TestElement(n, document)).ToArray();

    /// <summary>The closest element from <paramref name="node"/> outwards that matches (as the DOM's <c>closest</c>), or null.</summary>
    public FakeDomHost.FakeNode? Closest(FakeDomHost.FakeNode? node)
    {
        for (var n = node; n is not null; n = n.Parent)
        {
            if (n.Kind == "element" && Matches(n, null))
            {
                return n;
            }
        }

        return null;
    }

    private bool Matches(FakeDomHost.FakeNode node, FakeDomHost.FakeNode? scope) =>
        alternatives.Exists(parts => Matches(node, parts, parts.Count - 1, scope));

    private static bool Matches(FakeDomHost.FakeNode node, List<Compound> parts, int part, FakeDomHost.FakeNode? scope)
    {
        if (!parts[part].Matches(node))
        {
            return false;
        }

        if (part == 0)
        {
            return true;
        }

        for (var a = node.Parent; a is not null && a != scope; a = a.Parent)
        {
            if (a.Kind == "element" && Matches(a, parts, part - 1, scope))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Compound
    {
        private string? tag;
        private readonly List<string> classes = new();
        private readonly List<(string Name, string? Value)> attributes = new();

        public static Compound Parse(string s, ref int pos)
        {
            var c = new Compound();
            var start = pos;
            while (pos < s.Length && s[pos] != ',' && !char.IsWhiteSpace(s[pos]))
            {
                switch (s[pos])
                {
                    case '#':
                        pos++;
                        c.attributes.Add(("id", Name(s, ref pos)));
                        break;
                    case '.':
                        pos++;
                        c.classes.Add(Name(s, ref pos));
                        break;
                    case '[':
                        pos++;
                        var name = Name(s, ref pos);
                        string? value = null;
                        if (pos < s.Length && s[pos] == '=')
                        {
                            pos++;
                            if (pos < s.Length && s[pos] is '"' or '\'')
                            {
                                var quote = s[pos++];
                                var end = s.IndexOf(quote, pos);
                                if (end < 0)
                                {
                                    throw Invalid(s);
                                }

                                value = s[pos..end];
                                pos = end + 1;
                            }
                            else
                            {
                                var end = s.IndexOf(']', pos);
                                value = end < 0 ? throw Invalid(s) : s[pos..end];
                                pos = end;
                            }
                        }

                        if (pos >= s.Length || s[pos] != ']')
                        {
                            throw Invalid(s);
                        }

                        pos++;
                        c.attributes.Add((name, value));
                        break;
                    default:
                        if (pos != start)
                        {
                            throw Invalid(s);
                        }

                        c.tag = Name(s, ref pos);
                        break;
                }
            }

            return c;
        }

        public bool Matches(FakeDomHost.FakeNode node)
        {
            if (tag is not null && tag != "*" && !string.Equals(node.Tag, tag, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (var (name, value) in attributes)
            {
                if (!node.Attributes.TryGetValue(name, out var actual) || value is not null && actual != value)
                {
                    return false;
                }
            }

            if (classes.Count > 0)
            {
                var actual = node.Attributes.TryGetValue("class", out var cls) ? cls.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
                if (!classes.All(actual.Contains))
                {
                    return false;
                }
            }

            return true;
        }

        private static string Name(string s, ref int pos)
        {
            var start = pos;
            while (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] is '-' or '_' or '*' or ':'))
            {
                pos++;
            }

            return pos > start ? s[start..pos] : throw Invalid(s);
        }
    }

    private static FormatException Invalid(string s) =>
        new($"Unsupported selector '{s}'. Use tag, #id, .class, [attr] or [attr=value], optionally separated by spaces, or a list of those separated by commas.");
}
