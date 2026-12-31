using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Static HTML that the host parses once and then clones, so a whole subtree costs one op instead of
/// one per node and attribute. Mark the places code needs to reach as <em>holes</em>:
/// <list type="bullet">
/// <item><c>&lt;a $&gt;</c> – an element (attributes, listeners or children are added in code),</item>
/// <item><c>&lt;!--$--&gt;</c> – a text node (static or reactive text),</item>
/// <item><c>&lt;!--@--&gt;</c> – an insertion point (components, <c>When</c>, <c>Each</c>, any content).</item>
/// </list>
/// Hole 0 is always the root element; the marked holes follow in document order. Keep the instance in a
/// <c>static readonly</c> field so it is defined once.
/// <para>
/// <b>Security:</b> the HTML is parsed as markup (it is trusted like code). Never build it from user
/// input; put user data into text holes or attributes, which are always set as plain text.
/// </para>
/// </summary>
/// <example>
/// <code>
/// static readonly Template Row = new("&lt;tr&gt;&lt;td class=\"id\"&gt;&lt;!--$--&gt;&lt;/td&gt;&lt;td&gt;&lt;a $&gt;&lt;!--$--&gt;&lt;/a&gt;&lt;/td&gt;&lt;/tr&gt;");
///
/// Node RowView(Row row) => Row.Clone()
///     .Text(1, row.Id)
///     .With(2, OnClick(() => Select(row)))
///     .Text(3, () => row.Label.Value)
///     .Root;
/// </code>
/// </example>
public sealed class Template
{
    internal const byte ElementHole = 0;
    internal const byte TextHole = 1;
    internal const byte AnchorHole = 2;

#if NWUI_ISOLATED
    // Templates are static and shared by concurrent server renders: ids are taken atomically, each render's renderer
    // records which templates it defined (Renderer.Define), and the listeners are frozen, under a lock on `kinds` (a
    // private array, so no object just for this), by the first clone in any render.
    private static int nextId;
#else
    private static int nextId = 1;
#endif

    private readonly byte[] kinds;
    private readonly string[] tags;
#if NWUI_ISOLATED
    private bool frozen;
#else
    private int definedIn = -1;
#endif
    private byte[]? listenerHoles;
    private string[]? listenerEvents;
    private ListenerFlags[]? listenerFlags;

    // The key lists of PreventDefaultKeys listeners, by slot; null while no listener has one.
    private string?[]? listenerKeys;
    private int listenerCount;

    public Template(string html)
        : this(html, svg: false)
    {
    }

    private Template(string html, bool svg)
    {
        Html = html ?? throw new ArgumentNullException(nameof(html));
        IsSvg = svg;
#if NWUI_ISOLATED
        Id = System.Threading.Interlocked.Increment(ref nextId);
#else
        Id = nextId++;
#endif
        Scan(html, out kinds, out tags);
    }

    /// <summary>
    /// For generated code, which knows the holes of its markup, so an app whose templates are all generated carries no
    /// scanner. <paramref name="holes"/> has one entry per hole in document order, separated by commas: the lowercase
    /// tag of an element (the root first), <c>$</c> for a text hole and <c>@</c> for an insertion point. It isn't checked
    /// against the markup; in your own code use <see cref="Template(string)"/>.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Template(string html, string holes)
        : this(html, holes, svg: false)
    {
    }

    private Template(string html, string holes, bool svg)
    {
        Html = html;
        IsSvg = svg;
#if NWUI_ISOLATED
        Id = System.Threading.Interlocked.Increment(ref nextId);
#else
        Id = nextId++;
#endif
        // Plain loops, like the scanner's: this runs in every app, so it brings nothing else into the Wasm.
        var count = 1;
        for (var i = 0; i < holes.Length; i++)
        {
            if (holes[i] == ',')
            {
                count++;
            }
        }

        kinds = new byte[count];
        tags = new string[count];
        var start = 0;
        for (var hole = 0; hole < count; hole++)
        {
            var end = start;
            while (end < holes.Length && holes[end] != ',')
            {
                end++;
            }

            var c = holes[start];
            kinds[hole] = c == '$' ? TextHole : c == '@' ? AnchorHole : ElementHole;
            tags[hole] = c is '$' or '@' ? string.Empty : holes.Substring(start, end - start);
            start = end + 1;
        }
    }

