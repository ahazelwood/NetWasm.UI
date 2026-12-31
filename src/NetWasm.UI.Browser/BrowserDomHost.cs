using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using NetWasm.UI.Dom;

namespace NetWasm.UI.Browser;

/// <summary>
/// <see cref="IDomHost"/> backed by the real browser DOM through <c>dom.mjs</c>.
/// Every flush is exactly one Wasm→JS call carrying the whole op batch as a view of Wasm memory (no copy).
/// Also answers the synchronous reads of <see cref="IDomQueries"/>.
/// </summary>
public sealed class BrowserDomHost : IDomHost, IDomQueries, IDomTextQueries, IDomContentQueries, IDomOrderQueries, ITransferStateSource, IBindingHost, IFileHost, IAnnouncerHost, IEventHost, IEventDataHost, IPointerHost, ITargetHost, ICapsLockHost, IKeyHost, IPointerCaptureHost, ISelectionHost, ITextSelectionHost, IScrollHost, IScrollToHost, IResizeHost, IKeepHost, IUserTimeHost, IFormResetHost, IVersionHost, IAssetHost
{
    // Live event support (events.mjs): calls on the event dom.mjs is dispatching. Only DomEvent's live members reach
    // these, and only an app that calls one of them reaches them, so the build bundles the module into such apps only.
    private const string EventsModule = "nwui.events";

    [JSImport("eventPreventDefault", EventsModule)]
    private static extern bool EventPreventDefaultJs();

    [JSImport("eventStrings", EventsModule)]
    private static extern string[] EventStringsJs(int kind);

    [JSImport("eventText", EventsModule)]
    private static extern string EventTextJs(int kind, int maxLength);

    bool IEventHost.PreventDefault() => EventPreventDefaultJs();

    string[] IEventHost.Strings(int kind) => EventStringsJs(kind);

    string IEventHost.Text(int kind, int maxLength) => EventTextJs(kind, maxLength);

    // The event's position, wheel, touch and key data (eventdata.mjs), apart from the module above so that an app that
    // only cancels events doesn't carry it (see IEventDataHost).
    private const string EventDataModule = "nwui.eventdata";

    [JSImport("eventNumbers", EventDataModule)]
    private static extern double[] EventNumbersJs(int kind);

    [JSImport("eventCode", EventDataModule)]
    private static extern string EventCodeJs();

    double[] IEventDataHost.Numbers(int kind) => EventNumbersJs(kind);

    string IEventDataHost.Code() => EventCodeJs();

    // The pointer of the live event (pointer.mjs). Only DomEvent.PointerId reaches this call, so the build bundles the
    // module into apps that follow a pointer only (see IPointerHost).
    private const string PointerModule = "nwui.pointer";

    [JSImport("eventPointerId", PointerModule)]
    private static extern int EventPointerIdJs();

    int IPointerHost.PointerId() => EventPointerIdJs();

    // What the live event hit (target.mjs). Only DomEvent.TargetMatches and TargetAttribute reach these calls, so the
    // build bundles the module into apps that ask only (see ITargetHost).
    private const string TargetModule = "nwui.target";

    [JSImport("targetMatches", TargetModule)]
    private static extern bool TargetMatchesJs(string selector);

    [JSImport("targetMatchesWithin", TargetModule)]
    private static extern bool TargetMatchesWithinJs(string selector, JSObject within);

    [JSImport("targetAttribute", TargetModule)]
    private static extern string? TargetAttributeJs(string name, string? selector);

    bool ITargetHost.TargetMatches(string selector, int withinId)
    {
        if (withinId == 0)
        {
            return TargetMatchesJs(selector);
        }

        // `using`, unlike the reads below: an invalid selector throws.
        using var within = NodeById(withinId);
        return within is not null && TargetMatchesWithinJs(selector, within);
    }

    string? ITargetHost.TargetAttribute(string name, string? selector) => TargetAttributeJs(name, selector);

    // Whether Caps Lock is on (capslock.mjs). Only DomEvent.CapsLock reaches this call, so the build bundles the module
    // into apps that read it only (see ICapsLockHost).
    private const string CapsLockModule = "nwui.capslock";

    [JSImport("eventCapsLock", CapsLockModule)]
    private static extern bool EventCapsLockJs();

