using System;
using System.Collections.Generic;
using System.ComponentModel;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Dom;

/// <summary>
/// The renderer: allocates node ids, encodes ops into the current batch, owns the event handler
/// registry and pushes exactly one batch to the host per flush.
/// </summary>
public static class Renderer
{
#if NWUI_ISOLATED
    // Per server render (see RenderState); the fields below mirror the static fields of the other builds.
    internal sealed class State
    {
        internal IDomHost? Host;
        internal readonly BatchWriter Batch = new();
        internal readonly Dictionary<int, UI.Listener> Handlers = new();
        internal int NextNodeId = 1;
        internal readonly Stack<int> FreeNodeIds = new();
        internal readonly Dictionary<int, Stack<int>> FreeNodeBlocks = new();
        internal int NextHandlerId = 1;
        internal TemplateRow?[] Rows = Array.Empty<TemplateRow?>();
        internal int Generation;
        internal int FlushCount;
        internal bool BindingUsed;
        internal int NextDispatch;
        internal int ActiveDispatch;

        // The templates defined for this host, by template id (see Template.Defined).
        internal bool[] Defined = Array.Empty<bool>();
    }

    private static IDomHost? host
    {
        get => RenderState.Current.Renderer.Host;
        set => RenderState.Current.Renderer.Host = value;
    }

    private static BatchWriter batch => RenderState.Current.Renderer.Batch;

    private static Dictionary<int, UI.Listener> handlers => RenderState.Current.Renderer.Handlers;

    private static int nextNodeId
    {
        get => RenderState.Current.Renderer.NextNodeId;
        set => RenderState.Current.Renderer.NextNodeId = value;
    }

    private static Stack<int> freeNodeIds => RenderState.Current.Renderer.FreeNodeIds;

    private static Dictionary<int, Stack<int>> freeNodeBlocks => RenderState.Current.Renderer.FreeNodeBlocks;

    private static int nextHandlerId
    {
        get => RenderState.Current.Renderer.NextHandlerId;
        set => RenderState.Current.Renderer.NextHandlerId = value;
    }

    private static TemplateRow?[] rows
    {
        get => RenderState.Current.Renderer.Rows;
        set => RenderState.Current.Renderer.Rows = value;
    }

    private static int nextDispatch
    {
        get => RenderState.Current.Renderer.NextDispatch;
        set => RenderState.Current.Renderer.NextDispatch = value;
    }

    private static int activeDispatch
    {
        get => RenderState.Current.Renderer.ActiveDispatch;
        set => RenderState.Current.Renderer.ActiveDispatch = value;
    }

    private static bool bindingUsed
    {
        get => RenderState.Current.Renderer.BindingUsed;
        set => RenderState.Current.Renderer.BindingUsed = value;
    }

    /// <summary>Bumped by <see cref="Reset"/> so templates know they must be defined again for a new host.</summary>
    internal static int Generation
    {
        get => RenderState.Current.Renderer.Generation;
        private set => RenderState.Current.Renderer.Generation = value;
    }

    /// <summary>Number of batches pushed to the host. Useful for asserting the "one crossing per update" rule.</summary>
    internal static int FlushCount
    {
        get => RenderState.Current.Renderer.FlushCount;
        private set => RenderState.Current.Renderer.FlushCount = value;
    }

    /// <summary>
    /// Records that the template with <paramref name="templateId"/> is defined for this host; false if it already was.
    /// </summary>
    internal static bool Define(int templateId)
    {
        var state = RenderState.Current.Renderer;
        var defined = state.Defined;
        if (templateId < defined.Length && defined[templateId])
        {
            return false;
        }

        if (templateId >= defined.Length)
        {
            Array.Resize(ref state.Defined, Math.Max(templateId + 1, defined.Length * 2));
        }

        state.Defined[templateId] = true;
        return true;
    }
#else
    private static IDomHost? host;
    private static readonly BatchWriter batch = new();
    private static readonly Dictionary<int, UI.Listener> handlers = new();
    private static int nextNodeId = 1;
    // Released node ids are reused, so the host's node table stays dense in a long-running app: single nodes one id at
    // a time, template clones a block of their size (a list's rows reuse the blocks of rows it removed). An id is
    // reused only after its Release op, so the host never sees two live nodes with one id.
    private static readonly Stack<int> freeNodeIds = new();
    private static readonly Dictionary<int, Stack<int>> freeNodeBlocks = new();
    private static int nextHandlerId = 1;
    // Rows that take events through their template's listeners (Template.Listen), by their first node id. The host
    // dispatches such an event to RowEventHandler with the row's first node id and the listener's slot.
    private static TemplateRow?[] rows = Array.Empty<TemplateRow?>();
    // The last dispatch number given out, and the number of the dispatch whose handler is running (0: none).
    private static int nextDispatch;
    private static int activeDispatch;
#endif

