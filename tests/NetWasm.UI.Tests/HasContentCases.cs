using System.Text;

namespace NetWasm.UI.Tests;

/// <summary>
/// The rules of <c>hasContent</c> (slot fallback content: does anything render between two sibling anchors?), as
/// cases that both hosts must answer the same way. Each case is an op batch in the render protocol: the unit tests
/// apply it to FakeDomHost, the E2E tests to dom.mjs in a real browser (this file is linked into both projects).
/// </summary>
public static class HasContentCases
{
    // Opcodes of src/NetWasm.UI/Dom/Op.cs (a unit test checks they match).
    public const byte CreateElement = 1, CreateText = 2, CreateAnchor = 3, SetAttribute = 5, SetBoolProperty = 8,
        AppendChild = 9, CreateSvgElement = 30;

    /// <summary>A case: its name, the batch, the two anchors to ask about and the answer both hosts must give.</summary>
    public sealed record Case(string Name, byte[] Ops, int Start, int End, bool Expected)
    {
        public override string ToString() => Name;
    }

    public static IReadOnlyList<Case> All { get; } = Build();

    private static List<Case> Build()
    {
        var cases = new List<Case>();

        // Content between the anchors: one container element (id 1) holding start (2), the content, end (3).
        void Between(string name, bool expected, Action<Writer> content)
        {
            var w = new Writer();
            w.Element(1, "div");
            w.Anchor(2);
            w.Append(1, 2);
            content(w);
            w.Anchor(3);
            w.Append(1, 3);
            cases.Add(new Case(name, w.ToArray(), 2, 3, expected));
        }

        // Nothing, comments, whitespace.
        Between("nothing", false, _ => { });
        Between("only the anchors of an empty @if and @foreach", false, w => { w.Anchor(10); w.Append(1, 10); w.Anchor(11); w.Append(1, 11); });
        Between("whitespace text", false, w => w.Text(10, " \n\t\r ", 1));
        Between("an empty text node", false, w => w.Text(10, "", 1));
        Between("no-break space", false, w => w.Text(10, "\u00A0", 1));
        Between("byte order mark (JS trim removes it)", false, w => w.Text(10, "\uFEFF", 1));
        Between("ideographic space", false, w => w.Text(10, "\u3000", 1));
        Between("next line U+0085 (not JS whitespace)", true, w => w.Text(10, "\u0085", 1));
        Between("zero width space (not whitespace)", true, w => w.Text(10, "\u200B", 1));
        Between("text", true, w => w.Text(10, "x", 1));
        Between("a surrogate pair (emoji)", true, w => w.Text(10, "\U0001F600", 1));
        Between("whitespace around a surrogate pair", true, w => w.Text(10, " \U0001F600　", 1));
        Between("whitespace around a text", true, w => { w.Text(10, " ", 1); w.Text(11, "x", 1); w.Text(12, " ", 1); });

        // Elements: any element counts, whether or not it is visible.
        Between("an empty element", true, w => w.Element(10, "span", parent: 1));
        Between("an element with display:none", true, w => w.Element(10, "span", parent: 1, attrs: ("style", "display:none")));
        Between("an element with the hidden attribute", true, w => w.Element(10, "span", parent: 1, attrs: ("hidden", "")));
        Between("an svg element", true, w => w.Svg(10, "g", parent: 1));

        // Leaving elements (removeAnimated sets inert and data-state="closed" together): only both together.
        Between("inert without data-state", true, w => w.Element(10, "b", parent: 1, attrs: ("inert", "")));
        Between("data-state=closed without inert", true, w => w.Element(10, "b", parent: 1, attrs: ("data-state", "closed")));
        Between("inert with data-state=open", true, w => w.Element(10, "b", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "open") }));
        Between("inert attribute and data-state=closed", false, w => w.Element(10, "b", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "closed") }));
        Between("inert property and data-state=closed", false, w =>
        {
            w.Element(10, "b", attrs: ("data-state", "closed"));
            w.Bool(10, "inert", true);
            w.Append(1, 10);
        });
        Between("inert property false and data-state=closed", true, w =>
        {
            w.Element(10, "b", attrs: ("data-state", "closed"));
            w.Bool(10, "inert", false);
            w.Append(1, 10);
        });
        Between("a leaving svg element (inert property, as removeAnimated sets it)", false, w =>
        {
            w.Svg(10, "g", attrs: ("data-state", "closed"));
            w.Bool(10, "inert", true);
            w.Append(1, 10);
        });
        Between("a leaving svg element (inert attribute)", false, w => w.Svg(10, "g", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "closed") }));
        Between("a leaving element next to whitespace and anchors", false, w =>
        {
            w.Text(10, "  ", 1);
            w.Element(11, "b", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "closed") });
            w.Anchor(12);
            w.Append(1, 12);
        });
        Between("a leaving element next to one that stays", true, w =>
        {
            w.Element(10, "b", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "closed") });
            w.Element(11, "i", parent: 1);
        });
        Between("a leaving element next to text", true, w =>
        {
            w.Element(10, "b", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "closed") });
            w.Text(11, "x", 1);
        });
        Between("a leaving element inside one that stays", true, w =>
        {
            w.Element(10, "div", parent: 1);
            w.Element(11, "b", parent: 10, attrs: new[] { ("inert", ""), ("data-state", "closed") });
        });
        Between("text inside a leaving element", false, w =>
        {
            w.Element(10, "b", parent: 1, attrs: new[] { ("inert", ""), ("data-state", "closed") });
            w.Text(11, "going", 10);
        });

        // Content after the end anchor doesn't count.
        {
            var w = new Writer();
            w.Element(1, "div");
            w.Anchor(2);
            w.Append(1, 2);
            w.Anchor(3);
            w.Append(1, 3);
            w.Element(10, "b", parent: 1);
            w.Text(11, "x", 1);
            cases.Add(new Case("content after the end anchor", w.ToArray(), 2, 3, false));
        }

        // Anchors that aren't siblings, or don't exist: "content", so no fallback is added next to them.
        {
            var w = new Writer();
            w.Element(1, "div");
            w.Element(4, "div");
            w.Anchor(2);
            w.Append(1, 2);
            w.Anchor(3);
            w.Append(4, 3);
            cases.Add(new Case("anchors under different parents", w.ToArray(), 2, 3, true));
        }

        {
            var w = new Writer();
            w.Element(1, "div");
            w.Anchor(2);
            w.Anchor(3);
            w.Append(1, 3);
            cases.Add(new Case("a start anchor that is detached", w.ToArray(), 2, 3, true));
        }

        {
            var w = new Writer();
            w.Element(1, "div");
            w.Anchor(2);
            w.Append(1, 2);
            cases.Add(new Case("an end anchor that doesn't exist", w.ToArray(), 2, 99, true));
        }

        return cases;
    }

    /// <summary>Writes ops as the renderer's BatchWriter does: little-endian i32, strings as u32 length + UTF-8.</summary>
    public sealed class Writer
    {
        private readonly List<byte> bytes = new();

        public void Element(int id, string tag, int parent = 0, params (string Name, string Value)[] attrs) =>
            Create(CreateElement, id, tag, parent, attrs);

        public void Svg(int id, string tag, int parent = 0, params (string Name, string Value)[] attrs) =>
            Create(CreateSvgElement, id, tag, parent, attrs);

        public void Anchor(int id)
        {
            bytes.Add(CreateAnchor);
            Int(id);
        }

        public void Text(int id, string text, int parent)
        {
            bytes.Add(CreateText);
            Int(id);
            String(text);
            Append(parent, id);
        }

        public void Bool(int id, string name, bool value)
        {
            bytes.Add(SetBoolProperty);
            Int(id);
            String(name);
            bytes.Add(value ? (byte)1 : (byte)0);
        }

        public void Append(int parent, int child)
        {
            bytes.Add(AppendChild);
            Int(parent);
            Int(child);
        }

        public byte[] ToArray() => bytes.ToArray();

        private void Create(byte op, int id, string tag, int parent, (string Name, string Value)[] attrs)
        {
            bytes.Add(op);
            Int(id);
            String(tag);
            foreach (var (name, value) in attrs)
            {
                bytes.Add(SetAttribute);
                Int(id);
                String(name);
                String(value);
            }

            if (parent != 0)
            {
                Append(parent, id);
            }
        }

        private void Int(int value) => bytes.AddRange(BitConverter.GetBytes(value));

        private void String(string value)
        {
            var utf8 = Encoding.UTF8.GetBytes(value);
            Int(utf8.Length);
            bytes.AddRange(utf8);
        }
    }
}