    bool ICapsLockHost.CapsLock() => EventCapsLockJs();

    // Whether an input method composes text (keys.mjs). Only a template's :keys list reaches this call, so the build
    // bundles the module into apps that have one only (see IKeyHost).
    private const string KeysModule = "nwui.keys";

    [JSImport("eventComposes", KeysModule)]
    private static extern bool EventComposesJs();

    bool IKeyHost.Composes() => EventComposesJs();

    // Whether an element holds a pointer (capture.mjs). Only Element.HasPointerCapture reaches this call, so the build
    // bundles the module into apps that ask only (see IPointerCaptureHost).
    private const string CaptureModule = "nwui.capture";

    [JSImport("hasPointerCapture", CaptureModule)]
    private static extern bool HasPointerCaptureJs(JSObject element, int pointerId);

    bool IPointerCaptureHost.HasPointerCapture(int id, int pointerId)
    {
        var element = NodeById(id);
        if (element is null)
        {
            return false;
        }

        var has = HasPointerCaptureJs(element, pointerId);

        // The runtime keeps the element until this. Not `using`: its exception region is a large part of this method's
        // code, and only a read that throws, which this one doesn't, would need it.
        element.Dispose();
        return has;
    }

    // The selection of a text field (selection.mjs). Only Element.GetSelectionRange reaches this call, so the build
    // bundles the module into apps that read a selection only (see ISelectionHost).
    private const string SelectionModule = "nwui.selection";

    [JSImport("readSelection", SelectionModule)]
    private static extern long ReadSelectionJs(JSObject element);

    SelectionRange? ISelectionHost.GetSelectionRange(int id)
    {
        // Through the element's handle, so dom.mjs, which every app carries, needs no read of its own for this.
        var element = NodeById(id);
        if (element is null)
        {
            return null;
        }

        var range = ReadSelectionJs(element);

        // As in HasPointerCapture: the runtime keeps the element until this, and `using` costs more code.
        element.Dispose();
        return Unpack(range);
    }

    // The format is described in selection.mjs.
    private static SelectionRange? Unpack(long range) =>
        range < 0 ? null : new SelectionRange((int)(range >> 32), (int)((uint)range >> 1), (range & 1) != 0);

    // The page's text selection (textselection.mjs). Only Element.GetTextSelection and SetTextSelection, and
    // Html.SelectedText reach these calls, so the build bundles the module into apps that use one only (see
    // ITextSelectionHost).
    private const string TextSelectionModule = "nwui.textselection";

    [JSImport("readTextSelection", TextSelectionModule)]
    private static extern long ReadTextSelectionJs(JSObject element);

    [JSImport("selectText", TextSelectionModule)]
    private static extern void SelectTextJs(JSObject element, int start, int end, bool backward);

    [JSImport("selectedText", TextSelectionModule)]
    private static extern string SelectedTextJs();

    SelectionRange? ITextSelectionHost.GetTextSelection(int id)
    {
        var element = NodeById(id);
        if (element is null)
        {
            return null;
        }

        var range = ReadTextSelectionJs(element);
        element.Dispose();
        return Unpack(range);
    }

    void ITextSelectionHost.SetTextSelection(int id, SelectionRange range)
    {
        var element = NodeById(id);
        if (element is not null)
        {
            SelectTextJs(element, range.Start, range.End, range.IsBackward);
            element.Dispose();
        }
    }

    string ITextSelectionHost.SelectedText() => SelectedTextJs();

    // The user's time zone (time.mjs). Only UserTime reaches this call, so the build bundles the module into apps that use
    // it only (see IUserTimeHost).
    private const string TimeModule = "nwui.time";

    [JSImport("offsetMinutes", TimeModule)]
    private static extern int OffsetMinutesJs(double unixMilliseconds);

    int IUserTimeHost.UserOffsetMinutes(double unixMilliseconds) => OffsetMinutesJs(unixMilliseconds);

    // Which version of the app is online (version.mjs). Only AppVersion reaches these calls, so the build bundles the module
    // into apps that use it only (see IVersionHost).
    private const string VersionModule = "nwui.version";

    [JSImport("currentVersion", VersionModule)]
    private static extern string CurrentVersionJs();

