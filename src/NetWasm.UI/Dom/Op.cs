namespace NetWasm.UI.Dom;

/// <summary>
/// Opcodes of the binary render protocol. Each op is: opcode (u8) followed by its operands.
/// Integers are little-endian i32; strings are u32 byte length followed by UTF-8 bytes; booleans are u8.
/// The JavaScript decoder in dom.mjs must stay in sync with this enum.
/// </summary>
public enum Op : byte
{
    CreateElement = 1,    // id, tag
    CreateText = 2,       // id, text
    CreateAnchor = 3,     // id  (comment node used as insertion marker)
    SetText = 4,          // id, text
    SetAttribute = 5,     // id, name, value
    RemoveAttribute = 6,  // id, name
    SetProperty = 7,      // id, name, value(string)
    SetBoolProperty = 8,  // id, name, value(bool)
    AppendChild = 9,      // parent, child      (a comment parent is an insertion point: child goes before it)
    InsertBefore = 10,    // reference, child   (child goes before reference, under reference.parentNode)
    Remove = 11,          // id                 (node.remove(), keeps handle)
    Release = 12,         // id                 (drop handle and its listeners)
    AddListener = 13,     // id, event, handlerId, flags, then keys (str) only when flags has PreventDefaultKeys
    RemoveListener = 14,  // id, handlerId
    Mount = 15,           // id, selector       (append to document.querySelector(selector))
    Focus = 16,           // id
    DefineTemplate = 17,  // templateId, html   (parsed once; see Template)
    CloneTemplate = 18,   // templateId, firstId (root gets firstId, holes firstId+1.. in document order)
    SetTextInt = 19,      // id, value(i32)     (text is the decimal number)
    RemoveRange = 20,     // firstId, endId     (detaches firstId and its next siblings up to, not including, endId)
    Call = 21,            // id, method, argCount(u8), args(string)…  (node[method](...args))
    AddGlobalListener = 22, // target(u8: 0 document, 1 window), event, handlerId, flags, [keys], withinId (0 = none)
    RemoveGlobalListener = 23, // handlerId     (also stops an ObserveResize)
    ObserveResize = 24,   // id, handlerId      (ResizeObserver; dispatches a "resize" event with the element's rect
                          // where a scroll position goes, see DomEvent.ObservedRect; an empty one from a host without it)
    Portal = 25,          // id, selector       (append to the target like Mount, but never replaces prerendered content)
    TemplateListener = 26, // templateId, hole, event, slot(u8), flags, [keys]  (an element of every clone listens without a
                           // listener op per clone: the event is dispatched to handler 0 with firstId, slot and
                           // the event payload; see Template.Listen). [keys]: a str only when flags has
                           // PreventDefaultKeys, as for AddListener and AddGlobalListener
    ReleaseBlock = 27,    // firstId, count     (Release for the ids firstId .. firstId + count - 1: the nodes of
                          // a template clone, or of several clones whose ids follow each other)
    RemoveAnimated = 28,  // id                 (sets data-state="closed", detaches once its animations finish)
    FocusEdge = 29,       // id, edge(u8: 0 first, 1 last)  (focus the first/last tabbable descendant; the element
                          // itself when it has none)
    CreateSvgElement = 30, // id, tag           (an element in the SVG namespace)
    DefineSvgTemplate = 31, // templateId, html (DefineTemplate for SVG content: parsed as if inside an <svg> element)
    SetSelectedValues = 32, // id, count, value…  (a <select multiple>: the options with these values are selected,
                            // now and when options are added or change later in the batch)
    ScrollTo = 33,        // id (0: the window), relative(u8: 0 scrollTo, 1 scrollBy), x(f64), y(f64)  (instant, whatever the CSS
                          // scroll-behavior: a list that keeps the view still must not animate)
}

/// <summary>The target of <see cref="Op.AddGlobalListener"/>.</summary>
public enum GlobalTarget : byte
{
    Document = 0,
    Window = 1,
}

/// <summary>Flags for <see cref="Op.AddListener"/>.</summary>
[System.Flags]
public enum ListenerFlags : byte
{
    None = 0,
    PreventDefault = 1,
    StopPropagation = 2,
    /// <summary>Calls preventDefault only for an unmodified primary-button click (lets ctrl/middle-click open new tabs).</summary>
    PreventDefaultPlainClick = 4,
    /// <summary>Listens in the capture phase (<c>addEventListener</c>'s <c>capture</c> option). The listener is added on the element itself instead of being delegated.</summary>
    Capture = 8,
    /// <summary>A passive listener (<c>addEventListener</c>'s <c>passive</c> option), e.g. for touch or wheel. It cannot be combined with <see cref="PreventDefault"/>; the listener is added on the element itself instead of being delegated.</summary>
    Passive = 16,
    /// <summary>
    /// Calls preventDefault only when the event carries files: files dragged over or dropped on the element
    /// (<c>dragenter</c>, <c>dragover</c>, <c>drop</c>) or pasted (<c>paste</c>). A drop zone needs it to receive
    /// files, and text is still dragged and pasted as usual.
    /// </summary>
    PreventDefaultFiles = 32,
    /// <summary>
    /// Calls preventDefault only for the keys in the listener's key list (<c>KeyboardEvent.key</c> values separated by
    /// spaces, tabs or line breaks, e.g. <c>"ArrowUp ArrowDown Home End"</c>), so a keydown handler stops the page from scrolling on the
    /// keys it handles while Tab, typing and shortcuts keep working. The list is given with the flag:
    /// <c>On("keydown", handler, ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown")</c>.
    /// </summary>
    /// <remarks>
    /// A plain key such as <c>ArrowDown</c> matches when Ctrl, Alt and Meta are up, with or without Shift. A key with
    /// modifiers, such as <c>Alt+ArrowDown</c> or <c>Shift+Tab</c>, matches only with exactly those of Ctrl, Alt and
    /// Meta, and with Shift when it names Shift. A single character matches in either case (<c>KeyboardEvent.key</c>
    /// is <c>"k"</c> for Ctrl+K and <c>"K"</c> with Shift or Caps Lock), so <c>Ctrl+K</c> is Ctrl+K with or without
    /// Shift. <c>Space</c> stands for the space bar (<c>" "</c>). A key held down
    /// is prevented on every repeat; a key pressed while an input method is composing text is never prevented.
    /// </remarks>
    PreventDefaultKeys = 64,

    /// <summary>
    /// Sends the scroll position with each event (<see cref="DomEvent.Scroll"/>): of the element the listener is on, or
    /// of the page for a document or window listener. Listeners without it don't carry those fields. Combine it with
    /// <see cref="Passive"/> for <c>scroll</c>, so the browser never waits for the handler.
    /// </summary>
    ScrollPosition = 128,
}