    /// <summary>The handler id the host dispatches a template listener's event to. Listener ids start at 1.</summary>
    internal const int RowEventHandler = 0;

    public static bool IsInitialized => host is not null;

    internal static IDomHost? Host => host;

#if !NWUI_ISOLATED
    /// <summary>Bumped by <see cref="Reset"/> so templates know they must be defined again for a new host.</summary>
    internal static int Generation { get; private set; }

    /// <summary>Number of batches pushed to the host. Useful for asserting the "one crossing per update" rule.</summary>
    internal static int FlushCount { get; private set; }
#endif

    public static void Initialize(IDomHost domHost)
    {
        host = domHost;
        Scheduler.Flushed -= Flush;
        Scheduler.Flushed += Flush;
    }

    /// <summary>Resets all renderer state. Intended for tests.</summary>
    public static void Reset()
    {
        Scheduler.Flushed -= Flush;
        host = null;
        scrollToUsed = false; // the next host hasn't been told
        batch.Clear();
        handlers.Clear();
        nextNodeId = 1;
        freeNodeIds.Clear();
        freeNodeBlocks.Clear();
        nextHandlerId = 1;
        Array.Clear(rows, 0, rows.Length);
#if NWUI_ISOLATED
        var defined = RenderState.Current.Renderer.Defined;
        Array.Clear(defined, 0, defined.Length);
#endif
        FlushCount = 0;
        Generation++;
        App.ForgetMounted();
    }

    /// <summary>Sends the pending ops to the host, if any.</summary>
    public static void Flush()
    {
        if (host is null || batch.IsEmpty)
        {
            return;
        }

        FlushCount++;
        var ops = batch.Detach(out var count);
        try
        {
            host.ApplyBatch(new ReadOnlySpan<byte>(ops, 0, count));
        }
        finally
        {
            batch.Return(ops);
        }
    }

    internal static int AllocateNodeId() => freeNodeIds.TryPop(out var id) ? id : nextNodeId++;

    // ---- node creation ----

    internal static int CreateElement(string tag, bool svg = false)
    {
        var id = AllocateNodeId();
        batch.Op(svg ? Op.CreateSvgElement : Op.CreateElement);
        batch.Int(id);
        batch.String(tag);
        return id;
    }

    internal static int CreateText(string text)
    {
        var id = AllocateNodeId();
        batch.Op(Op.CreateText);
        batch.Int(id);
        batch.String(text);
        return id;
    }

    internal static int CreateAnchor()
    {
        var id = AllocateNodeId();
        batch.Op(Op.CreateAnchor);
        batch.Int(id);
        return id;
    }

    internal static void DefineTemplate(int templateId, string html, bool svg = false)
    {
        batch.Op(svg ? Op.DefineSvgTemplate : Op.DefineTemplate);
        batch.Int(templateId);
        batch.String(html);
    }

    /// <summary>
    /// Declares a listener of a defined template: the element at <paramref name="hole"/> of every clone listens
    /// for the event, with no op per clone (see <see cref="Template.Listen(int, string, ListenerFlags)"/>).
    /// </summary>
    internal static void TemplateListener(int templateId, int hole, string eventName, int slot, ListenerFlags flags, string? keys)
    {
        batch.Op(Op.TemplateListener);
        batch.Int(templateId);
        batch.Int(hole);
        batch.String(eventName);
        batch.Byte((byte)slot);
        batch.Byte((byte)flags);
        if ((flags & ListenerFlags.PreventDefaultKeys) != 0)
        {
            batch.String(keys!);
        }
    }