    [JSImport("versionName", VersionModule)]
    private static extern string VersionNameJs();

    [JSImport("checkVersion", VersionModule)]
    private static extern Task<bool> CheckVersionJs();

    [JSImport("askVersion", VersionModule)]
    private static extern void AskVersionJs();

    [JSImport("watchVersion", VersionModule)]
    private static extern JSSubscription WatchVersionJs(int milliseconds, Action<int> report);

    [JSImport("reloadPage", VersionModule)]
    private static extern void ReloadPageJs();

    [JSImport("reloadPageOnce", VersionModule)]
    private static extern bool ReloadPageOnceJs();

    string IVersionHost.CurrentVersion() => CurrentVersionJs();

    string IVersionHost.VersionName() => VersionNameJs();

    Task<bool> IVersionHost.CheckVersionAsync() => CheckVersionJs();

    void IVersionHost.AskVersion() => AskVersionJs();

    Action IVersionHost.WatchVersion(int milliseconds, Action<int> report) => WatchVersionJs(milliseconds, report).Dispose;

    void IVersionHost.ReloadPage() => ReloadPageJs();

    bool IVersionHost.ReloadPageOnce() => ReloadPageOnceJs();

    // Where the app's files are (assets.mjs). Only Html.Asset and ~/ in templates reach these calls, so the build bundles the
    // module into apps that use one only (see IAssetHost).
    private const string AssetsModule = "nwui.assets";

    [JSImport("asset", AssetsModule)]
    private static extern string AssetJs(string path);

    [JSImport("assetSet", AssetsModule)]
    private static extern string AssetSetJs(string set);

    string IAssetHost.Asset(string path) => AssetJs(path);

    string IAssetHost.AssetSet(string set) => AssetSetJs(set);

    // Resets of a control's form (formreset.mjs). Only Html.OnFormReset reaches this call, so the build bundles the module
    // into apps that use it only (see IFormResetHost).
    private const string FormResetModule = "nwui.formreset";

    [JSImport("onFormReset", FormResetModule)]
    private static extern JSSubscription OnFormResetJs(JSObject element, int handlerId, Action<int> dispatch);

    IDisposable? IFormResetHost.OnFormReset(int controlId, int handlerId)
    {
        using var element = NodeById(controlId);
        return element is null ? null : OnFormResetJs(element, handlerId, static id => Renderer.Dispatch(id, Array.Empty<byte>()));
    }

    private const string Module = "nwui.dom";

    // Model binding support (binding.mjs). Only this call imports from it, and only an app that binds reaches it, so
    // the build bundles the module into such apps only (see IBindingHost).
    private const string BindingModule = "nwui.binding";

    [JSImport("useBinding", BindingModule)]
    private static extern void UseBindingJs();

    // File support (files.mjs). Only these two calls import from it, and only an app that reads files reaches them, so
    // the build bundles the module into such apps only (see IFileHost).
    private const string FilesModule = "nwui.files";

    [JSImport("keepFile", FilesModule)]
    private static extern void KeepFileJs(int fileId);

    [JSImport("releaseFile", FilesModule)]
    private static extern void ReleaseFileJs(int fileId);

    // Focus and announcements after a navigation (announce.mjs). Only the router's RouterOptions.Focus and Announce
    // reach this call, so the build bundles the module into apps that turn them on only (see IAnnouncerHost).
    private const string AnnounceModule = "nwui.announce";

    [JSImport("announcePage", AnnounceModule)]
    private static extern void AnnouncePageJs(bool focus, string focusTarget, bool announce);

    // The scroll position with events (scroll.mjs). Only DomEvent.Scroll reaches this call, so the build bundles the
    // module into apps that read the scroll position only (see IScrollHost).
    private const string ScrollModule = "nwui.scroll";

    [JSImport("useScrollPosition", ScrollModule)]
    private static extern void UseScrollPositionJs();

    // Scrolling in code (scrollto.mjs). Only Element.ScrollTo and ScrollBy, Html.ScrollWindowTo and ScrollWindowBy reach
    // this call, so the build bundles the module into apps that scroll in code only (see IScrollToHost).
    private const string ScrollToModule = "nwui.scrollto";

