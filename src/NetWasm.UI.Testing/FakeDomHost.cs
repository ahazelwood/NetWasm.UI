using System.Globalization;
using System.Text;
using NetWasm.UI.Dom;

namespace NetWasm.UI.Testing;

/// <summary>
/// Decodes render batches into an in-memory DOM so tests can assert on the resulting tree.
/// This is the reference decoder; dom.mjs implements the same format for the browser. Internal: it mirrors the op
/// protocol, which changes between releases. <see cref="TestRenderer"/> is the public surface over it.
/// </summary>
internal sealed class FakeDomHost : IDomHost, IDomQueries, IDomTextQueries, IDomContentQueries, IDomOrderQueries, IFileHost, IAnnouncerHost, IEventHost, IEventDataHost, IPointerHost, ITargetHost, ICapsLockHost, IKeyHost, IPointerCaptureHost, ISelectionHost, ITextSelectionHost, IScrollToHost, IKeepHost, IUserTimeHost, IFormResetHost, IVersionHost, IAssetHost
{
    public sealed class FakeNode
    {
        public int Id { get; set; }
        public string Kind { get; init; } = "";   // element | text | anchor
        public string Tag { get; init; } = "";

        /// <summary>An element in the SVG namespace (as dom.mjs makes for Op.CreateSvgElement and SVG content).</summary>
        public bool Svg { get; init; }
        public string Text { get; set; } = "";
        public Dictionary<string, string> Attributes { get; } = new();
        public Dictionary<string, object> Properties { get; } = new();
        public Dictionary<int, (string Event, byte Flags)> Listeners { get; } = new();

        /// <summary>Listeners this node has through its template (Op.TemplateListener), with its row's first node id.</summary>
        public List<(string Event, int Slot, byte Flags, int First)> RowListeners { get; } = new();
        public List<FakeNode> Children { get; } = new();
        public FakeNode? Parent { get; set; }

        /// <summary>Where Op.ScrollTo left the content, or TestRenderer.Scroll. Not limited: there is no layout.</summary>
        public double ScrollLeft { get; set; }

        public double ScrollTop { get; set; }

        /// <summary>
        /// A text field's selection. As in a browser, a script that changes the value moves the caret to its end, and one
        /// that writes the same value again leaves it (Op.SetProperty).
        /// </summary>
        public SelectionRange Selection { get; set; }

        /// <summary>The value of a text field: its <c>value</c> property, else its attribute.</summary>
        public string FieldValue => Properties.TryGetValue("value", out var v) ? (string)v : Attributes.GetValueOrDefault("value", "");

        /// <summary>Whether the browser keeps a selection for this element: a textarea, or an input of a type that has one.</summary>
        public bool HasSelection => Tag == "textarea" || (Tag == "input" && !TypesWithoutSelection.Contains(Attributes.GetValueOrDefault("type", "text")));

        // By exclusion, as the browser treats a type it doesn't know as text.
        private static readonly HashSet<string> TypesWithoutSelection = new(StringComparer.OrdinalIgnoreCase)
        {
            "button", "checkbox", "color", "date", "datetime-local", "email", "file", "hidden", "image", "month", "number",
            "radio", "range", "reset", "submit", "time", "week",
        };

        /// <summary>Like <c>setSelectionRange</c>: indexes past the value's end mean its end, and an end before the start is the start.</summary>
        public void Select(int start, int end, bool backward = false)
        {
            end = Math.Min(end, FieldValue.Length);
            Selection = new SelectionRange(Math.Min(start, end), end, backward);
        }

        /// <summary>For the document's node: the page's text selection, if any.</summary>
        public FakeTextSelection? TextSelection { get; set; }

        /// <summary>For a <c>&lt;select multiple&gt;</c>: the values last set with Op.SetSelectedValues, if any.</summary>
        public HashSet<string>? SelectedValues { get; set; }

        /// <summary>
        /// For an <c>&lt;option&gt;</c>: whether it is selected, as the browser would show it. A select's
        /// <see cref="SelectedValues"/> decide when they were set, whenever the option was added; else its
        /// <c>selected</c> property or attribute.
        /// </summary>
        public bool IsSelected
        {
            get
            {
                for (var n = Parent; n is not null; n = n.Parent)
                {
                    if (n.Tag == "select")
                    {
                        if (n.SelectedValues is { } values)
                        {
                            return values.Contains(OptionValue);
                        }

                        break;
                    }
                }

                return Properties.TryGetValue("selected", out var p) ? p is true : Attributes.ContainsKey("selected");
            }
        }

        /// <summary>For an <c>&lt;option&gt;</c>: its <c>value</c> property or attribute, else its text.</summary>
        public string OptionValue =>
            Properties.TryGetValue("value", out var v) ? (string)v
            : Attributes.TryGetValue("value", out var a) ? a
            : string.Concat(Descendants().Where(d => d.Kind == "text").Select(d => d.Text)).Trim();

        public IEnumerable<FakeNode> Descendants()
        {
            foreach (var child in Children)
            {
                yield return child;
                foreach (var d in child.Descendants())
                {
                    yield return d;
                }
            }
        }

        private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "input", "br", "hr", "img", "meta", "link",
        };

        /// <summary>Serializes to a compact HTML-like string (anchors rendered as &lt;!----&gt;).</summary>
        public string ToHtml()
        {
            var sb = new StringBuilder();
            Write(sb);
            return sb.ToString();
        }