    internal static void TrackRow(int first, TemplateRow row)
    {
        if (first >= rows.Length)
        {
#if NWUI_ISOLATED
            var grown = rows;
            Array.Resize(ref grown, Math.Max(first + 1, grown.Length * 2));
            rows = grown;
#else
            Array.Resize(ref rows, Math.Max(first + 1, rows.Length * 2));
#endif
        }

        rows[first] = row;
    }

    internal static void ForgetRow(int first)
    {
        if (first < rows.Length)
        {
            rows[first] = null;
        }
    }

    /// <summary>Clones a defined template; returns the id of its root, holes get the following ids.</summary>
    internal static int CloneTemplate(int templateId, int nodeCount)
    {
        if (!freeNodeBlocks.TryGetValue(nodeCount, out var blocks) || !blocks.TryPop(out var first))
        {
            first = nextNodeId;
            nextNodeId += nodeCount;
        }

        batch.Op(Op.CloneTemplate);
        batch.Int(templateId);
        batch.Int(first);
        return first;
    }

    // ---- mutation ----

    internal static void SetText(int id, string? text)
    {
        batch.Op(Op.SetText);
        batch.Int(id);
        batch.String(text);
    }

    /// <summary>Detaches <paramref name="firstId"/> and its following siblings up to, not including, <paramref name="endId"/>.</summary>
    internal static void RemoveRange(int firstId, int endId)
    {
        batch.Op(Op.RemoveRange);
        batch.Int(firstId);
        batch.Int(endId);
    }

    /// <summary>Sets a text node to a number; the host formats it, so no string is built here.</summary>
    internal static void SetTextInt(int id, int value)
    {
        batch.Op(Op.SetTextInt);
        batch.Int(id);
        batch.Int(value);
    }

    internal static void SetAttribute(int id, string name, string value)
    {
        batch.Op(Op.SetAttribute);
        batch.Int(id);
        batch.String(name);
        batch.String(value);
    }

    internal static void RemoveAttribute(int id, string name)
    {
        batch.Op(Op.RemoveAttribute);
        batch.Int(id);
        batch.String(name);
    }

    internal static void SetProperty(int id, string name, string value)
    {
        batch.Op(Op.SetProperty);
        batch.Int(id);
        batch.String(name);
        batch.String(value);
    }

    internal static void SetBoolProperty(int id, string name, bool value)
    {
        batch.Op(Op.SetBoolProperty);
        batch.Int(id);
        batch.String(name);
        batch.Bool(value);
    }

#if !NWUI_ISOLATED
    private static bool bindingUsed;
#endif

    /// <summary>
    /// Tells the host, once, that the app binds (see <see cref="IBindingHost"/>). The binders and
    /// <see cref="DomEvent"/>'s input data call it, so that the browser host's model binding module is bundled into the
    /// apps that bind, and only those.
    /// </summary>
    internal static void UseBinding()
    {
        if (!bindingUsed)
        {
            bindingUsed = true;
            (host as IBindingHost)?.UseBinding();
        }
    }

    // Process-wide: set once the app first reads a scroll position. A browser process has one host to tell, and hosts
    // without IScrollHost (the server, the test host) have nothing to load.
    private static bool scrollPositionUsed;

    // Process-wide, as scrollPositionUsed: set before the app's first scroll op.
    private static bool scrollToUsed;
    // Process-wide, as scrollPositionUsed: set once the app first observes a size.
    private static bool resizeRectsUsed;

    /// <summary>
    /// Tells the host, once, that the app reads scroll positions (see <see cref="IScrollHost"/>), so that the browser
    /// host's module that sends them is bundled into the apps that read them, and only those.
    /// </summary>
    internal static void UseScrollPosition()
    {
        if (!scrollPositionUsed)
        {
            scrollPositionUsed = true;
            (host as IScrollHost)?.UseScrollPosition();
        }
    }

    /// <summary>
    /// Tells the host, once, that the app observes sizes (see <see cref="IResizeHost"/>), so that the browser host's
    /// module that sends the rect with each observation is bundled into the apps that observe them, and only those.
    /// </summary>
    internal static void UseResizeRects()
    {
        if (!resizeRectsUsed)
        {
            resizeRectsUsed = true;
            (host as IResizeHost)?.UseResizeRects();
        }
    }