    /// <summary>
    /// A template of SVG content: its markup is parsed as if it were inside an <c>&lt;svg&gt;</c> element, so its
    /// elements are SVG elements (a <c>&lt;foreignObject&gt;</c> switches back to HTML). Use it for markup that is
    /// cloned into an <c>&lt;svg&gt;</c>, such as a row of circles; the .nwui generator does this for blocks inside
    /// an <c>&lt;svg&gt;</c>.
    /// </summary>
    public static Template Svg(string html) => new(html, svg: true);

    /// <summary>For generated code: SVG content whose holes are known (see <see cref="Template(string, string)"/>).</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static Template Svg(string html, string holes) => new(html, holes, svg: true);

    internal int Id { get; }

    internal string Html { get; }

    /// <summary>Whether the markup is SVG content (see <see cref="Svg(string)"/>).</summary>
    internal bool IsSvg { get; }

    /// <summary>Number of holes including the root (hole 0).</summary>
    public int HoleCount => kinds.Length;

    /// <summary>Clones the template into the DOM and returns handles to its holes.</summary>
    public TemplateInstance Clone()
    {
        var instance = new TemplateInstance(CloneBlock(), kinds, tags);
        Scope.Current?.Register(instance);
        return instance;
    }

    // Queues a clone and returns its first node id. The caller releases the block.
    internal int CloneBlock()
    {
#if NWUI_ISOLATED
        if (Renderer.Define(Id))
        {
            // Once per template and render. The lock makes the listeners Listen declared visible to this thread.
            lock (kinds)
            {
                frozen = true;
            }

            Renderer.DefineTemplate(Id, Html, IsSvg);
            for (var slot = 0; slot < listenerCount; slot++)
            {
                Renderer.TemplateListener(Id, listenerHoles![slot], listenerEvents![slot], slot, listenerFlags![slot], listenerKeys?[slot]);
            }
        }
#else
        if (definedIn != Renderer.Generation)
        {
            Renderer.DefineTemplate(Id, Html, IsSvg);
            for (var slot = 0; slot < listenerCount; slot++)
            {
                Renderer.TemplateListener(Id, listenerHoles![slot], listenerEvents![slot], slot, listenerFlags![slot], listenerKeys?[slot]);
            }

            definedIn = Renderer.Generation;
        }
#endif

        return Renderer.CloneTemplate(Id, kinds.Length);
    }

    internal string RootTag => tags[0];

    /// <summary>
    /// Declares that the element at <paramref name="hole"/> of every row cloned from this template listens for
    /// <paramref name="eventName"/>. The listeners are numbered in the order they are declared; a row's events
    /// function (see <see cref="TemplateRuntime.Rows{T, TKey}(Func{IReadOnlyList{T}}, Func{T, TKey}, Template, int, Action{TemplateRow, T}?, Action{TemplateRow, T}?, Action{TemplateRow, T, int, DomEvent}?)"/>)
    /// receives that number. The listener is part of the template, so a row costs no listener object and no op for
    /// it. Only events the host delegates can be declared (see <see cref="CanListen"/>; the host rejects others
    /// when it defines the template), at most 255 per template, and before the template is first cloned.
    /// </summary>
    public Template Listen(int hole, string eventName, ListenerFlags flags = ListenerFlags.None) =>
        Add(hole, eventName, Listener.Check(flags), null);

    /// <summary>
    /// Like <see cref="Listen(int, string, ListenerFlags)"/>, for a listener that prevents the default action only for
    /// the keys in <paramref name="keys"/>: give <see cref="ListenerFlags.PreventDefaultKeys"/> in
    /// <paramref name="flags"/> (see there for the list's form).
    /// </summary>
    public Template Listen(int hole, string eventName, ListenerFlags flags, string? keys) =>
        Add(hole, eventName, keys is null ? Listener.Check(flags) : Listener.CheckKeys(flags, keys), keys);