        private void Write(StringBuilder sb)
        {
            switch (Kind)
            {
                case "text":
                    sb.Append(Text);
                    return;
                case "anchor":
                    sb.Append("<!---->");
                    return;
            }

            sb.Append('<').Append(Tag);
            foreach (var (name, value) in Attributes.OrderBy(a => a.Key))
            {
                sb.Append(' ').Append(name);
                if (value.Length > 0)
                {
                    sb.Append("=\"").Append(value).Append('"');
                }
            }

            sb.Append('>');
            if (VoidTags.Contains(Tag!))
            {
                return;
            }

            foreach (var child in Children)
            {
                child.Write(sb);
            }

            sb.Append("</").Append(Tag).Append('>');
        }
    }

    public Dictionary<int, FakeNode> Nodes { get; } = new();
    private readonly Dictionary<int, FakeTemplate> templates = new();
    private readonly Dictionary<int, List<(int Hole, string Event, int Slot, byte Flags)>> templateListeners = new();
    public FakeNode Document { get; } = new() { Id = 0, Kind = "element", Tag = "body" };
    public List<(string Op, string Detail)> Log { get; } = new();

    /// <summary>The ids of the browser files the app released (IFileHost.ReleaseFile), in order; see <see cref="BrowserFile"/>.</summary>
    public List<int> ReleasedFiles { get; } = new();

    /// <summary>The ids of the browser files the app kept (IFileHost.KeepFile: it read them from an event), in order.</summary>
    public List<int> KeptFiles { get; } = new();
    public int BatchCount { get; private set; }

    // IEventHost: what the event being dispatched holds, as a test sets it before firing. The renderer only
    // calls these while a handler runs (DomEvent checks the dispatch number), so the fake needs no "dispatching" state.

    /// <summary>Whether the event being dispatched can be cancelled (false: as on a passive listener).</summary>
    public bool LiveCancelable { get; set; } = true;

    /// <summary>How many times a handler cancelled the event being dispatched (IEventHost.PreventDefault).</summary>
    public int PreventDefaultCalls { get; private set; }

    /// <summary>String lists by kind (NetWasm.UI.Dom.EventStrings): dataTransfer / clipboardData types.</summary>
    public Dictionary<int, string[]> LiveStrings { get; } = new();

    /// <summary>Texts by kind (NetWasm.UI.Dom.EventStrings): dataTransfer / clipboardData plain text.</summary>
    public Dictionary<int, string> LiveText { get; } = new();

    /// <summary>Number groups by kind (NetWasm.UI.Dom.EventNumbers), laid out as eventdata.mjs returns them.</summary>
    public Dictionary<int, double[]> LiveNumbers { get; } = new();

    /// <summary>The physical key (KeyboardEvent.code).</summary>
    public string LiveCode { get; set; } = "";

    double[] IEventDataHost.Numbers(int kind) => LiveNumbers.TryGetValue(kind, out var v) ? v : Array.Empty<double>();

    string IEventDataHost.Code() => LiveCode;

    bool IEventHost.PreventDefault()
    {
        if (!LiveCancelable)
        {
            return false;
        }

        PreventDefaultCalls++;
        Log.Add(("PreventDefault", ""));
        return true;
    }

    /// <summary>Whether an input method composes text during the event being dispatched (IKeyHost).</summary>
    public bool LiveComposes { get; set; }

    bool IKeyHost.Composes() => LiveComposes;

    /// <summary>The <c>pointerId</c> of the event being dispatched (IPointerHost); -1 for an event without one.</summary>
    public int LivePointerId { get; set; } = -1;

    int IPointerHost.PointerId() => LivePointerId;

    /// <summary>Whether Caps Lock is on for the event being dispatched (ICapsLockHost).</summary>
    public bool LiveCapsLock { get; set; }

    bool ICapsLockHost.CapsLock() => LiveCapsLock;

    /// <summary>The target of the event being dispatched (ITargetHost); null for the document or window.</summary>
    public FakeNode? LiveTarget { get; set; }

    bool ITargetHost.TargetMatches(string selector, int withinId) => new FakeTarget(this, LiveTarget).TargetMatches(selector, withinId);

    string? ITargetHost.TargetAttribute(string name, string? selector) => new FakeTarget(this, LiveTarget).TargetAttribute(name, selector);

    /// <summary>The captured pointers: pointer id → the element that has it (Element.SetPointerCapture).</summary>
    public Dictionary<int, FakeNode> PointerCaptures { get; } = new();

    /// <summary>
    /// The pointers whose capture took effect, which a browser does at the pointer's next event. An element removed
    /// before that never had the capture, so no <c>lostpointercapture</c> tells about it (as in Chromium and Firefox).
    /// </summary>
    public HashSet<int> EffectivePointerCaptures { get; } = new();

    bool IPointerCaptureHost.HasPointerCapture(int id, int pointerId)
    {
        Reads++;
        return PointerCaptures.TryGetValue(pointerId, out var holder) && Nodes.TryGetValue(id, out var node) && holder == node;
    }

    SelectionRange? ISelectionHost.GetSelectionRange(int id)
    {
        Reads++;
        return Nodes.TryGetValue(id, out var node) && node.HasSelection ? node.Selection : null;
    }

    SelectionRange? ITextSelectionHost.GetTextSelection(int id)
    {
        Reads++;
        return Nodes.TryGetValue(id, out var node) ? FakeTextSelection.Read(Document, node) : null;
    }

    void ITextSelectionHost.SetTextSelection(int id, SelectionRange range)
    {
        if (Nodes.TryGetValue(id, out var node))
        {
            FakeTextSelection.Select(Document, node, range);
        }
    }

    string ITextSelectionHost.SelectedText()
    {
        Reads++;
        return FakeTextSelection.Text(Document);
    }

    /// <summary>The user's time zone.</summary>
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;

    int IUserTimeHost.UserOffsetMinutes(double unixMilliseconds) =>
        (int)Math.Round(TimeZone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds((long)unixMilliseconds)).TotalMinutes);

    /// <summary>What a check finds (see <see cref="IVersionHost.WatchVersion"/>).</summary>
    private int versionState;

    private readonly List<VersionWatch> versionWatches = new();

    public string Version { get; } = "0000000000000000";

    /// <summary>How often the page was loaded again.</summary>
    public int Reloads { get; private set; }

    public void Deploy(bool required)
    {
        versionState = required ? 2 : 1;
        reloadedOnce = false;
        ReportVersion(versionWatches.FindAll(w => w.Checks), versionState);
    }

    /// <summary>Whether an answer to <see cref="IVersionHost.AskVersion"/> waits for <see cref="AnswerVersion"/>.</summary>
    public bool HoldsVersion { get; set; }

    /// <summary>Gives the answer, or that it can't be told, which only a watch with -1 hears.</summary>
    public void AnswerVersion(bool told = true) =>
        ReportVersion(versionWatches.FindAll(w => told || !w.Checks), told ? versionState : -1);

    private static void ReportVersion(List<VersionWatch> watches, int state)
    {
        foreach (var watch in watches)
        {
            // One that an earlier report stopped hears nothing, as in the browser.
            if (!watch.Stopped)
            {
                watch.Report(state);
            }
        }
    }

    private readonly AssetUrls assets = new("/");

    string IAssetHost.Asset(string path) => assets.Asset(path);

    string IAssetHost.AssetSet(string set) => assets.AssetSet(set);

    string IVersionHost.CurrentVersion() => Version;

    string IVersionHost.VersionName() => "1.0.0";

    void IVersionHost.AskVersion()
    {
        if (!HoldsVersion)
        {
            AnswerVersion();
        }
    }

    Task<bool> IVersionHost.CheckVersionAsync()
    {
        AnswerVersion();
        return Task.FromResult(versionState > 0);
    }

    Action IVersionHost.WatchVersion(int milliseconds, Action<int> report)
    {
        var watch = new VersionWatch(this, report, milliseconds >= 0);
        versionWatches.Add(watch);
        return watch.Stop;
    }

    void IVersionHost.ReloadPage() => Reloads++;

    // The page stays, so the same change of version reloads it once.
    private bool reloadedOnce;

    bool IVersionHost.ReloadPageOnce()
    {
        if (versionState == 0 || reloadedOnce)
        {
            return false;
        }

        reloadedOnce = true;
        Reloads++;
        return true;
    }

    private sealed class VersionWatch(FakeDomHost host, Action<int> report, bool checks)
    {
        public bool Checks => checks;

        public Action<int> Report => report;

        public bool Stopped { get; private set; }

        public void Stop()
        {
            Stopped = true;
            host.versionWatches.Remove(this);
        }
    }

    // The DOM methods a component's later reads or events depend on; the others are only logged.
    private void ApplyCall(FakeNode? node, string method, string[] args)
    {
        switch (method)
        {
            case "setPointerCapture" when node is not null:
                PointerCaptures[int.Parse(args[0], CultureInfo.InvariantCulture)] = node;
                break;
            case "releasePointerCapture":
                var pointer = int.Parse(args[0], CultureInfo.InvariantCulture);
                if (PointerCaptures.TryGetValue(pointer, out var holder) && holder == node)
                {
                    PointerCaptures.Remove(pointer);
                    EffectivePointerCaptures.Remove(pointer);
                }

                break;
            case "setSelectionRange" when node is { HasSelection: true }:
                node.Select(int.Parse(args[0], CultureInfo.InvariantCulture), int.Parse(args[1], CultureInfo.InvariantCulture),
                    args.Length > 2 && args[2] == "backward");
                break;
            case "select" when node is { HasSelection: true }:
                node.Select(0, int.MaxValue);
                break;
        }
    }

    string[] IEventHost.Strings(int kind) => LiveStrings.TryGetValue(kind, out var v) ? v : Array.Empty<string>();

    string IEventHost.Text(int kind, int maxLength)
    {
        var text = LiveText.TryGetValue(kind, out var v) ? v : string.Empty;
        return maxLength >= 0 && text.Length > maxLength ? text.Substring(0, maxLength) : text; // as events.mjs cuts it
    }

    /// <summary>How often the app told the host that it scrolls in code (<see cref="IScrollToHost"/>): once, before its first scroll.</summary>
    public int ScrollToUses { get; private set; }

    void IScrollToHost.UseScrollTo() => ScrollToUses++;

    void IFileHost.KeepFile(int fileId)
    {
        KeptFiles.Add(fileId);
        Log.Add(("KeepFile", $"{fileId}"));
    }

    void IFileHost.ReleaseFile(int fileId)
    {
        ReleasedFiles.Add(fileId);
        Log.Add(("ReleaseFile", $"{fileId}"));
    }

    /// <summary>
    /// The router's calls after a navigation with <see cref="Routing.RouterOptions.Focus"/> or
    /// <see cref="Routing.RouterOptions.Announce"/> on (IAnnouncerHost.AnnouncePage), in order, with the document's
    /// HTML at that moment, to check that the new page was in it.
    /// </summary>
    public List<(bool Focus, string FocusTarget, bool Announce, string Html)> Announcements { get; } = new();

    void IAnnouncerHost.AnnouncePage(bool focus, string focusTarget, bool announce)
    {
        Announcements.Add((focus, focusTarget, announce, Html));
        Log.Add(("AnnouncePage", $"{focus} {focusTarget} {announce}"));
    }

    /// <summary>The calls for kept content (IKeepHost), in order, with whether the element was in the document.</summary>
    public List<string> KeptCalls { get; } = new();

    void IKeepHost.Keep(int id, int step) => KeptCalls.Add(step == 0 ? "hide " + Nodes.ContainsKey(id) : "show " + (step == 2));

    /// <summary>The key lists of <see cref="ListenerFlags.PreventDefaultKeys"/> listeners (element, document and window) by handler id.</summary>
    public Dictionary<int, string> ListenerKeys { get; } = new();

    /// <summary>The key lists of <see cref="ListenerFlags.PreventDefaultKeys"/> template listeners by template id and slot.</summary>
    public Dictionary<(int Template, int Slot), string> TemplateListenerKeys { get; } = new();

    // As dom.mjs: releasing a node drops its listeners, so their key lists go too and ListenerKeys holds only live
    // listeners. Template key lists stay, as templates are never released.
    private void ReleaseNode(int id)
    {
        if (Nodes.Remove(id, out var node))
        {
            foreach (var handlerId in node.Listeners.Keys)
            {
                ListenerKeys.Remove(handlerId);
            }
        }
    }

    private void ReadKeys(byte[] ops, ref int pos, byte flags, int handlerId)
    {
        if ((flags & (byte)ListenerFlags.PreventDefaultKeys) != 0)
        {
            ListenerKeys[handlerId] = ReadString(ops, ref pos);
        }
    }

    /// <summary>Document/window listeners by handler id.</summary>
    public Dictionary<int, (GlobalTarget Target, string Event, byte Flags, int WithinId)> GlobalListeners { get; } = new();

    /// <summary>Resize observations: handler id → node id.</summary>
    public Dictionary<int, int> ResizeObservers { get; } = new();

    /// <summary>Html.OnFormReset registrations: handler id → control. The node, as an id is reused once its node is released.</summary>
    public Dictionary<int, FakeNode> FormResets { get; } = new();

    IDisposable? IFormResetHost.OnFormReset(int controlId, int handlerId)
    {
        if (!Nodes.TryGetValue(controlId, out var control))
        {
            return null;
        }

        FormResets[handlerId] = control;
        return new FormResetWatch(this, handlerId);
    }

    private sealed class FormResetWatch(FakeDomHost host, int handlerId) : IDisposable
    {
        public void Dispose() => host.FormResets.Remove(handlerId);
    }

    /// <summary>The form a node belongs to: for a form control, the one its <c>form</c> attribute names; else the closest around it.</summary>
    public FakeNode? FormOf(FakeNode node)
    {
        if (node.Tag is "button" or "fieldset" or "input" or "object" or "output" or "select" or "textarea"
            && node.Attributes.TryGetValue("form", out var id))
        {
            return Document.Descendants().FirstOrDefault(n => n.Tag == "form" && n.Attributes.GetValueOrDefault("id") == id);
        }

        var form = node;
        while (form is not null && form.Tag != "form")
        {
            form = form.Parent;
        }

        return form;
    }

    /// <summary>What a browser does to a form's own controls at a reset: each shows what its attributes (or its text) say again.</summary>
    public void ResetControls(FakeNode form)
    {
        foreach (var control in Document.Descendants().Where(n => n.Tag is "input" or "select" or "textarea").ToArray())
        {
            if (FormOf(control) != form)
            {
                continue;
            }

            // A hidden input's value is its attribute, so a reset leaves it.
            if (control.Tag != "input" || control.Attributes.GetValueOrDefault("type") != "hidden")
            {
                control.Properties.Remove("value");
            }

            control.Properties.Remove("checked");
            control.SelectedValues = null;
            foreach (var option in control.Descendants())
            {
                option.Properties.Remove("selected");
            }
        }
    }

    /// <summary>Portal targets: node id → selector.</summary>
    public Dictionary<int, string> Portals { get; } = new();

    /// <summary>Answers for the <see cref="IDomQueries"/> reads.</summary>
    public Dictionary<int, Rect> Rects { get; } = new();

    public int ActiveId { get; set; }

    /// <summary>The page's scroll position (Html.ScrollWindowTo, ScrollWindowBy, TestRenderer.ScrollWindow).</summary>
    public double WindowScrollTop { get; set; }

    public double WindowScrollLeft { get; set; }

    public Rect ViewportRect { get; set; } = new(0, 0, 1024, 768);

    public int Reads { get; private set; }

    /// <summary>The <see cref="GetText"/> calls among <see cref="Reads"/>, for tests that count text reads apart from
    /// the position reads that sorting items into DOM order makes.</summary>
    public int TextReads { get; private set; }

    public Rect GetRect(int id)
    {
        Reads++;
        return Rects.TryGetValue(id, out var r) ? r : default;
    }

    public int ActiveElementId()
    {
        Reads++;
        return ActiveId;
    }

    public bool Contains(int parentId, int childId)
    {
        Reads++;
        for (var n = Nodes.GetValueOrDefault(childId); n is not null; n = n.Parent)
        {
            if (n.Id == parentId && Nodes.ContainsKey(parentId) && ReferenceEquals(n, Nodes[parentId]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Like dom.mjs: an element or non-whitespace text between the two siblings. An element marked as leaving
    /// (<c>inert</c> and <c>data-state="closed"</c>, as removeAnimated marks it while its exit animation runs) doesn't
    /// count. Counts as one read.
    /// </summary>
    public bool HasContent(int startId, int endId)
    {
        Reads++;
        return ContentBetween(startId, endId);
    }

    /// <summary>The batch form the renderer uses: one read for all pairs, as dom.mjs answers it in one call.</summary>
    public void HasContent(ReadOnlySpan<int> anchors, Span<bool> results)
    {
        Reads++;
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = ContentBetween(anchors[2 * i], anchors[(2 * i) + 1]);
        }
    }

    /// <summary>
    /// Like dom.mjs: -1 when node <paramref name="firstId"/> comes first in the tree, 1 when the other does, 0 for the
    /// same node, a missing one, or nodes under different roots. Counts as one read.
    /// </summary>
    public int ComparePosition(int firstId, int secondId)
    {
        Reads++;
        if (!Nodes.TryGetValue(firstId, out var a) || !Nodes.TryGetValue(secondId, out var b) || a == b)
        {
            return 0;
        }

        var pa = ChainOf(a);
        var pb = ChainOf(b);
        if (pa[0] != pb[0])
        {
            return 0;
        }

        // Below the last shared ancestor the chains part at two siblings: one scan of their parent's children
        // orders them.
        var k = 1;
        while (k < pa.Count && k < pb.Count && pa[k] == pb[k])
        {
            k++;
        }

        if (k == pa.Count || k == pb.Count)
        {
            return k == pa.Count ? -1 : 1;   // an ancestor comes before what is inside it
        }

        foreach (var sibling in pa[k - 1].Children)
        {
            if (sibling == pa[k] || sibling == pb[k])
            {
                return sibling == pa[k] ? -1 : 1;
            }
        }

        return 0;
    }

    // The nodes from the root down to the node.
    private static List<FakeNode> ChainOf(FakeNode node)
    {
        var chain = new List<FakeNode> { node };
        for (; node.Parent is { } parent; node = parent)
        {
            chain.Add(parent);
        }

        chain.Reverse();
        return chain;
    }

    private bool ContentBetween(int startId, int endId)
    {
        if (!Nodes.TryGetValue(startId, out var s) || !Nodes.TryGetValue(endId, out var e) || s.Parent is null || s.Parent != e.Parent)
        {
            return true;
        }

        var siblings = s.Parent.Children;
        for (var i = siblings.IndexOf(s) + 1; i < siblings.Count && siblings[i] != e; i++)
        {
            var n = siblings[i];
            var leaving = IsSet(n, "inert") && n.Attributes.GetValueOrDefault("data-state") == "closed";
            if ((n.Kind == "element" && !leaving) || (n.Kind == "text" && !IsJsWhitespace(n.Text)))
            {
                return true;
            }
        }

        return false;
    }

    // JavaScript's String.prototype.trim() whitespace, which dom.mjs uses: char.IsWhiteSpace plus U+FEFF, minus U+0085.
    private static bool IsJsWhitespace(string text)
    {
        foreach (var c in text)
        {
            if (!IsJsWhitespace(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsJsWhitespace(char c) => c == '\uFEFF' || (c != '\u0085' && char.IsWhiteSpace(c));

    /// <summary>
    /// Like dom.mjs: the text of the node's descendants, without that of <c>aria-hidden="true"</c> elements (in any case), with each
    /// run of white space made one space and the ends trimmed. Counts as one read.
    /// </summary>
    public string GetText(int id)
    {
        Reads++;
        TextReads++;
        if (!Nodes.TryGetValue(id, out var node))
        {
            return "";
        }

        var sb = new StringBuilder();
        AppendText(node, sb);

        // JavaScript's /\s+/g and trim(): the same white space as IsJsWhitespace.
        var result = new StringBuilder(sb.Length);
        var space = false;
        foreach (var c in sb.ToString())
        {
            if (IsJsWhitespace(c))
            {
                space = true;
                continue;
            }

            if (space && result.Length > 0)
            {
                result.Append(' ');
            }

            space = false;
            result.Append(c);
        }

        return result.ToString();
    }

    // With an explicit stack, like dom.mjs's TreeWalker: a deeply nested tree can't overflow the stack.
    private static void AppendText(FakeNode node, StringBuilder sb)
    {
        var pending = new Stack<FakeNode>();
        for (var i = node.Children.Count - 1; i >= 0; i--)
        {
            pending.Push(node.Children[i]);
        }

        while (pending.Count > 0)
        {
            var child = pending.Pop();
            if (child.Kind == "text")
            {
                sb.Append(child.Text);
            }
            else if (child.Kind == "element"
                && !string.Equals(child.Attributes.GetValueOrDefault("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
            {
                for (var i = child.Children.Count - 1; i >= 0; i--)
                {
                    pending.Push(child.Children[i]);
                }
            }
        }
    }

    public Rect Viewport()
    {
        Reads++;
        return ViewportRect;
    }

    public FakeNode this[int id] => Nodes[id];

    public string Html => string.Concat(Document.Children.Select(c => c.ToHtml()));

    public void ApplyBatch(ReadOnlySpan<byte> batch)
    {
        // The span is only valid during the call (the renderer reuses its buffer), so copy it.
        var ops = batch.ToArray();
        BatchCount++;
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
                    ExpectFree(id);
                    Nodes[id] = new FakeNode { Id = id, Kind = "element", Tag = tag, Svg = op == Op.CreateSvgElement };
                    Log.Add((op.ToString(), $"{id} {tag}"));
                    break;
                }
                case Op.CreateText:
                {
                    var id = ReadInt(ops, ref pos);
                    var text = ReadString(ops, ref pos);
                    ExpectFree(id);
                    Nodes[id] = new FakeNode { Id = id, Kind = "text", Text = text };
                    Log.Add(("CreateText", $"{id} '{text}'"));
                    break;
                }
                case Op.CreateAnchor:
                {
                    var id = ReadInt(ops, ref pos);
                    ExpectFree(id);
                    Nodes[id] = new FakeNode { Id = id, Kind = "anchor" };
                    Log.Add(("CreateAnchor", $"{id}"));
                    break;
                }
                case Op.SetText:
                {
                    var id = ReadInt(ops, ref pos);
                    var text = ReadString(ops, ref pos);
                    Nodes[id].Text = text;
                    Log.Add(("SetText", $"{id} '{text}'"));
                    break;
                }
                case Op.SetTextInt:
                {
                    var id = ReadInt(ops, ref pos);
                    var text = ReadInt(ops, ref pos).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Nodes[id].Text = text;
                    Log.Add(("SetTextInt", $"{id} '{text}'"));
                    break;
                }
                case Op.SetAttribute:
                {
                    var id = ReadInt(ops, ref pos);
                    var name = ReadString(ops, ref pos);
                    var value = ReadString(ops, ref pos);
                    Nodes[id].Attributes[name] = value;
                    Log.Add(("SetAttribute", $"{id} {name}='{value}'"));
                    break;
                }
                case Op.RemoveAttribute:
                {
                    var id = ReadInt(ops, ref pos);
                    var name = ReadString(ops, ref pos);
                    Nodes[id].Attributes.Remove(name);
                    Log.Add(("RemoveAttribute", $"{id} {name}"));
                    break;
                }
                case Op.SetProperty:
                {
                    var id = ReadInt(ops, ref pos);
                    var name = ReadString(ops, ref pos);
                    var value = ReadString(ops, ref pos);
                    var changed = name == "value" && Nodes[id].FieldValue != value;
                    Nodes[id].Properties[name] = value;
                    if (changed)
                    {
                        Nodes[id].Select(value.Length, value.Length);
                    }

                    Log.Add(("SetProperty", $"{id} {name}='{value}'"));
                    break;
                }
                case Op.SetBoolProperty:
                {
                    var id = ReadInt(ops, ref pos);
                    var name = ReadString(ops, ref pos);
                    var value = ops[pos++] != 0;
                    Nodes[id].Properties[name] = value;
                    Log.Add(("SetBoolProperty", $"{id} {name}={value}"));
                    break;
                }
                case Op.SetSelectedValues:
                {
                    var id = ReadInt(ops, ref pos);
                    var count = ReadInt(ops, ref pos);
                    var values = new HashSet<string>();
                    for (var i = 0; i < count; i++)
                    {
                        values.Add(ReadString(ops, ref pos));
                    }

                    Nodes[id].SelectedValues = values;
                    Log.Add(("SetSelectedValues", $"{id} [{string.Join(", ", values)}]"));
                    break;
                }
                case Op.AppendChild:
                {
                    var parent = ReadInt(ops, ref pos);
                    var child = ReadInt(ops, ref pos);
                    var parentNode = Nodes[parent];
                    if (parentNode.Kind == "anchor")
                    {
                        // Insertion point: like dom.mjs, appending to a comment inserts before it.
                        Attach(parentNode.Parent ?? throw new InvalidOperationException($"Anchor {parent} has no parent"), Nodes[child], parentNode);
                    }
                    else
                    {
                        Attach(parentNode, Nodes[child], null);
                    }

                    Log.Add(("AppendChild", $"{parent} <- {child}"));
                    break;
                }
                case Op.InsertBefore:
                {
                    var reference = ReadInt(ops, ref pos);
                    var child = ReadInt(ops, ref pos);
                    var refNode = Nodes[reference];
                    Attach(refNode.Parent ?? throw new InvalidOperationException($"Reference {reference} has no parent"), Nodes[child], refNode);
                    Log.Add(("InsertBefore", $"{child} before {reference}"));
                    break;
                }
                case Op.Remove:
                case Op.RemoveAnimated:
                {
                    var id = ReadInt(ops, ref pos);
                    Detach(Nodes[id]);
                    Log.Add((op == Op.Remove ? "Remove" : "RemoveAnimated", $"{id}"));
                    break;
                }
                case Op.RemoveRange:
                {
                    var first = Nodes[ReadInt(ops, ref pos)];
                    var end = Nodes[ReadInt(ops, ref pos)];
                    var siblings = first.Parent!.Children;
                    var from = siblings.IndexOf(first);
                    var to = siblings.IndexOf(end);
                    if (from < 0 || to < from)
                    {
                        throw new InvalidOperationException($"RemoveRange {first.Id}..{end.Id}: end is not a following sibling");
                    }

                    foreach (var node in siblings.GetRange(from, to - from))
                    {
                        node.Parent = null;
                    }

                    siblings.RemoveRange(from, to - from);
                    Log.Add(("RemoveRange", $"{first.Id}..{end.Id}"));
                    break;
                }
                case Op.Release:
                {
                    var id = ReadInt(ops, ref pos);
                    ReleaseNode(id);
                    Log.Add(("Release", $"{id}"));
                    break;
                }
                case Op.ReleaseBlock:
                {
                    var first = ReadInt(ops, ref pos);
                    var count = ReadInt(ops, ref pos);
                    for (var id = first; id < first + count; id++)
                    {
                        ReleaseNode(id);
                    }

                    Log.Add(("ReleaseBlock", $"{first} {count}"));
                    break;
                }
                case Op.AddListener:
                {
                    var id = ReadInt(ops, ref pos);
                    var eventName = ReadString(ops, ref pos);
                    var handlerId = ReadInt(ops, ref pos);
                    var flags = ops[pos++];
                    ReadKeys(ops, ref pos, flags, handlerId);
                    Nodes[id].Listeners[handlerId] = (eventName, flags);
                    Log.Add(("AddListener", $"{id} {eventName} #{handlerId}"));
                    break;
                }
                case Op.RemoveListener:
                {
                    var id = ReadInt(ops, ref pos);
                    var handlerId = ReadInt(ops, ref pos);
                    Nodes[id].Listeners.Remove(handlerId);
                    ListenerKeys.Remove(handlerId);
                    Log.Add(("RemoveListener", $"{id} #{handlerId}"));
                    break;
                }
                case Op.Mount:
                {
                    var id = ReadInt(ops, ref pos);
                    var selector = ReadString(ops, ref pos);
                    Attach(Document, Nodes[id], null);
                    Log.Add(("Mount", $"{id} -> {selector}"));
                    break;
                }
                case Op.Focus:
                {
                    var id = ReadInt(ops, ref pos);
                    ActiveId = id;
                    Log.Add(("Focus", $"{id}"));
                    break;
                }
                case Op.FocusEdge:
                {
                    var id = ReadInt(ops, ref pos);
                    var edge = ops[pos++] == 0 ? "first" : "last";
                    var tabbable = Nodes[id].Descendants().Where(IsTabbable);
                    ActiveId = (edge == "first" ? tabbable.FirstOrDefault() : tabbable.LastOrDefault())?.Id ?? id;
                    Log.Add(("FocusEdge", $"{id} {edge}"));
                    break;
                }
                case Op.Call:
                {
                    var id = ReadInt(ops, ref pos);
                    var method = ReadString(ops, ref pos);
                    var count = ops[pos++];
                    var args = new string[count];
                    for (var i = 0; i < count; i++)
                    {
                        args[i] = ReadString(ops, ref pos);
                    }

                    ApplyCall(Nodes.GetValueOrDefault(id), method, args);
                    Log.Add(("Call", $"{id} {method}({string.Join(", ", args)})"));
                    break;
                }
                case Op.ScrollTo:
                {
                    var id = ReadInt(ops, ref pos);
                    var relative = ops[pos++] == 1;
                    var x = ReadDouble(ops, ref pos);
                    var y = ReadDouble(ops, ref pos);
                    if (id == 0)
                    {
                        WindowScrollLeft = relative ? WindowScrollLeft + x : x;
                        WindowScrollTop = relative ? WindowScrollTop + y : y;
                    }
                    else if (Nodes.TryGetValue(id, out var scrolled))
                    {
                        scrolled.ScrollLeft = relative ? scrolled.ScrollLeft + x : x;
                        scrolled.ScrollTop = relative ? scrolled.ScrollTop + y : y;
                    }

                    Log.Add((relative ? "ScrollBy" : "ScrollTo", $"{id} {x.ToString(CultureInfo.InvariantCulture)}, {y.ToString(CultureInfo.InvariantCulture)}"));
                    break;
                }
                case Op.AddGlobalListener:
                {
                    var target = (GlobalTarget)ops[pos++];
                    var eventName = ReadString(ops, ref pos);
                    var handlerId = ReadInt(ops, ref pos);
                    var flags = ops[pos++];
                    ReadKeys(ops, ref pos, flags, handlerId);
                    var within = ReadInt(ops, ref pos);
                    GlobalListeners[handlerId] = (target, eventName, flags, within);
                    Log.Add(("AddGlobalListener", $"{target} {eventName} #{handlerId}" + (within != 0 ? $" within {within}" : "")));
                    break;
                }
                case Op.RemoveGlobalListener:
                {
                    var handlerId = ReadInt(ops, ref pos);
                    GlobalListeners.Remove(handlerId);
                    ResizeObservers.Remove(handlerId);
                    ListenerKeys.Remove(handlerId);
                    Log.Add(("RemoveGlobalListener", $"#{handlerId}"));
                    break;
                }
                case Op.ObserveResize:
                {
                    var id = ReadInt(ops, ref pos);
                    var handlerId = ReadInt(ops, ref pos);
                    ResizeObservers[handlerId] = id;
                    Log.Add(("ObserveResize", $"{id} #{handlerId}"));
                    break;
                }
                case Op.Portal:
                {
                    var id = ReadInt(ops, ref pos);
                    var selector = ReadString(ops, ref pos);
                    Attach(Document, Nodes[id], null);
                    Portals[id] = selector;
                    Log.Add(("Portal", $"{id} -> {selector}"));
                    break;
                }
                case Op.DefineTemplate:
                case Op.DefineSvgTemplate:
                {
                    var id = ReadInt(ops, ref pos);
                    var html = ReadString(ops, ref pos);
                    templates[id] = FakeTemplate.Parse(html, svg: op == Op.DefineSvgTemplate);
                    Log.Add((op.ToString(), $"{id} {html}"));
                    break;
                }
                case Op.TemplateListener:
                {
                    var id = ReadInt(ops, ref pos);
                    var hole = ReadInt(ops, ref pos);
                    var eventName = ReadString(ops, ref pos);
                    var slot = ops[pos++];
                    var flags = ops[pos++];
                    if ((flags & (byte)ListenerFlags.PreventDefaultKeys) != 0)
                    {
                        TemplateListenerKeys[(id, slot)] = ReadString(ops, ref pos);
                    }

                    if (!Template.CanListen(eventName))
                    {
                        // As dom.mjs: a template listener is one of the events the host delegates.
                        throw new InvalidOperationException($"A template cannot listen for '{eventName}'.");
                    }

                    if (!templateListeners.TryGetValue(id, out var list))
                    {
                        templateListeners[id] = list = new();
                    }

                    list.Add((hole, eventName, slot, flags));
                    Log.Add(("TemplateListener", $"{id} hole {hole} {eventName} slot {slot}"));
                    break;
                }
                case Op.CloneTemplate:
                {
                    var id = ReadInt(ops, ref pos);
                    var first = ReadInt(ops, ref pos);
                    var holes = templates[id].Clone();
                    for (var i = 0; i < holes.Count; i++)
                    {
                        ExpectFree(first + i);
                        holes[i].Id = first + i;
                        Nodes[first + i] = holes[i];
                    }

                    if (templateListeners.TryGetValue(id, out var listeners))
                    {
                        foreach (var (hole, eventName, slot, flags) in listeners)
                        {
                            holes[hole].RowListeners.Add((eventName, slot, flags, first));
                        }
                    }

                    Log.Add(("CloneTemplate", $"{id} -> {first}"));
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unknown op {op} at {pos - 1}");
            }
        }
    }

    // As dom.mjs isTabbable, without layout: a focusable element that is not disabled, inert or tabindex="-1".
    private static bool IsTabbable(FakeNode n)
    {
        if (n.Kind != "element" || n.Id == 0 || IsSet(n, "disabled") || IsSet(n, "inert"))
        {
            return false;
        }

        if (n.Attributes.TryGetValue("tabindex", out var tabIndex))
        {
            return !tabIndex.StartsWith('-');
        }

        return n.Tag is "button" or "input" or "select" or "textarea" or "summary"
            || (n.Tag is "a" or "area") && n.Attributes.ContainsKey("href");
    }

    private static bool IsSet(FakeNode n, string name) =>
        n.Attributes.ContainsKey(name) || n.Properties.TryGetValue(name, out var v) && v is true;

    // The renderer reuses released node ids; a reused id must have been released first, as dom.mjs replaces the node
    // an id names.
    private void ExpectFree(int id)
    {
        if (Nodes.ContainsKey(id))
        {
            throw new InvalidOperationException($"Node id {id} is created while its node is still live.");
        }
    }

    /// <summary>
    /// Delivers an event to a node's template listener for <paramref name="eventName"/>, as dom.mjs does: to the
    /// node's row with the listener's slot.
    /// </summary>
    public void RowEvent(FakeNode node, string eventName, DomEvent? e = null)
    {
        var listener = node.RowListeners.First(l => l.Event == eventName);
        Renderer.DispatchRow(listener.First, listener.Slot, e ?? new DomEvent(eventName));
    }

    /// <summary>Finds the handler id of the first listener for <paramref name="eventName"/> on a node.</summary>
    public int HandlerFor(FakeNode node, string eventName) =>
        node.Listeners.First(l => l.Value.Event == eventName).Key;

    public FakeNode? Query(string tag, Func<FakeNode, bool>? predicate = null) =>
        Document.Descendants().FirstOrDefault(n => n.Kind == "element" && n.Tag == tag && (predicate is null || predicate(n)));

    public List<FakeNode> QueryAll(string tag, Func<FakeNode, bool>? predicate = null) =>
        Document.Descendants().Where(n => n.Kind == "element" && n.Tag == tag && (predicate is null || predicate(n))).ToList();

    private static void Attach(FakeNode parent, FakeNode child, FakeNode? before)
    {
        Detach(child);
        child.Parent = parent;
        if (before is null)
        {
            parent.Children.Add(child);
        }
        else
        {
            parent.Children.Insert(parent.Children.IndexOf(before), child);
        }
    }

    private static void Detach(FakeNode node)
    {
        node.Parent?.Children.Remove(node);
        node.Parent = null;
    }

    private static double ReadDouble(byte[] b, ref int pos)
    {
        var low = (uint)ReadInt(b, ref pos);
        var high = (uint)ReadInt(b, ref pos);
        return BitConverter.Int64BitsToDouble((long)(((ulong)high << 32) | low));
    }

    private static int ReadInt(byte[] b, ref int pos)
    {
        var v = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
        pos += 4;
        return v;
    }

    private static string ReadString(byte[] b, ref int pos)
    {
        var len = ReadInt(b, ref pos);
        var s = Encoding.UTF8.GetString(b, pos, len);
        pos += len;
        return s;
    }
}