    /// <summary>
    /// Moves focus and announces the page after a navigation (see <see cref="IAnnouncerHost"/>), after flushing the
    /// pending ops so the new page is in the document. Only the router's <see cref="Routing.PageAnnouncer"/> calls it,
    /// so only an app that turns those options on bundles the browser host's module.
    /// </summary>
    internal static void AnnouncePage(bool focus, string focusTarget, bool announce)
    {
        if (host is IAnnouncerHost announcer)
        {
            Flush();
            announcer.AnnouncePage(focus, focusTarget, announce);
        }
    }

    internal static void SetSelectedValues(int id, string[] values)
    {
        UseBinding();
        batch.Op(Op.SetSelectedValues);
        batch.Int(id);
        batch.Int(values.Length);
        foreach (var value in values)
        {
            batch.String(value);
        }
    }

    // ---- tree ----

    internal static void AppendChild(int parent, int child)
    {
        batch.Op(Op.AppendChild);
        batch.Int(parent);
        batch.Int(child);
    }

    internal static void InsertBefore(int reference, int child)
    {
        batch.Op(Op.InsertBefore);
        batch.Int(reference);
        batch.Int(child);
    }

    internal static void Remove(int id)
    {
        batch.Op(Op.Remove);
        batch.Int(id);
    }

    internal static void RemoveAnimated(int id)
    {
        batch.Op(Op.RemoveAnimated);
        batch.Int(id);
    }

    /// <summary>Lets the host drop one reference to a browser file an event reported (see <see cref="BrowserFile"/>).</summary>
    internal static void ReleaseFile(int fileId) => (host as IFileHost)?.ReleaseFile(fileId);

    /// <summary>
    /// Has the host keep a browser file an event reported, past the event (see <see cref="BrowserFile"/>). A call, not
    /// an op: it must reach the host while the event is handled, which holds the file until then.
    /// </summary>
    internal static void KeepFile(int fileId) => (host as IFileHost)?.KeepFile(fileId);

    internal static void Release(int id)
    {
        batch.Op(Op.Release);
        batch.Int(id);
        freeNodeIds.Push(id);
    }

    /// <summary>Releases the nodes of a template clone, whose ids <see cref="CloneTemplate"/> handed out as one block.</summary>
    internal static void ReleaseBlock(int first, int count)
    {
        batch.ReleaseBlock(first, count);
        if (!freeNodeBlocks.TryGetValue(count, out var blocks))
        {
            blocks = new Stack<int>();
            freeNodeBlocks.Add(count, blocks);
        }

        blocks.Push(first);
    }

    internal static void Mount(int id, string selector)
    {
        batch.Op(Op.Mount);
        batch.Int(id);
        batch.String(selector);
    }

    internal static void Focus(int id)
    {
        batch.Op(Op.Focus);
        batch.Int(id);
    }

    internal static void FocusEdge(int id, bool last)
    {
        batch.Op(Op.FocusEdge);
        batch.Int(id);
        batch.Byte(last ? (byte)1 : (byte)0);
    }

    internal static void Call(int id, string method, string[] args)
    {
        if (args.Length > 255)
        {
            throw new ArgumentException("At most 255 arguments.", nameof(args));
        }

        batch.Op(Op.Call);
        batch.Int(id);
        batch.String(method);
        batch.Byte((byte)args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            batch.String(args[i]);
        }
    }

    internal static void ScrollTo(int id, bool relative, double x, double y)
    {
        // The first scroll tells the host before its op is sent, so the browser host's module that applies it is
        // bundled into the apps that scroll in code only (see IScrollToHost).
        if (!scrollToUsed)
        {
            scrollToUsed = true;
            (host as IScrollToHost)?.UseScrollTo();
        }

        batch.Op(Op.ScrollTo);
        batch.Int(id);
        batch.Bool(relative);
        batch.Double(x);
        batch.Double(y);
    }

    internal static void MountPortal(int id, string selector)
    {
        batch.Op(Op.Portal);
        batch.Int(id);
        batch.String(selector);
    }

    // ---- reads ----

    /// <summary>
    /// The host's query interface, after flushing the pending ops so the DOM is up to date. Reads are not reactive,
    /// so they are refused while building or inside a computation (where the DOM may not exist yet).
    /// </summary>
    internal static IDomQueries Queries()
    {
        RefuseReadWhileBuilding();
        if (host is not IDomQueries queries)
        {
            throw new NotSupportedException(
                host is null ? "The renderer is not initialized." : "The DOM host does not support reads (it does not implement IDomQueries).");
        }

        Flush();
        return queries;
    }