    private Template Add(int hole, string eventName, ListenerFlags flags, string? keys)
    {
        if (hole < 0 || hole >= kinds.Length || kinds[hole] != ElementHole)
        {
            throw new ArgumentOutOfRangeException(nameof(hole), "Hole " + hole.ToString() + " is not an element.");
        }

#if NWUI_ISOLATED
        lock (kinds)
        {
            if (frozen || listenerCount == 255)
#else
        {
            if (definedIn != -1 || listenerCount == 255)
#endif
            {
                throw new InvalidOperationException("Template listeners are declared before the first clone, at most 255 of them.");
            }

            if ((flags & (ListenerFlags.Capture | ListenerFlags.Passive)) != 0)
            {
                throw new ArgumentException("A template listener is delegated, so it cannot be Capture or Passive.", nameof(flags));
            }

            if (listenerHoles is null || listenerCount == listenerHoles.Length)
            {
                var size = listenerCount == 0 ? 4 : listenerCount * 2;
                Array.Resize(ref listenerHoles, size);
                Array.Resize(ref listenerEvents, size);
                Array.Resize(ref listenerFlags, size);

                // Grown with the others once a listener has keys, so CloneBlock can read every slot of it.
                if (listenerKeys is not null)
                {
                    Array.Resize(ref listenerKeys, size);
                }
            }

            listenerHoles![listenerCount] = (byte)hole;
            listenerEvents![listenerCount] = eventName;
            listenerFlags![listenerCount] = flags;
            if (keys is not null)
            {
                listenerKeys ??= new string?[listenerHoles.Length];
                listenerKeys[listenerCount] = keys;
            }

            listenerCount++;
        }

        return this;
    }

    /// <summary>
    /// Whether a template can <see cref="Listen(int, string, ListenerFlags)"/> for the event: the ones the browser host handles with one
    /// listener at its root (<c>DELEGATED</c> in <c>dom.mjs</c>; a test compares the two lists and the template
    /// compiler's). <see cref="Listen(int, string, ListenerFlags)"/> does not call this, so an app pays nothing for the list; the host checks.
    /// </summary>
    public static bool CanListen(string eventName) => eventName is
        "click" or "dblclick" or "contextmenu" or "input" or "change" or "beforeinput" or "submit" or
        "keydown" or "keyup" or "mousedown" or "mouseup" or "pointerdown" or "pointerup" or "focusin" or "focusout";

    internal bool HasListeners => listenerCount > 0;

    internal string ListenerEvent(int slot) => listenerEvents![slot];

    // A handle to a clone whose block someone else releases.
    internal TemplateInstance InstanceAt(int first) => new(first, kinds, tags, owned: false);

    /// <summary>
    /// Finds the holes the same way the host does: the first element is the root, then every element with a
    /// <c>$</c> attribute and every <c>&lt;!--$--&gt;</c> / <c>&lt;!--@--&gt;</c> comment, in source order.
    /// </summary>
    /// <remarks>
    /// ASCII-only and without culture-aware or case-insensitive string APIs: those pull Unicode tables
    /// into the Wasm, which would cost far more than this scanner.
    /// </remarks>
    private static void Scan(string html, out byte[] kinds, out string[] tags)
    {
        kinds = new byte[8];
        tags = new string[8];
        var count = 0;
        var i = 0;
        while (i < html.Length)
        {
            if (html[i] != '<')
            {
                i++;
                continue;
            }

            if (At(html, i, "<!--"))
            {
                var end = Find(html, "-->", i + 4);
                if (end < 0)
                {
                    throw new ArgumentException("Template: unterminated comment.", nameof(html));
                }

                if (end == i + 5 && html[i + 4] is '$' or '@')
                {
                    if (count == 0)
                    {
                        throw new ArgumentException("Template: a hole cannot come before the root element.", nameof(html));
                    }

                    Add(ref kinds, ref tags, ref count, html[i + 4] == '$' ? TextHole : AnchorHole, string.Empty);
                }

                i = end + 3;
                continue;
            }

            if (i + 1 >= html.Length || !IsAsciiLetter(html[i + 1]))
            {
                // End tag, doctype or stray '<'.
                var close = html.IndexOf('>', i + 1);
                i = close < 0 ? html.Length : close + 1;
                continue;
            }

            var nameStart = i + 1;
            i = nameStart;
            while (i < html.Length && !IsTagEnd(html[i]))
            {
                i++;
            }

            var tag = LowerAscii(html.Substring(nameStart, i - nameStart));
            var isRoot = count == 0;
            if (isRoot)
            {
                Add(ref kinds, ref tags, ref count, ElementHole, tag);
            }

            // Attributes.
            while (i < html.Length && html[i] != '>')
            {
                var c = html[i];
                if (IsSpace(c) || c == '/')
                {
                    i++;
                    continue;
                }

                var attrStart = i;
                while (i < html.Length && !IsTagEnd(html[i]) && html[i] != '=')
                {
                    i++;
                }

                var isMarker = i - attrStart == 1 && html[attrStart] == '$';
                while (i < html.Length && IsSpace(html[i]))
                {
                    i++;
                }

                if (i < html.Length && html[i] == '=')
                {
                    i++;
                    while (i < html.Length && IsSpace(html[i]))
                    {
                        i++;
                    }

                    if (i < html.Length && html[i] is '"' or '\'')
                    {
                        var endQuote = html.IndexOf(html[i], i + 1);
                        i = endQuote < 0 ? html.Length : endQuote + 1;
                    }
                    else
                    {
                        while (i < html.Length && !IsSpace(html[i]) && html[i] != '>')
                        {
                            i++;
                        }
                    }
                }

                if (isMarker && !isRoot)
                {
                    Add(ref kinds, ref tags, ref count, ElementHole, tag);
                }
            }

            i++;
            if (tag is "script" or "style" or "textarea" or "title")
            {
                i = IndexOfEndTag(html, tag, i);
            }
        }

        if (count == 0)
        {
            throw new ArgumentException("Template: the HTML must contain a root element.", nameof(html));
        }

        // Array.Resize rather than Array.Copy(Array, Array, int): the untyped Copy brings the base library's copy
        // with primitive widening (about 5 KB of Wasm), and Resize<byte> and Resize<string> are there already.
        if (count != kinds.Length)
        {
            Array.Resize(ref kinds, count);
            Array.Resize(ref tags, count);
        }
    }

    private static void Add(ref byte[] kinds, ref string[] tags, ref int count, byte kind, string tag)
    {
        // Resize rather than Copy, as in Scan.
        if (count == kinds.Length)
        {
            Array.Resize(ref kinds, count * 2);
            Array.Resize(ref tags, count * 2);
        }

        kinds[count] = kind;
        tags[count] = tag;
        count++;
    }

    private static bool At(string s, int index, string value)
    {
        if (index + value.Length > s.Length)
        {
            return false;
        }

        for (var j = 0; j < value.Length; j++)
        {
            if (s[index + j] != value[j])
            {
                return false;
            }
        }

        return true;
    }

    private static int Find(string s, string value, int from)
    {
        for (var i = s.IndexOf(value[0], from); i >= 0; i = s.IndexOf(value[0], i + 1))
        {
            if (At(s, i, value))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsTagEnd(char c) => IsSpace(c) || c == '>' || c == '/';

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static bool IsAsciiLetter(char c) => (uint)((c | 0x20) - 'a') <= 'z' - 'a';

    private static string LowerAscii(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                var chars = s.ToCharArray();
                for (var j = i; j < chars.Length; j++)
                {
                    if (chars[j] is >= 'A' and <= 'Z')
                    {
                        chars[j] = (char)(chars[j] | 0x20);
                    }
                }

                return new string(chars);
            }
        }

        return s;
    }

    /// <summary>Index of <c>&lt;/tag</c> (any case) at or after <paramref name="from"/>, or the end of the string.</summary>
    private static int IndexOfEndTag(string html, string tag, int from)
    {
        for (var i = Find(html, "</", from); i >= 0; i = Find(html, "</", i + 2))
        {
            var j = 0;
            while (j < tag.Length && i + 2 + j < html.Length && (char)(html[i + 2 + j] | 0x20) == tag[j])
            {
                j++;
            }

            if (j == tag.Length)
            {
                return i;
            }
        }

        return html.Length;
    }
    internal byte KindOf(int hole) => kinds[hole];
}

/// <summary>
/// A cloned <see cref="Template"/>: handles to its holes. Hole 0 is <see cref="Root"/>. Owned by the scope it
/// was cloned in, which releases all its nodes at once.
/// </summary>
public sealed class TemplateInstance : IDisposable
{
    // Hole i has node id first + i. Element handles are created on demand; text holes never need one.
    private readonly int first;
    private readonly byte[] kinds;
    private readonly string[] tags;
    private Element? root;
    private bool released;

