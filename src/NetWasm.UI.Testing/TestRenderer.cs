using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Testing;

/// <summary>
/// Preview. Renders a component into an in-memory DOM on .NET, with no browser, for fast unit tests:
/// <code>
/// using var r = TestRenderer.Render(new Counter());
/// r.Click(r.Find("button"));
/// Assert.Equal("1", r.Find("output").Text);
/// </code>
/// Every action runs as one update and returns after the DOM is up to date. Timers (<c>Html.After</c>,
/// <c>Html.SetInterval</c>) run on a fake clock that only moves in <see cref="AdvanceTime"/>. There is no CSS, layout,
/// real focus handling or animation (exit animations remove at once); use browser tests for those.
/// </summary>
/// <remarks>
/// The renderer is global, so one <see cref="TestRenderer"/> is live at a time: <see cref="Render"/> waits until the
/// previous one is disposed. Dispose it (<c>using var</c>) at the end of each test.
/// </remarks>
public sealed class TestRenderer : IDisposable
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(30);

    private readonly FakeDomHost dom = new();
    private readonly FakeClock clock = new();
    private bool disposed;

    /// <summary>The fake DOM, for tests of this repository that count its reads.</summary>
    internal FakeDomHost Dom => dom;

    private TestRenderer()
    {
    }

    /// <summary>Mounts <paramref name="root"/>, with optional app <paramref name="services"/>, and returns once it has rendered.</summary>
    public static TestRenderer Render(Component root, Services? services = null) => Mount(root, services, hydrate: false, null);

    /// <summary>
    /// <see cref="Render"/> for a user in <paramref name="timeZone"/>, so that <c>UserTime</c> gives
    /// their time from the first render on.
    /// </summary>
    public static TestRenderer RenderIn(TimeZoneInfo timeZone, Component root, Services? services = null)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return Mount(root, services, hydrate: false, null, timeZone);
    }

    /// <summary>
    /// Mounts <paramref name="root"/> as the browser does after a server render that wrote <paramref name="state"/>
    /// (<c>ServerRenderResult.State</c>): keyed resources and queries start from the values the server sent. Previous
    /// state is discarded, and the window to take values closes when the mount ends, as on a page.
    /// </summary>
    public static TestRenderer Hydrate(Component root, string? state, Services? services = null) => Mount(root, services, hydrate: true, state);

    private static TestRenderer Mount(Component root, Services? services, bool hydrate, string? state, TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!Gate.Wait(GateTimeout))
        {
            throw new InvalidOperationException(
                "Another TestRenderer is still live. Dispose each one (using var r = TestRenderer.Render(...)).");
        }

        var renderer = new TestRenderer();
        try
        {
            ResetGlobals();
            renderer.dom.TimeZone = timeZone ?? TimeZoneInfo.Utc;
            Timers.Schedule = renderer.clock.Schedule;
            Renderer.Initialize(renderer.dom);
            if (hydrate)
            {
                TransferState.Reset();
                TransferState.Load(state);
            }

            if (services is null)
            {
                App.Mount(root, "#app");
            }
            else
            {
                App.Mount(root, "#app", services);
            }
        }
        catch
        {
            renderer.Dispose();
            throw;
        }

        return renderer;
    }

    /// <summary>The rendered HTML. Insertion points (empty <c>@if</c>s, list ends) show as <c>&lt;!----&gt;</c>.</summary>
    public string Html => dom.Html;

    /// <summary>The focused element: set by <c>Html.Focus</c>, <c>Element.Focus</c>/<c>FocusFirst</c>/<c>FocusLast</c> and <see cref="Focus"/>.</summary>
    public TestElement? Focused => dom.Nodes.TryGetValue(dom.ActiveId, out var node) && node.Kind == "element" ? new TestElement(node, dom.Document) : null;

    /// <summary>What <c>Html.ViewportRect</c> returns. Defaults to 1024 × 768.</summary>
    public Rect Viewport
    {
        get => dom.ViewportRect;
        set => dom.ViewportRect = value;
    }

    /// <summary>The user's time zone, which <c>UserTime</c> converts to. Defaults to UTC. Setting it renders nothing again.</summary>
    public TimeZoneInfo TimeZone
    {
        get => dom.TimeZone;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            dom.TimeZone = value;
        }
    }

    /// <summary>The first element matching <paramref name="selector"/>; throws when there is none.</summary>
    /// <param name="selector">Tag, <c>#id</c>, <c>.class</c>, <c>[attr]</c>, <c>[attr=value]</c>, compounds of these and the descendant combinator (a space).</param>
    public TestElement Find(string selector) =>
        FindAll(selector).FirstOrDefault()
        ?? throw new InvalidOperationException($"No element matches '{selector}' in:\n{Html}");

    /// <summary>Every element matching <paramref name="selector"/>, in document order.</summary>
    public IReadOnlyList<TestElement> FindAll(string selector) => Selector.Parse(selector).FindAll(dom.Document, dom.Document);

    /// <summary>A primary-button click on <paramref name="element"/>.</summary>
    public void Click(TestElement element) => Dispatch(element, new DomEvent("click"));

    /// <summary>Sets the element's value and dispatches <c>input</c>, as typing does.</summary>
    public void Input(TestElement element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.Node.Properties["value"] = value;
        element.Node.Select(value.Length, value.Length);
        Dispatch(element, new DomEvent("input", value));
    }

    /// <summary>Sets the element's value and dispatches <c>change</c>, as committing a select or text field does.</summary>
    public void Change(TestElement element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.Node.Properties["value"] = value;
        Dispatch(element, new DomEvent("change", value));
    }

    /// <summary>Dispatches <c>keydown</c> for <paramref name="key"/> (a <c>KeyboardEvent.key</c> value such as <c>Enter</c> or <c>ArrowDown</c>).</summary>
    public void KeyDown(TestElement element, string key, EventModifiers modifiers = EventModifiers.None) =>
        Dispatch(element, new DomEvent("keydown", key: key, modifiers: modifiers));

    /// <summary>Moves focus to <paramref name="element"/> and dispatches <c>focusin</c> on it.</summary>
    public void Focus(TestElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        dom.ActiveId = element.Node.Id;
        Dispatch(element, new DomEvent("focusin"));
    }

    /// <summary>
    /// Dispatches <paramref name="e"/> at <paramref name="element"/>. It goes through capture listeners from the
    /// document down, then bubbles up to the element's ancestors and to document and window listeners, stopping
    /// where a listener has <c>:stopPropagation</c>. <c>TargetId</c> and, for listeners registered with
    /// <c>within</c>, <c>Inside</c> are filled in, and <c>TargetMatches</c> and <c>TargetAttribute</c> answer for
    /// <paramref name="element"/>, with the selectors <see cref="Find"/> takes, until the dispatch ends: after an
    /// <c>await</c> they give false and null, as in a browser.
    /// </summary>
    public void Dispatch(TestElement element, DomEvent e)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        var target = element.Node;
        if (!element.IsConnected)
        {
            throw new InvalidOperationException($"<{target.Tag}> is no longer in the document.");
        }

        SettlePointerCapture(e);
        using var given = new FakeTarget(dom, target);
        Scheduler.Batch(() =>
        {
            var path = new List<FakeDomHost.FakeNode>();
            for (var n = target; n is not null && n != dom.Document; n = n.Parent)
            {
                path.Add(n);
            }

            var targeted = e with { TargetId = target.Id, GivenTarget = given };
            for (var i = path.Count - 1; i >= 0; i--)
            {
                if (Deliver(path[i], targeted, capture: true))
                {
                    return;
                }
            }

            foreach (var node in path)
            {
                if (Deliver(node, targeted, capture: false))
                {
                    return;
                }
            }

            DeliverGlobal(GlobalTarget.Document, targeted, target);
            DeliverGlobal(GlobalTarget.Window, targeted, target);
        });

        // As a browser: releasing the pointer ends its capture, and lostpointercapture tells the element that had it, or
        // the document when a handler of this event removed that element.
        if (e.Type is "pointerup" or "pointercancel" && dom.PointerCaptures.Remove(e.PointerId, out var holder))
        {
            dom.EffectivePointerCaptures.Remove(e.PointerId);
            var captured = new TestElement(holder, dom.Document);
            if (captured.IsConnected)
            {
                Dispatch(captured, LostPointerCapture(e));
            }
            else
            {
                DispatchDocument(LostPointerCapture(e));
            }
        }
    }

    private static DomEvent LostPointerCapture(DomEvent e) =>
        new("lostpointercapture") { PointerId = e.PointerId, PointerType = e.PointerType };

    // What a browser does with a pointer's capture before each of its events: the capture takes effect, or, when its
    // element was removed, ends. The document hears of that end only if the capture had taken effect: Chromium
    // and Firefox do that. WebKit tells it in either case, so code that works without the event works there too.
    private void SettlePointerCapture(DomEvent e)
    {
        if (!dom.PointerCaptures.TryGetValue(e.PointerId, out var holder))
        {
            return;
        }

        if (new TestElement(holder, dom.Document).IsConnected)
        {
            dom.EffectivePointerCaptures.Add(e.PointerId);
            return;
        }

        dom.PointerCaptures.Remove(e.PointerId);
        if (dom.EffectivePointerCaptures.Remove(e.PointerId))
        {
            DispatchDocument(LostPointerCapture(e));
        }
    }

    /// <summary>
    /// The element that captured pointer <paramref name="pointerId"/> with <c>Element.SetPointerCapture</c>, or null. The
    /// test still picks the element of each event: <see cref="Dispatch"/> doesn't send a captured pointer's events there
    /// by itself, but its <c>pointerup</c> or <c>pointercancel</c> ends the capture and fires <c>lostpointercapture</c>.
    /// </summary>
    public TestElement? PointerCapture(int pointerId) =>
        dom.PointerCaptures.TryGetValue(pointerId, out var node) && new TestElement(node, dom.Document) is { IsConnected: true } element ? element : null;

    /// <summary>
    /// Selects a text field's value from <paramref name="start"/> up to <paramref name="end"/>, or puts the caret there
    /// when they are the same, as the user would. <see cref="Input"/> leaves the caret at the end, as typing does.
    /// <paramref name="backward"/>: from the end to the start.
    /// </summary>
    public void Select(TestElement element, int start, int end, bool backward = false)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(end);
        if (!element.Node.HasSelection)
        {
            throw new InvalidOperationException($"<{element.Tag}> has no selection: only a textarea and text-like inputs do.");
        }

        element.Node.Select(start, end, backward);
    }

    /// <summary>
    /// Selects the text of an element that isn't a text field, from <paramref name="start"/> up to <paramref name="end"/>,
    /// as the user would: indexes into all the text inside it. <paramref name="backward"/>: from the end to the start.
    /// Fires no event; for a component that listens for it, call
    /// <c>DispatchDocument(new DomEvent("selectionchange"))</c>.
    /// </summary>
    public void SelectText(TestElement element, int start, int end, bool backward = false)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(end);
        FakeTextSelection.Select(dom.Document, element.Node, new SelectionRange(start, end, backward));
    }

    /// <summary>
    /// Resets a <c>&lt;form&gt;</c> as a browser does: fires <c>reset</c> at it, puts its inputs, selects and textareas back
    /// to what their attributes say, and then calls the <c>Html.OnFormReset</c> handlers of its controls. It doesn't
    /// notice a handler that prevents the reset: dispatch <c>reset</c> yourself to test one.
    /// </summary>
    public void ResetForm(TestElement form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.Tag != "form")
        {
            throw new ArgumentException($"<{form.Tag}> is not a form.", nameof(form));
        }

        Dispatch(form, new DomEvent("reset"));
        dom.ResetControls(form.Node);

        // Each in an update of its own, as each comes in a task of its own; one may remove a control that is still to come.
        foreach (var (handlerId, control) in dom.FormResets.ToArray())
        {
            if (dom.FormResets.ContainsKey(handlerId) && dom.FormOf(control) == form.Node)
            {
                Renderer.Dispatch(handlerId, new DomEvent("reset"));
            }
        }
    }

    /// <summary>
    /// Puts another version of the app online: what <see cref="AppVersion.Watch"/> reports now, and
    /// <see cref="AppVersion.CheckAsync"/> finds from now on. With <paramref name="required"/> the running version is no
    /// longer online (<see cref="AppVersion.UpdateRequired"/>).
    /// </summary>
    public void DeployNewVersion(bool required = false)
    {
        ThrowIfDisposed();
        Scheduler.Batch(() => dom.Deploy(required));
    }

    /// <summary>How often <see cref="AppVersion.Reload"/> or <see cref="AppVersion.TryAutoReload"/> loaded the page again. The rendered app stays as it is.</summary>
    public int Reloads => dom.Reloads;

    /// <summary>Dispatches <paramref name="e"/> to the document's listeners (<c>Html.OnDocument</c>), as if it targeted the document itself.</summary>
    public void DispatchDocument(DomEvent e)
    {
        ThrowIfDisposed();
        Scheduler.Batch(() => DeliverGlobal(GlobalTarget.Document, e, null));
    }

    /// <summary>Dispatches <paramref name="e"/> to the window's listeners (<c>Html.OnWindow</c>), e.g. <c>resize</c> or <c>scroll</c>.</summary>
    public void DispatchWindow(DomEvent e)
    {
        ThrowIfDisposed();
        Scheduler.Batch(() => DeliverGlobal(GlobalTarget.Window, e, null));
    }

    /// <summary>The page's scroll position: where <c>Html.ScrollWindowTo</c>, <c>ScrollWindowBy</c> or <see cref="ScrollWindow"/> left it.</summary>
    public double WindowScrollTop => dom.WindowScrollTop;

    /// <summary>Like <see cref="WindowScrollTop"/>, horizontally.</summary>
    public double WindowScrollLeft => dom.WindowScrollLeft;

    /// <summary>
    /// Scrolls the page to <paramref name="left"/>, <paramref name="top"/> as the user would and fires <c>scroll</c> at
    /// the window's listeners. In one added with <see cref="ListenerFlags.ScrollPosition"/>, <see cref="DomEvent.Scroll"/>
    /// has the new position, the window's height <paramref name="clientHeight"/>, and the page's
    /// <paramref name="scrollHeight"/> (0 when not given: there is no layout to take it from); in any other it is null,
    /// as in a browser. <see cref="DomEvent.TargetScroll"/> reads the same position in every listener.
    /// </summary>
    public void ScrollWindow(double left, double top, double clientHeight, double scrollHeight = 0)
    {
        ThrowIfDisposed();
        dom.WindowScrollLeft = left;
        dom.WindowScrollTop = top;
        var at = new ScrollPosition(left, top, 0, scrollHeight, 0, clientHeight);
        // TargetScroll is given with the event: these events are not live, so it can't be read from the host.
        var e = new DomEvent("scroll") { Scroll = at, TargetScroll = at };
        Scheduler.Batch(() => DeliverGlobal(GlobalTarget.Window, e, null));
    }

    /// <summary>
    /// Moves the fake clock forward <paramref name="milliseconds"/>, running the <c>Html.After</c> and
    /// <c>Html.SetInterval</c> callbacks that fall due, in order. Timers never fire on their own in a
    /// <see cref="TestRenderer"/>, so tests with delays are fast and deterministic.
    /// </summary>
    public void AdvanceTime(int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        ThrowIfDisposed();
        clock.Advance(milliseconds);

        // A timer error with no ErrorBoundary/App.OnError is kept for the next update; surface it here instead.
        ErrorHandling.ThrowPending();
    }

    /// <summary>Sets what <c>GetRect</c> returns for <paramref name="element"/> and notifies its resize observers.</summary>
    public void SetRect(TestElement element, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        var id = element.Node.Id;
        dom.Rects[id] = rect;
        var observers = dom.ResizeObservers.Where(o => o.Value == id).Select(o => o.Key).ToArray();
        Scheduler.Batch(() =>
        {
            foreach (var handlerId in observers)
            {
                // As the browser host sends it: the rect comes with the event.
                Renderer.Dispatch(handlerId, new DomEvent("resize")
                {
                    Scroll = new ScrollPosition(top: rect.Y, left: rect.X, scrollHeight: 0, scrollWidth: 0, clientHeight: rect.Height, clientWidth: rect.Width),
                });
            }
        });
    }

    /// <summary>
    /// Scrolls <paramref name="element"/> to <paramref name="left"/>, <paramref name="top"/> as the user would and fires
    /// <c>scroll</c> as a browser does: an element's scroll doesn't bubble, but it is captured, so capture listeners
    /// run first, from the window and the document down through the element's ancestors, then the element's own
    /// listeners, stopping where a listener has <c>:stopPropagation</c>. In one added with <see cref="ListenerFlags.ScrollPosition"/>,
    /// <see cref="DomEvent.Scroll"/> has the new position, with the client size from <see cref="SetRect"/>, and the scroll
    /// height given (there is no layout to take it from: 0 when not given); in any other it is null, as in a browser.
    /// <see cref="DomEvent.TargetScroll"/> reads the same position in every listener. An element that is no longer in
    /// the document throws <see cref="InvalidOperationException"/>, as in <see cref="Dispatch"/>.
    /// </summary>
    public void Scroll(TestElement element, double left, double top, double scrollHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        var node = element.Node;
        // As Dispatch: a removed element can't scroll in a browser, so no listener may hear of it, the window's included.
        if (!element.IsConnected)
        {
            throw new InvalidOperationException($"<{node.Tag}> is no longer in the document.");
        }

        node.ScrollLeft = left;
        node.ScrollTop = top;
        // Not GetRect: the host counts the app's reads, and this one is the test's.
        dom.Rects.TryGetValue(node.Id, out var rect);
        var at = new ScrollPosition(left, top, 0, scrollHeight, rect.Width, rect.Height);
        using var given = new FakeTarget(dom, node);
        var e = new DomEvent("scroll") { TargetId = node.Id, Scroll = at, TargetScroll = at, GivenTarget = given };
        // The path is taken before any listener runs, as a browser fixes an event's path when it dispatches: a capture
        // listener that removes the element (or an ancestor) and flushes doesn't change who hears the rest. Connected,
        // checked above, so the parents lead to the document.
        var path = new List<FakeDomHost.FakeNode>();
        for (var n = node.Parent!; n != dom.Document; n = n.Parent!)
        {
            path.Add(n);
        }

        Scheduler.Batch(() =>
        {
            // A component that follows scrolling anywhere on the page (AnchoredPanel, with a capture listener on the
            // window) must see this scroll in its tests as it does in a browser.
            if (DeliverGlobalCapture(GlobalTarget.Window, e, node) || DeliverGlobalCapture(GlobalTarget.Document, e, node))
            {
                return;
            }

            for (var i = path.Count - 1; i >= 0; i--)
            {
                if (Deliver(path[i], e, capture: true))
                {
                    return;
                }
            }

            // At the element itself, its capture listeners and then the others, as the browser's target phase runs
            // them in the order they were added and capture ones come first here.
            if (!Deliver(node, e, capture: true))
            {
                Deliver(node, e, capture: false);
            }
        });
    }

    /// <summary>Unmounts the component and releases the renderer for the next test.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            if (Renderer.IsInitialized)
            {
                App.Unmount();
            }
        }
        finally
        {
            ResetGlobals();
            // Not when mounting: the component exists by then and may hold the signals.
            AppVersion.Reset();
            Gate.Release();
        }
    }

    private static void ResetGlobals()
    {
        Router.Reset();
        Renderer.Reset();
        Scheduler.Reset();
        ErrorHandling.Reset();
        Timers.Reset();
    }

    // Returns true when a listener on the node stops propagation.
    private bool Deliver(FakeDomHost.FakeNode node, DomEvent e, bool capture)
    {
        var stop = false;
        foreach (var (handlerId, (eventName, flags)) in node.Listeners.ToArray())
        {
            if (eventName == e.Type && ((flags & (byte)ListenerFlags.Capture) != 0) == capture)
            {
                Renderer.Dispatch(handlerId, ForListener(e, flags));
                stop |= (flags & (byte)ListenerFlags.StopPropagation) != 0;
            }
        }

        if (!capture)
        {
            foreach (var (eventName, slot, flags, first) in node.RowListeners.ToArray())
            {
                if (eventName == e.Type)
                {
                    Renderer.DispatchRow(first, slot, ForListener(e, flags));
                    stop |= (flags & (byte)ListenerFlags.StopPropagation) != 0;
                }
            }
        }

        return stop;
    }

    private void DeliverGlobal(GlobalTarget globalTarget, DomEvent e, FakeDomHost.FakeNode? target)
    {
        foreach (var (handlerId, (listenerTarget, eventName, flags, withinId)) in dom.GlobalListeners.ToArray())
        {
            if (listenerTarget == globalTarget && eventName == e.Type)
            {
                var inside = withinId != 0 && target is not null && IsWithin(target, withinId);
                Renderer.Dispatch(handlerId, ForListener(e, flags) with { Inside = inside });
            }
        }
    }

    // The capture listeners of the window or document for an event that doesn't bubble (an element's scroll); true when
    // one stops propagation.
    private bool DeliverGlobalCapture(GlobalTarget globalTarget, DomEvent e, FakeDomHost.FakeNode target)
    {
        var stop = false;
        foreach (var (handlerId, (listenerTarget, eventName, flags, withinId)) in dom.GlobalListeners.ToArray())
        {
            if (listenerTarget == globalTarget && eventName == e.Type && (flags & (byte)ListenerFlags.Capture) != 0)
            {
                var inside = withinId != 0 && IsWithin(target, withinId);
                Renderer.Dispatch(handlerId, ForListener(e, flags) with { Inside = inside });
                stop |= (flags & (byte)ListenerFlags.StopPropagation) != 0;
            }
        }

        return stop;
    }

    // The event as the browser sends it to a listener with these flags: the scroll position only to one that asks for it,
    // so a component that forgets the flag finds Scroll null in its tests too.
    private static DomEvent ForListener(DomEvent e, byte flags) =>
        (flags & (byte)ListenerFlags.ScrollPosition) != 0 || e.Scroll is null ? e : e with { Scroll = null };

    private bool IsWithin(FakeDomHost.FakeNode node, int ancestorId)
    {
        if (!dom.Nodes.TryGetValue(ancestorId, out var ancestor))
        {
            return false;
        }

        for (var n = node; n is not null; n = n.Parent)
        {
            if (ReferenceEquals(n, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