    /// <summary>
    /// The host's text read (see <see cref="IDomTextQueries"/>), after flushing the pending ops. Same rules as
    /// <see cref="Queries"/>. Its own interface, so an app that never reads text keeps none of it.
    /// </summary>
    internal static IDomTextQueries TextQueries()
    {
        RefuseReadWhileBuilding();
        if (host is not IDomTextQueries queries)
        {
            throw new NotSupportedException(
                host is null ? "The renderer is not initialized." : "The DOM host does not support reading text (it does not implement IDomTextQueries).");
        }

        Flush();
        return queries;
    }

    /// <summary>
    /// The host's pointer capture read (see <see cref="IPointerCaptureHost"/>), after flushing the pending ops, so a
    /// capture asked for just before counts. Same rules as <see cref="Queries"/>. Its own interface, so an app that never
    /// asks keeps none of it.
    /// </summary>
    internal static IPointerCaptureHost PointerCaptureQueries()
    {
        RefuseReadWhileBuilding();
        if (host is not IPointerCaptureHost queries)
        {
            // One short text also for no host at all: this ships in every app that asks.
            throw new NotSupportedException("The DOM host cannot read pointer captures (IPointerCaptureHost).");
        }

        Flush();
        return queries;
    }

    /// <summary>
    /// The host's selection read (see <see cref="ISelectionHost"/>), after flushing the pending ops. Same rules as
    /// <see cref="Queries"/>. Its own interface, so an app that never reads a selection keeps none of it.
    /// </summary>
    internal static ISelectionHost SelectionQueries()
    {
        RefuseReadWhileBuilding();
        if (host is not ISelectionHost queries)
        {
            // One short text also for no host at all: this ships in every app that reads a selection.
            throw new NotSupportedException("The DOM host cannot read selections (ISelectionHost).");
        }

        Flush();
        return queries;
    }

    /// <summary>
    /// The host's text selection (see <see cref="ITextSelectionHost"/>), after flushing the pending ops. Same rules as
    /// <see cref="Queries"/>. Its own interface, so an app that never asks for it keeps none of it.
    /// </summary>
    internal static ITextSelectionHost TextSelectionQueries()
    {
        RefuseReadWhileBuilding();
        if (host is not ITextSelectionHost queries)
        {
            // One short text also for no host at all: this ships in every app that uses it.
            throw new NotSupportedException("The DOM host has no text selection (ITextSelectionHost).");
        }

        Flush();
        return queries;
    }

    /// <summary>
    /// The user's offset from UTC (see <see cref="IUserTimeHost"/>); 0 without a host that knows it. It reads nothing from
    /// the DOM, so it may be asked for while building, and flushes nothing.
    /// </summary>
    internal static int UserOffsetMinutes(double unixMilliseconds) =>
        host is IUserTimeHost time ? time.UserOffsetMinutes(unixMilliseconds) : 0;

    /// <summary>
    /// The host that knows the app's version (see <see cref="IVersionHost"/>); null without one. It touches nothing in the
    /// DOM, so it may be asked while building, and flushes nothing.
    /// </summary>
    internal static IVersionHost? VersionHost => host as IVersionHost;

    /// <summary>The host that knows where the app's files are (see <see cref="IAssetHost"/>).</summary>
    internal static IAssetHost AssetHost => AsAssetHost(host);

    // Before the app starts there is no host, and a guess would be wrong.
    internal static IAssetHost AsAssetHost(IDomHost? host) => host as IAssetHost
        ?? throw new InvalidOperationException("The app has not started, so where its files are is not known yet. Call Asset in a component's Build.");

    private static void RefuseReadWhileBuilding()
    {
        if (Tracker.Current is not null || Tracker.CurrentOwner is not null)
        {
            throw new InvalidOperationException(
                "DOM reads (GetRect, GetText, ActiveElementId, Contains, Viewport) are not allowed while building a component or inside a " +
                "Computed/Effect. Call them from OnMount or an event handler.");
        }
    }