    [JSImport("useScrollTo", ScrollToModule)]
    private static extern void UseScrollToJs();
    // The rect with resize observations (resize.mjs). Only Html.OnResize reaches this call, so the build bundles the
    // module into apps that observe sizes only (see IResizeHost).
    private const string ResizeModule = "nwui.resize";

    [JSImport("useResizeRects", ResizeModule)]
    private static extern void UseResizeRectsJs();

    // What the browser forgets about an element taken out of the document (keep.mjs). Only kept pages reach these calls,
    // so the build bundles the module into apps that keep some only (see IKeepHost).
    private const string KeepModule = "nwui.keep";

    [JSImport("keep", KeepModule)]
    private static extern void KeepJs(JSObject node, int step);

    void IKeepHost.Keep(int id, int step)
    {
        // Null for content that was built in this same update: it was never on screen.
        using var node = NodeById(id);
        if (node is not null)
        {
            KeepJs(node, step);
        }
    }

    [JSImport("applyBatch", Module)]
    private static extern void ApplyBatchJs(ReadOnlySpan<byte> ops);

    [JSImport("subscribe", Module)]
    private static extern JSSubscription SubscribeJs(Action<int, byte[]> dispatch);

    [JSImport("getRect", Module)]
    private static extern double[] GetRectJs(int id);

    [JSImport("activeElementId", Module)]
    private static extern int ActiveElementIdJs();

    [JSImport("contains", Module)]
    private static extern bool ContainsJs(int parentId, int childId);

    [JSImport("getText", Module)]
    private static extern string GetTextJs(int id);

    [JSImport("hasContent", Module)]
    private static extern byte[] HasContentJs(ReadOnlySpan<byte> anchors);

    [JSImport("comparePosition", Module)]
    private static extern int ComparePositionJs(int firstId, int secondId);

    [JSImport("viewport", Module)]
    private static extern double[] ViewportJs();

    [JSImport("nodeById", Module)]
    internal static extern JSObject? NodeById(int id);

    [JSImport("readState", Module)]
    internal static extern string ReadStateJs();

    string? ITransferStateSource.ReadState() => ReadStateJs();

    private JSSubscription? subscription;

    public Rect GetRect(int id) => Rect.FromArray(GetRectJs(id));

    public int ActiveElementId() => ActiveElementIdJs();

    public bool Contains(int parentId, int childId) => ContainsJs(parentId, childId);

    public Rect Viewport() => Rect.FromArray(ViewportJs());

    /// <summary>For each (start, end) pair, whether an element or non-whitespace text lies between the two sibling nodes (slot fallback content).</summary>
    public void HasContent(ReadOnlySpan<int> anchors, Span<bool> results)
    {
        // The ids go as a view of Wasm memory (little-endian int32s); one byte per pair comes back.
        var answers = HasContentJs(MemoryMarshal.AsBytes(anchors));
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = answers[i] != 0;
        }
    }

    // Explicit, so an app that never reads text (Element.GetText) keeps neither this nor its import.
    string IDomTextQueries.GetText(int id) => GetTextJs(id);

    /// <summary>Which of two nodes comes first in the document (keyboard navigation over items that moved).</summary>
    public int ComparePosition(int firstId, int secondId) => ComparePositionJs(firstId, secondId);

    public void ApplyBatch(ReadOnlySpan<byte> ops) => ApplyBatchJs(ops);

    void IBindingHost.UseBinding() => UseBindingJs();

    void IFileHost.KeepFile(int fileId) => KeepFileJs(fileId);

    void IFileHost.ReleaseFile(int fileId) => ReleaseFileJs(fileId);

    void IAnnouncerHost.AnnouncePage(bool focus, string focusTarget, bool announce) => AnnouncePageJs(focus, focusTarget, announce);

    void IScrollHost.UseScrollPosition() => UseScrollPositionJs();

    void IScrollToHost.UseScrollTo() => UseScrollToJs();
    void IResizeHost.UseResizeRects() => UseResizeRectsJs();

    /// <summary>Routes DOM events from JS into <see cref="Renderer.Dispatch(int, byte[])"/>.</summary>
    public void Connect()
    {
        subscription ??= SubscribeJs(Renderer.Dispatch);
    }
}
