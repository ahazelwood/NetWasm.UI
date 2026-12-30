using NetWasm.UI.Dom;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NetWasm.UI.Server;

/// <summary>
/// Decodes render batches into a server-side DOM (<see cref="HtmlNode"/>) and serializes what is mounted to HTML.
/// It decodes the same format as dom.mjs and FakeDomHost (keep the three in sync); what only matters in a browser
/// (listeners, focus, method calls, resize observers) is skipped, and portal content is not written.
/// </summary>
internal sealed class HtmlDomHost : IDomHost, IAssetHost
{
    private HtmlNode?[] nodes = new HtmlNode?[256];
    private readonly Dictionary<int, HtmlTemplate> templates = new();

    // Templates are parsed once per process: their HTML is compile-time text, so the same id has the same markup.
    private static readonly Dictionary<string, HtmlTemplate> Parsed = new();

    /// <summary>The page the render goes into (see <see cref="ServerRenderOptions.Page"/>).</summary>
    public string? Page { get; set; }

    public string? BasePath { get; set; }

    private AssetUrls? assets;

    string IAssetHost.Asset(string path) => (assets ??= FindAssets()).Asset(path);

    string IAssetHost.AssetSet(string set) => (assets ??= FindAssets()).AssetSet(set);

    // Once per render, and only for an app that uses it.
    private AssetUrls FindAssets()
    {
        const string open = "<meta name=\"nwui-files\" content=\"";
        var root = (BasePath ?? string.Empty).Trim('/');
        root = root.Length == 0 ? "/" : "/" + Encode(root) + "/";
        var start = Page?.IndexOf(open, StringComparison.Ordinal) ?? -1;
        var end = start < 0 ? -1 : Page!.IndexOf('"', start + open.Length);
        return new AssetUrls(end < 0 ? root : root + " " + Page!.Substring(start + open.Length, end - start - open.Length));
    }

    // As the browser has it, and as MapNetWasmUI writes it in the page's <base>. What is encoded already stays.
    private static string Encode(string path)
    {
        const string hex = "0123456789ABCDEF";
        var result = new StringBuilder(path.Length);
        var bytes = Encoding.UTF8.GetBytes(path);
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            var plain = b == '%'
                ? i + 2 < bytes.Length && Uri.IsHexDigit((char)bytes[i + 1]) && Uri.IsHexDigit((char)bytes[i + 2])
                : b > ' ' && b < 127 && "\"<>`{}?#^|\\".IndexOf((char)b) < 0;
            if (plain)
            {
                result.Append((char)b);
            }
            else
            {
                result.Append('%').Append(hex[b >> 4]).Append(hex[b & 15]);
            }
        }