    internal TemplateInstance(int first, byte[] kinds, string[] tags, bool owned = true)
    {
        this.first = first;
        this.kinds = kinds;
        this.tags = tags;
        released = !owned;
    }

    /// <summary>The root element (hole 0).</summary>
    public Element Root => root ??= new Element(first, tags[0]);

    /// <summary>The element marked with <c>$</c> at <paramref name="hole"/>.</summary>
    public Element Element(int hole)
    {
        Expect(hole, Template.ElementHole, "an element ('<tag $>')");
        return hole == 0 ? Root : new Element(first + hole, tags[hole]);
    }

    /// <summary>Adds attributes, listeners or children to an element hole, or inserts content at a <c>&lt;!--@--&gt;</c> hole.</summary>
    public TemplateInstance With(int hole, params Content[] content)
    {
        var target = WithTarget(hole);
        for (var i = 0; i < content.Length; i++)
        {
            content[i].ApplyTo(target);
        }

        return this;
    }

    /// <summary>Adds one attribute, listener or child to an element hole, or inserts one piece of content at a
    /// <c>&lt;!--@--&gt;</c> hole, without allocating a <c>params</c> array.</summary>
    public TemplateInstance With(int hole, Content content)
    {
        content.ApplyTo(WithTarget(hole));
        return this;
    }

