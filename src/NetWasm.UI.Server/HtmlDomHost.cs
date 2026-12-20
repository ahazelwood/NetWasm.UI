using System;
using System.Collections.Generic;
using System.Text;
using NetWasm.UI.Dom;

namespace NetWasm.UI.Server;

/// <summary>
/// Decodes render batches into a server-side DOM (<see cref="HtmlNode"/>) and serializes what is mounted to HTML.
/// It decodes the same format as dom.mjs and FakeDomHost (keep the three in sync); what only matters in a browser
/// (listeners, focus, method calls, resize observers) is skipped, and portal content is not written.
/// </summary>
internal sealed class HtmlDomHost : IDomHost
{
    private HtmlNode?[] nodes = new HtmlNode?[256];
    private readonly Dictionary<int, HtmlTemplate> templates = new();

    // Templates are parsed once per process: their HTML is compile-time text, so the same id has the same markup.
    private static readonly Dictionary<string, HtmlTemplate> Parsed = new();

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
                    var tag = ReadString(ops, ref pos);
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
                    var name = ReadString(ops, ref pos);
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
                    (n.Properties ??= new Dictionary<string, object>())[name] = ops[pos++] != 0;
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
                    var siblings = first.Parent!.Children!;
                    var from = siblings.IndexOf(first);
                    var to = siblings.IndexOf(end);
                    for (var k = from; k < to; k++)
                    {
                        siblings[k].Parent = null;
                    }

                    siblings.RemoveRange(from, to - from);
                    break;
                }
                case Op.Release:
                {
                    var id = ReadInt(ops, ref pos);
                    if (id < nodes.Length)
                    {
                        nodes[id] = null;
                    }

                    break;
                }
                case Op.ReleaseBlock:
                {
                    var first = ReadInt(ops, ref pos);
                    var count = ReadInt(ops, ref pos);
                    var end = Math.Min(first + count, nodes.Length);
                    if (first < end)
                    {
                        Array.Clear(nodes, first, end - first);
                    }

                    break;
                }
                case Op.AddListener:
                    pos += 4;
                    SkipString(ops, ref pos);
                    pos += 5;
                    SkipKeys(ops, ref pos);
                    break;
                case Op.RemoveListener:
                    pos += 8;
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
                    pos += 4;
                    break;
                case Op.FocusEdge:
                    pos += 5;
                    break;
                case Op.Call:
                {
                    pos += 4;
                    SkipString(ops, ref pos);
                    var count = ops[pos++];
                    for (var k = 0; k < count; k++)
                    {
                        SkipString(ops, ref pos);
                    }

                    break;
                }
                case Op.AddGlobalListener:
                    pos += 1;
                    SkipString(ops, ref pos);
                    pos += 5;
                    SkipKeys(ops, ref pos);
                    pos += 4;
                    break;
                case Op.RemoveGlobalListener:
                    pos += 4;
                    break;
                case Op.ObserveResize:
                    pos += 8;
                    break;
                case Op.ScrollTo:
                    // Nothing scrolls on the server: id, mode and two doubles.
                    pos += 4 + 1 + 16;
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
                    pos += 8;
                    SkipString(ops, ref pos);
                    pos += 2;
                    SkipKeys(ops, ref pos);
                    break;
                case Op.CloneTemplate:
                {
                    var id = ReadInt(ops, ref pos);
                    var first = ReadInt(ops, ref pos);
                    var holes = templates[id].Clone();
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
        if (n.Children is { } children)
        {
            foreach (var child in children)
            {
                child.Parent = null;
            }

            children.Clear();
        }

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

    private void Set(int id, HtmlNode node)
    {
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
        (id < nodes.Length ? nodes[id] : null) ?? throw new InvalidOperationException($"NetWasm.UI: node {id} does not exist.");

    private static int ReadInt(ReadOnlySpan<byte> b, ref int pos)
    {
        var v = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
        pos += 4;
        return v;
    }

    private static string ReadString(ReadOnlySpan<byte> b, ref int pos)
    {
        var len = ReadInt(b, ref pos);
        var s = Encoding.UTF8.GetString(b.Slice(pos, len));
        pos += len;
        return s;
    }

    // The key list after a listener's flags byte (at pos - 1), when the flags have PreventDefaultKeys.
    private static void SkipKeys(ReadOnlySpan<byte> ops, ref int pos)
    {
        if ((ops[pos - 1] & (byte)ListenerFlags.PreventDefaultKeys) != 0)
        {
            SkipString(ops, ref pos);
        }
    }

    private static void SkipString(ReadOnlySpan<byte> b, ref int pos)
    {
        var len = ReadInt(b, ref pos);
        pos += len;
    }
}