    /// <summary>
    /// Whether anything renders between each pair of sibling anchors (see <see cref="IDomContentQueries"/>), after
    /// flushing the pending ops, in one host call. True for a host that can't tell, so callers fall back to showing
    /// what they have.
    /// </summary>
    internal static void HasContent(ReadOnlySpan<int> anchors, Span<bool> results)
    {
        if (host is not IDomContentQueries queries)
        {
            results.Fill(true);
            return;
        }

        Flush();
        queries.HasContent(anchors, results);
    }

    /// <summary>
    /// The indices of <paramref name="ids"/> in document order (see <see cref="IDomOrderQueries"/>), after flushing
    /// the pending ops. The order they are in for a host that can't tell.
    /// </summary>
    internal static void DocumentOrder(ReadOnlySpan<int> ids, Span<int> order)
    {
        // Checked before the host, as for the other DOM reads, so a call while building fails on every host, the
        // server's included, and not only in the browser.
        if (Tracker.Current is not null || Tracker.CurrentOwner is not null)
        {
            throw new InvalidOperationException(
                "DocumentOrder is not allowed while building a component or inside a Computed/Effect. Call it from an event handler.");
        }

        for (var i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        var count = order.Length;
        if (host is not IDomOrderQueries queries || count < 2)
        {
            return;
        }

        Flush();

        // Bottom-up merge sort: at most about n·log2(n) host calls, and n-1 when the items are in order already (the
        // usual case), because each merge first checks whether its two runs are in order. Stable, so nodes the host
        // can't compare (0) keep the order given. Here, not in JS, so only apps that sort carry the code.
        Span<int> scratch = count <= 64 ? stackalloc int[count] : new int[count];
        for (var width = 1; width < count; width *= 2)
        {
            for (var lo = 0; lo < count - width; lo += 2 * width)
            {
                var mid = lo + width;
                var hi = Math.Min(mid + width, count);
                if (queries.ComparePosition(ids[order[mid - 1]], ids[order[mid]]) <= 0)
                {
                    continue;
                }

                order[lo..hi].CopyTo(scratch);
                int a = 0, b = width, end = hi - lo, k = lo;
                while (a < width && b < end)
                {
                    order[k++] = queries.ComparePosition(ids[scratch[a]], ids[scratch[b]]) <= 0 ? scratch[a++] : scratch[b++];
                }

                while (a < width)
                {
                    order[k++] = scratch[a++];
                }

                while (b < end)
                {
                    order[k++] = scratch[b++];
                }
            }
        }
    }

    // ---- events ----

    internal static int AddListener(int id, string eventName, Action<DomEvent> handler, ListenerFlags flags)
    {
        var listener = new UI.Listener(eventName, handler, flags) { Owner = Tracker.CurrentOwner };
        return AddListener(id, listener, flags);
    }

    internal static int AddListener(int id, UI.Listener listener, ListenerFlags flags)
    {
        var handlerId = nextHandlerId++;
        handlers[handlerId] = listener;
        batch.Op(Op.AddListener);
        batch.Int(id);
        batch.String(listener.EventName);
        batch.Int(handlerId);
        batch.Byte((byte)flags);
        if ((flags & ListenerFlags.PreventDefaultKeys) != 0)
        {
            batch.String(listener.Keys!);
        }

        return handlerId;
    }

    internal static void RemoveListener(int id, int handlerId)
    {
        if (handlers.Remove(handlerId))
        {
            batch.Op(Op.RemoveListener);
            batch.Int(id);
            batch.Int(handlerId);
        }
    }

    /// <summary>Forgets a handler without emitting an op (the node is being released anyway).</summary>
    internal static void ForgetListener(int handlerId) => handlers.Remove(handlerId);

    internal static int AddGlobalListener(GlobalTarget target, UI.Listener listener, ListenerFlags flags, int withinId)
    {
        var handlerId = nextHandlerId++;
        handlers[handlerId] = listener;
        batch.Op(Op.AddGlobalListener);
        batch.Byte((byte)target);
        batch.String(listener.EventName);
        batch.Int(handlerId);
        batch.Byte((byte)flags);
        if ((flags & ListenerFlags.PreventDefaultKeys) != 0)
        {
            batch.String(listener.Keys!);
        }

        batch.Int(withinId);
        return handlerId;
    }

    internal static int ObserveResize(int id, UI.Listener listener)
    {
        var handlerId = nextHandlerId++;
        handlers[handlerId] = listener;
        batch.Op(Op.ObserveResize);
        batch.Int(id);
        batch.Int(handlerId);
        return handlerId;
    }

    /// <summary>Registers a listener that the host learns of apart from the batch (see <see cref="WatchFormReset"/>).</summary>
    internal static int AddHandler(UI.Listener listener)
    {
        var handlerId = nextHandlerId++;
        handlers[handlerId] = listener;
        return handlerId;
    }

    /// <summary>Asks the host to dispatch form resets to a handler (see <see cref="IFormResetHost"/>); null when it can't.</summary>
    internal static IDisposable? WatchFormReset(int controlId, int handlerId) => (host as IFormResetHost)?.OnFormReset(controlId, handlerId);

    /// <summary>Removes a document/window listener, a resize observation or a form reset handler.</summary>
    internal static void RemoveGlobalListener(int handlerId)
    {
        if (handlers.Remove(handlerId))
        {
            batch.Op(Op.RemoveGlobalListener);
            batch.Int(handlerId);
        }
    }

    /// <summary>
    /// Entry point for events coming from the host. Runs the handler inside a batch so all
    /// resulting DOM ops are pushed in a single <see cref="IDomHost.ApplyBatch"/> call.
    /// </summary>
    public static void Dispatch(int handlerId, byte[] payload)
    {
        // Number this dispatch, so DomEvent members that act on the live event (IEventHost) work only while
        // this handler runs synchronously, and not from a copy kept past it (an await, a field) that a later event's
        // dispatch could otherwise answer. Restored afterwards, since a handler can cause a nested dispatch (focus).
        var previous = activeDispatch;
        nextDispatch = nextDispatch == int.MaxValue ? 1 : nextDispatch + 1; // 0 means "none"; wraps after 2^31 events
        activeDispatch = nextDispatch;
        try
        {
            DispatchNumbered(handlerId, payload, activeDispatch);
        }
        finally
        {
            activeDispatch = previous;
        }
    }

    internal static int ActiveDispatch => activeDispatch;

    private static void DispatchNumbered(int handlerId, byte[] payload, int dispatchId)
    {
        if (handlerId == RowEventHandler)
        {
            // first node id (i32), slot (u8), then the event payload.
            if (payload.Length >= 5)
            {
                var first = payload[0] | (payload[1] << 8) | (payload[2] << 16) | (payload[3] << 24);
                if ((uint)first < (uint)rows.Length && rows[first] is { } row)
                {
                    row.Handle(payload[4], DomEvent.Decode(row.ListenerEvent(payload[4]), payload, 5, dispatchId));
                }
            }

            return;
        }

        if (!handlers.TryGetValue(handlerId, out var listener))
        {
            return;
        }

        Invoke(listener, DomEvent.Decode(listener.EventName, payload, 0, dispatchId));
    }

    /// <summary>
    /// Delivers an event that a host already decoded to a row's template listener (see <see cref="Template.Listen(int, string, ListenerFlags)"/>):
    /// <paramref name="firstId"/> is the row's first node id and <paramref name="slot"/> the listener's slot.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void DispatchRow(int firstId, int slot, DomEvent e)
    {
        if ((uint)firstId < (uint)rows.Length && rows[firstId] is { } row)
        {
            row.Handle(slot, e);
        }
    }

    /// <summary>Dispatches an already-decoded event (tests, fake hosts).</summary>
    public static void Dispatch(int handlerId, DomEvent e)
    {
        if (handlers.TryGetValue(handlerId, out var listener))
        {
            Invoke(listener, e);
        }
    }

    // Errors go to the nearest ErrorBoundary around the element (or App.OnError) inside the batch,
    // so the DOM ops queued before the throw still reach the host.
    private static void Invoke(UI.Listener listener, DomEvent e) => Scheduler.Batch(() =>
    {
        var previous = Tracker.HandlerOwner;
        Tracker.HandlerOwner = listener.Owner;
        try
        {
            listener.Invoke(e);
        }
        catch (Exception ex)
        {
            ErrorHandling.Report(ex, listener.Owner);
        }
        finally
        {
            Tracker.HandlerOwner = previous;
        }
    });
}