    /// <summary>Applies two pieces of content to a hole, in order, without allocating a <c>params</c> array.</summary>
    public TemplateInstance With(int hole, Content first, Content second)
    {
        var target = WithTarget(hole);
        first.ApplyTo(target);
        second.ApplyTo(target);
        return this;
    }

    /// <summary>Applies three pieces of content to a hole, in order, without allocating a <c>params</c> array.</summary>
    public TemplateInstance With(int hole, Content first, Content second, Content third)
    {
        var target = WithTarget(hole);
        first.ApplyTo(target);
        second.ApplyTo(target);
        third.ApplyTo(target);
        return this;
    }

    // The element a hole's content applies to. An insertion point is a comment; the host turns "append to it" into
    // "insert before it".
    private Element WithTarget(int hole)
    {
        if (hole < 0 || hole >= kinds.Length || kinds[hole] == Template.TextHole)
        {
            throw new ArgumentOutOfRangeException(nameof(hole), "Hole " + hole.ToString() + " is not an element or insertion point.");
        }

        return hole == 0 ? Root : new Element(first + hole, tags[hole]);
    }

    /// <summary>Sets the text of a <c>&lt;!--$--&gt;</c> hole.</summary>
    public TemplateInstance Text(int hole, string text)
    {
        Renderer.SetText(Expect(hole, Template.TextHole, "a text hole ('<!--$-->')"), text);
        return this;
    }

    /// <summary>Sets the text of a <c>&lt;!--$--&gt;</c> hole to a number without building a string.</summary>
    public TemplateInstance Text(int hole, int value)
    {
        Renderer.SetTextInt(Expect(hole, Template.TextHole, "a text hole ('<!--$-->')"), value);
        return this;
    }

    /// <summary>Binds a <c>&lt;!--$--&gt;</c> hole to a number; the host formats it.</summary>
    public TemplateInstance Text(int hole, Func<int> value)
    {
        _ = new IntTextBinding(Expect(hole, Template.TextHole, "a text hole ('<!--$-->')"), value);
        return this;
    }

    /// <summary>Binds a <c>&lt;!--$--&gt;</c> hole to reactive text; <c>null</c> is shown as no text.</summary>
    public TemplateInstance Text(int hole, Func<string?> text)
    {
        _ = new TextBinding(Expect(hole, Template.TextHole, "a text hole ('<!--$-->')"), text);
        return this;
    }

    /// <summary>Binds a <c>&lt;!--$--&gt;</c> hole to any value, formatted with the invariant culture.</summary>
    public TemplateInstance Text<T>(int hole, Func<T> value) =>
        Text(hole, () => TemplateRuntime.Str(value()) ?? string.Empty);

    /// <summary>Hands out an element hole (e.g. to keep a reference for <c>Focus()</c>).</summary>
    public TemplateInstance Ref(int hole, out Element element)
    {
        element = Element(hole);
        return this;
    }

    /// <summary>Releases the host nodes of all holes. Called by the owning scope; later calls do nothing.</summary>
    public void Dispose()
    {
        // Released ids are reused, so releasing the block twice would hand it to two clones.
        if (released)
        {
            return;
        }

        released = true;
        Renderer.ReleaseBlock(first, kinds.Length);
    }

    /// <summary>Returns the node id of <paramref name="hole"/> after checking its kind.</summary>
    private int Expect(int hole, byte kind, string what)
    {
        if (hole < 0 || hole >= kinds.Length || kinds[hole] != kind)
        {
            throw new ArgumentOutOfRangeException(nameof(hole), "Hole " + hole.ToString() + " is not " + what + ".");
        }

        return first + hole;
    }
}