        return result.ToString();
    }

    /// <summary>The node mounted into the page, or null before <c>App.Mount</c>.</summary>
    public HtmlNode? Root { get; private set; }


    public string Html()
    {
        if (Root is null)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        Root.Write(sb, null);
        return sb.ToString();
    }

    public void ApplyBatch(ReadOnlySpan<byte> ops)
    {
        var pos = 0;
        while (pos < ops.Length)
        {
            var op = (Op)ops[pos++];
            switch (op)
            {
                case Op.CreateElement:
                case Op.CreateSvgElement:
                {
                    var id = ReadInt(ops, ref pos);
                    var tag = ReadName(ops, ref pos);
                    Set(id, new HtmlNode(HtmlNodeKind.Element, tag, svg: op == Op.CreateSvgElement));
                    break;
                }
                case Op.CreateText:
                {
                    var id = ReadInt(ops, ref pos);
                    Set(id, new HtmlNode(HtmlNodeKind.Text, text: ReadString(ops, ref pos)));
                    break;
                }
                case Op.CreateAnchor:
                    Set(ReadInt(ops, ref pos), new HtmlNode(HtmlNodeKind.Comment));
                    break;
                case Op.SetText:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    n.Text = ReadString(ops, ref pos);
                    n.Raw = false;
                    break;
                }
                case Op.SetTextInt:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    n.Text = ReadInt(ops, ref pos).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    n.Raw = false;
                    break;
                }
                case Op.SetAttribute:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    var name = ReadName(ops, ref pos);
                    n.SetAttribute(name, HtmlText.EscapeAttribute(ReadString(ops, ref pos)));
                    break;
                }
                case Op.RemoveAttribute:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    n.RemoveAttribute(ReadString(ops, ref pos));
                    break;
                }
                case Op.SetProperty:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    var name = ReadString(ops, ref pos);
                    var value = ReadString(ops, ref pos);
                    if (name == "innerText" && !n.Svg)
                    {
                        SetInnerText(n, value);
                        break;
                    }

                    (n.Properties ??= new Dictionary<string, object>())[name] = value;
                    break;
                }
                case Op.SetSelectedValues:
                {
                    // A <select multiple>: its options with these values are written as selected.
                    var n = Get(ReadInt(ops, ref pos));
                    var count = ReadInt(ops, ref pos);
                    var values = new HashSet<string>(StringComparer.Ordinal);
                    for (var k = 0; k < count; k++)
                    {
                        values.Add(ReadString(ops, ref pos));
                    }

                    n.SelectedValues = values;
                    break;
                }
                case Op.SetBoolProperty:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    var name = ReadString(ops, ref pos);
                    (n.Properties ??= new Dictionary<string, object>())[name] = ReadByte(ops, ref pos) != 0;
                    break;
                }
                case Op.AppendChild:
                {
                    var parent = Get(ReadInt(ops, ref pos));
                    var child = Get(ReadInt(ops, ref pos));
                    if (parent.Kind == HtmlNodeKind.Comment)
                    {
                        // An insertion point: the child goes before it.
                        (parent.Parent ?? throw new InvalidOperationException("An insertion point has no parent.")).Insert(child, parent);
                    }
                    else
                    {
                        parent.Insert(child, null);
                    }

                    break;
                }
                case Op.InsertBefore:
                {
                    var reference = Get(ReadInt(ops, ref pos));
                    var child = Get(ReadInt(ops, ref pos));
                    (reference.Parent ?? throw new InvalidOperationException("InsertBefore: the reference has no parent.")).Insert(child, reference);
                    break;
                }
                case Op.Remove:
                case Op.RemoveAnimated:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    n.Detach();
                    if (ReferenceEquals(n, Root))
                    {
                        Root = null;
                    }

                    break;
                }
                case Op.RemoveRange:
                {
                    var first = Get(ReadInt(ops, ref pos));
                    var end = Get(ReadInt(ops, ref pos));
                    // The nodes from first up to (not including) end, along the sibling links.
                    for (var n = first; n is not null && !ReferenceEquals(n, end);)
                    {
                        var next = n.NextSibling;
                        n.Detach();
                        n = next;
                    }
                    break;
                }
                case Op.Release:
                {
                    var id = ReadInt(ops, ref pos);
                    if ((uint)id < (uint)nodes.Length)
                    {
                        nodes[id] = null;
                    }

                    break;
                }
                case Op.ReleaseBlock:
                {
                    var first = ReadInt(ops, ref pos);
                    var count = ReadInt(ops, ref pos);
                    var end = (int)Math.Min((long)first + count, nodes.Length);
                    if (first >= 0 && first < end)
                    {
                        Array.Clear(nodes, first, end - first);
                    }

                    break;
                }
                case Op.AddListener:
                    Skip(ops, ref pos, 4);
                    SkipString(ops, ref pos);
                    Skip(ops, ref pos, 5);
                    SkipKeys(ops, ref pos);
                    break;
                case Op.RemoveListener:
                    Skip(ops, ref pos, 8);
                    break;
                case Op.Mount:
                {
                    var n = Get(ReadInt(ops, ref pos));
                    SkipString(ops, ref pos);
                    n.Detach();
                    Root = n;
                    break;
                }
                case Op.Portal:
                {
                    // Portal content goes to another part of the page; the browser app adds it when it starts.
                    Get(ReadInt(ops, ref pos)).Detach();
                    SkipString(ops, ref pos);
                    break;
                }
                case Op.Focus:
                    Skip(ops, ref pos, 4);
                    break;
                case Op.FocusEdge:
                    Skip(ops, ref pos, 5);
                    break;
                case Op.Call:
                {
                    Skip(ops, ref pos, 4);
                    SkipString(ops, ref pos);
                    var count = ReadByte(ops, ref pos);
                    for (var k = 0; k < count; k++)
                    {
                        SkipString(ops, ref pos);
                    }

                    break;
                }
                case Op.AddGlobalListener:
                    Skip(ops, ref pos, 1);
                    SkipString(ops, ref pos);
                    Skip(ops, ref pos, 5);
                    SkipKeys(ops, ref pos);
                    Skip(ops, ref pos, 4);
                    break;
                case Op.RemoveGlobalListener:
                    Skip(ops, ref pos, 4);
                    break;
                case Op.ObserveResize:
                    Skip(ops, ref pos, 8);
                    break;
                case Op.ScrollTo:
                    // Nothing scrolls on the server: id, mode and two doubles.
                    Skip(ops, ref pos, 4 + 1 + 16);
                    break;
                case Op.DefineTemplate:
                case Op.DefineSvgTemplate:
                {
                    var id = ReadInt(ops, ref pos);
                    var html = ReadString(ops, ref pos);
                    var svg = op == Op.DefineSvgTemplate;
                    var cacheKey = svg ? "svg:" + html : html;
                    HtmlTemplate? template;
                    lock (Parsed)
                    {
                        if (!Parsed.TryGetValue(cacheKey, out template))
                        {
                            Parsed[cacheKey] = template = HtmlTemplate.Parse(html, svg);
                        }
                    }

                    templates[id] = template;
                    break;
                }
                case Op.TemplateListener:
                    Skip(ops, ref pos, 8);
                    SkipString(ops, ref pos);
                    Skip(ops, ref pos, 2);
                    SkipKeys(ops, ref pos);
                    break;
                case Op.CloneTemplate:
                {
                    var id = ReadInt(ops, ref pos);
                    var first = ReadInt(ops, ref pos);
                    if (!templates.TryGetValue(id, out var template))
                    {
                        ThrowNoTemplate(id);
                    }

                    var holes = template.Clone();
                    for (var h = 0; h < holes.Length; h++)
                    {
                        Set(first + h, holes[h]);
                    }

                    break;
                }
                default:
                    throw new InvalidOperationException($"NetWasm.UI: unknown op {op} at {pos - 1}.");
            }
        }
    }

    // As the browser does (a contenteditable element bound with BindText): the text, with a <br> for each line break.
    private static void SetInnerText(HtmlNode n, string value)
    {
        n.RemoveChildren();

        var lines = value.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                n.Insert(new HtmlNode(HtmlNodeKind.Element, "br"), null);
            }

            if (lines[i].Length > 0)
            {
                n.Insert(new HtmlNode(HtmlNodeKind.Text, text: lines[i]), null);
            }
        }
    }

    // More nodes than a page can have. A higher id is not from the renderer, and the table would grow to fit it.
    private const int MaxNodes = 1 << 26;

    private void Set(int id, HtmlNode node)
    {
        if (id is < 0 or >= MaxNodes)
        {
            ThrowNotAnId(id);
        }

        if (id >= nodes.Length)
        {
            var size = nodes.Length;
            while (size <= id)
            {
                size *= 2;
            }

            Array.Resize(ref nodes, size);
        }

        nodes[id] = node;
    }

    private HtmlNode Get(int id) =>
        ((uint)id < (uint)nodes.Length ? nodes[id] : null) ?? throw new InvalidOperationException($"NetWasm.UI: node {id} does not exist.");

    // The errors are methods of their own: a message built in the small readers below makes them too large to inline,
    // and every number and text of a page is read with them.
    [DoesNotReturn]
    private static void ThrowNotAnId(int id) =>
        throw new InvalidOperationException($"NetWasm.UI: {id} is not a node id.");

    [DoesNotReturn]
    private static void ThrowNoTemplate(int id) =>
        throw new InvalidOperationException($"NetWasm.UI: template {id} does not exist.");

    [DoesNotReturn]
    private static void ThrowEnds(int length, string part, int pos) =>
        throw new InvalidOperationException($"NetWasm.UI: the batch of {length} bytes ends in the {part} at {pos}.");

    [DoesNotReturn]
    private static void ThrowDoesNotFit(int text, int pos, int length) =>
        throw new InvalidOperationException($"NetWasm.UI: a text of {text} bytes at {pos} does not fit in the batch of {length} bytes.");

    private static int ReadInt(ReadOnlySpan<byte> b, ref int pos)
    {
        if (b.Length - pos < 4)
        {
            ThrowEnds(b.Length, "number", pos);
        }

        var v = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(pos));
        pos += 4;
        return v;
    }

    private static byte ReadByte(ReadOnlySpan<byte> b, ref int pos)
    {
        Skip(b, ref pos, 1);
        return b[pos - 1];
    }

    // Passes over what the server doesn't use, which must be there all the same.
    private static void Skip(ReadOnlySpan<byte> b, ref int pos, int count)
    {
        if (b.Length - pos < count)
        {
            ThrowEnds(b.Length, "op", pos);
        }

        pos += count;
    }

    // The bytes of a text: its length, then the text. A length that is negative or runs past the end throws: skipping a
    // negative one would go back and read the same ops for ever.
    private static ReadOnlySpan<byte> ReadBytes(ReadOnlySpan<byte> b, ref int pos)
    {
        var len = ReadInt(b, ref pos);
        if (len < 0 || len > b.Length - pos)
        {
            ThrowDoesNotFit(len, pos, b.Length);
        }

        var bytes = b.Slice(pos, len);
        pos += len;
        return bytes;
    }

    private static string ReadString(ReadOnlySpan<byte> b, ref int pos) => Encoding.UTF8.GetString(ReadBytes(b, ref pos));

    // Tag and attribute names repeat on every row: a name read before is used again when its bytes are the same, in any
    // script. A slot holds the last name that fell in it; the factors give nearly all common names one of their own.
    // For this render only, and made after its first names: on a small page few repeat, and the table is 1 KB.
    private const int NamesBeforeTable = 32;
    private (byte[] Bytes, string Text)[]? names;
    private int namesRead;

    private string ReadName(ReadOnlySpan<byte> b, ref int pos)
    {
        var bytes = ReadBytes(b, ref pos);
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        if (names is null)
        {
            if (namesRead++ < NamesBeforeTable)
            {
                return Encoding.UTF8.GetString(bytes);
            }

            names = new (byte[], string)[64];
        }

        ref var known = ref names[(bytes.Length * 17 + bytes[0] * 7 + bytes[bytes.Length / 2] * 14 + bytes[bytes.Length - 1]) & 63];
        if (!bytes.SequenceEqual(known.Bytes))
        {
            known = (bytes.ToArray(), Encoding.UTF8.GetString(bytes));
        }

        return known.Text;
    }

    // The key list after a listener's flags byte (at pos - 1), when the flags have PreventDefaultKeys.
    private static void SkipKeys(ReadOnlySpan<byte> ops, ref int pos)
    {
        if ((ops[pos - 1] & (byte)ListenerFlags.PreventDefaultKeys) != 0)
        {
            SkipString(ops, ref pos);
        }
    }

    private static void SkipString(ReadOnlySpan<byte> b, ref int pos) => _ = ReadBytes(b, ref pos);
}
