using System;
using System.Globalization;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>Anything that can appear in an element's content list.</summary>
public interface IContent
{
    void ApplyTo(Element parent);
}

/// <summary>Content that controls a region of the parent (conditional or list rendering) rather than being a single node.</summary>
public abstract class Fragment : IContent
{
    void IContent.ApplyTo(Element parent) => Apply(parent);

    protected abstract void Apply(Element parent);
}

/// <summary>A DOM node handle. Creating a node emits its creation op immediately.</summary>
public abstract class Node : IContent, IDisposable
{
    protected Node(int id)
    {
        Id = id;
        Scope.Current?.Register(this);
    }

    /// <summary>A handle whose host node is released by someone else (e.g. its <see cref="TemplateInstance"/>).</summary>
    private protected Node(int id, bool owned)
    {
        Id = id;
        released = owned;
    }

    // Released ids are reused, so a node releases its id at most once. Template-hole handles start out released:
    // their TemplateInstance releases the ids.
    private bool released;

    public int Id { get; }

    void IContent.ApplyTo(Element parent) => Renderer.AppendChild(parent.Id, Id);

    /// <summary>Detaches the node from the DOM. The handle stays valid until the owning scope disposes it.</summary>
    public void Remove() => Renderer.Remove(Id);

    /// <summary>Releases the host-side handle. Called by the owning <see cref="Scope"/>; later calls do nothing.</summary>
    public virtual void Dispose()
    {
        if (released)
        {
            return;
        }

        released = true;
        Renderer.Release(Id);
    }
}

/// <summary>A text node whose content is either static or bound to a reactive expression.</summary>
public sealed class TextNode : Node
{
    public TextNode(string text)
        : base(Renderer.CreateText(text))
    {
    }

    public TextNode(Func<string?> text)
        : base(Renderer.CreateText(string.Empty))
    {
        _ = new TextBinding(Id, text);
    }
}

/// <summary>An invisible marker used by <see cref="Show"/> and <see cref="For{T, TKey}"/> to know where to insert.</summary>
public sealed class Anchor : Node
{
    public Anchor()
        : base(Renderer.CreateAnchor())
    {
    }
}

public sealed class Element : Node
{
    public Element(string tag, params Content[] content)
        : this(tag, svg: false, content)
    {
    }

    /// <summary>An element in the SVG namespace when <paramref name="svg"/> is true (see <see cref="Html.SvgEl"/>).</summary>
    internal Element(string tag, bool svg, Content[] content)
        : base(Renderer.CreateElement(tag, svg))
    {
        Tag = tag;
        for (var i = 0; i < content.Length; i++)
        {
            content[i].ApplyTo(this);
        }
    }

    /// <summary>A handle to a template hole; the <see cref="TemplateInstance"/> releases the host node.</summary>
    internal Element(int id, string tag)
        : base(id, owned: true)
    {
        Tag = tag;
    }

    public string Tag { get; }

    /// <summary>Moves keyboard focus to this element (typically from <c>OnMount</c>).</summary>
    public void Focus() => Renderer.Focus(Id);

    /// <summary>
    /// Moves keyboard focus to the first tabbable descendant of this element, or to the element itself when it has
    /// none. Disabled, hidden, inert, invisible and <c>tabindex="-1"</c> elements are skipped. Use it from
    /// <c>OnMount</c> to focus a newly opened panel, or with sentinels to keep focus inside it.
    /// </summary>
    public void FocusFirst() => Renderer.FocusEdge(Id, last: false);

    /// <summary>Like <see cref="FocusFirst"/>, for the last tabbable descendant.</summary>
    public void FocusLast() => Renderer.FocusEdge(Id, last: true);

    /// <summary>
    /// Calls a DOM method on this element with string arguments, in order with the other DOM updates:
    /// <c>Call("requestFullscreen")</c>. Prefer the typed helpers (<see cref="ShowModal"/>, <see cref="ShowPopover"/>…).
    /// <paramref name="method"/> must come from your code, never from user input (see docs/security.md).
    /// </summary>
    public void Call(string method, params string[] args) => Renderer.Call(Id, method, args);

    /// <summary><c>dialog.showModal()</c>: opens a <c>&lt;dialog&gt;</c> in the top layer, making the rest of the page inert.</summary>
    public void ShowModal() => Renderer.Call(Id, "showModal", Array.Empty<string>());

    /// <summary><c>dialog.show()</c>: opens a <c>&lt;dialog&gt;</c> without making it modal.</summary>
    public void Show() => Renderer.Call(Id, "show", Array.Empty<string>());

    /// <summary><c>dialog.close(returnValue)</c>.</summary>
    public void Close(string? returnValue = null) =>
        Renderer.Call(Id, "close", returnValue is null ? Array.Empty<string>() : new[] { returnValue });

    /// <summary><c>showPopover()</c> for an element with a <c>popover</c> attribute.</summary>
    public void ShowPopover() => Renderer.Call(Id, "showPopover", Array.Empty<string>());

    /// <summary><c>hidePopover()</c>.</summary>
    public void HidePopover() => Renderer.Call(Id, "hidePopover", Array.Empty<string>());

    /// <summary><c>togglePopover()</c>.</summary>
    public void TogglePopover() => Renderer.Call(Id, "togglePopover", Array.Empty<string>());

    /// <summary>Removes keyboard focus from this element.</summary>
    public void Blur() => Renderer.Call(Id, "blur", Array.Empty<string>());

    /// <summary>Selects the text of an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c>.</summary>
    public void Select() => Renderer.Call(Id, "select", Array.Empty<string>());

    /// <summary>
    /// Selects the text of an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c> from <paramref name="start"/> up to
    /// <paramref name="end"/> (<c>setSelectionRange</c>); the same number twice puts the caret there. The numbers are
    /// indexes into the value, as in <see cref="SelectionRange"/>; ones past its end mean its end. It is applied in order
    /// with the other DOM updates, so after a signal that the field shows has been written, call it once the new value is
    /// there: <c>Scheduler.AfterFlush(() => input.SetSelectionRange(at, at))</c>. An input whose type has no selection
    /// (<c>number</c>, <c>email</c>…) is left as it is, with an error in the browser's console.
    /// </summary>
    public void SetSelectionRange(int start, int end)
    {
        RefuseNegative(start, end);
        Renderer.Call(Id, "setSelectionRange", new[] { Text(start), Text(end) });
    }

    /// <summary>
    /// <see cref="SetSelectionRange(int, int)"/> with a direction (<see cref="SelectionRange.IsBackward"/>), for example
    /// to put back what <see cref="GetSelectionRange"/> gave.
    /// </summary>
    public void SetSelectionRange(SelectionRange range)
    {
        RefuseNegative(range.Start, range.End);
        Renderer.Call(Id, "setSelectionRange", new[] { Text(range.Start), Text(range.End), range.IsBackward ? "backward" : "forward" });
    }

    // The browser would take a negative number for a huge one, so for the end of the text.
    private static void RefuseNegative(int start, int end)
    {
        if (start < 0 || end < 0)
        {
            throw new ArgumentOutOfRangeException(start < 0 ? nameof(start) : nameof(end));
        }
    }

    /// <summary>
    /// Sends the events of pointer <paramref name="pointerId"/> (<see cref="DomEvent.PointerId"/>) to this element until
    /// the pointer is released, wherever it moves (<c>setPointerCapture</c>): for a slider, a split pane or a drag
    /// handle. Call it in the <c>pointerdown</c> handler, before any <c>await</c>. The browser ends the capture itself on
    /// <c>pointerup</c> and <c>pointercancel</c>, and fires <c>lostpointercapture</c> however it ends, so end the drag
    /// there. When the element is removed meanwhile, that event goes to the document; when the element goes before the
    /// pointer's next event, which is when the capture takes effect, some browsers don't send it at all. So where the
    /// element can go during a drag, listen for <c>pointerup</c> and <c>pointercancel</c> on the document too. Does
    /// nothing for -1 (no pointer).
    /// </summary>
    public void SetPointerCapture(int pointerId) => CallWithPointer("setPointerCapture", pointerId);

    /// <summary>
    /// Ends the capture of <see cref="SetPointerCapture"/> before the pointer is released (<c>releasePointerCapture</c>),
    /// for example when Escape cancels a drag. Not needed on <c>pointerup</c>. Does nothing when this element doesn't
    /// hold the pointer, and for -1.
    /// </summary>
    public void ReleasePointerCapture(int pointerId) => CallWithPointer("releasePointerCapture", pointerId);

    /// <summary>
    /// Whether this element holds pointer <paramref name="pointerId"/> (<c>hasPointerCapture</c>): true from
    /// <see cref="SetPointerCapture"/> until the capture ends. For code that didn't start the drag itself, such as a
    /// handler shared by several handles. False for -1 (no pointer). Same rules as <see cref="GetRect"/>; throws
    /// <see cref="NotSupportedException"/> when the DOM host cannot read pointer captures.
    /// </summary>
    public bool HasPointerCapture(int pointerId) =>
        Renderer.PointerCaptureQueries().HasPointerCapture(Id, pointerId);

    private void CallWithPointer(string method, int pointerId)
    {
        // An event without a pointer gives -1 (a click from the keyboard): nothing to capture, and not a mistake that
        // belongs in the console.
        if (pointerId != DomEvent.NoPointer)
        {
            Renderer.Call(Id, method, new[] { Text(pointerId) });
        }
    }

    // A call's arguments are strings; the browser converts them to the numbers these methods take.
    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary><c>scrollIntoView({ block })</c>; <paramref name="block"/> is <c>start</c>, <c>center</c>, <c>end</c> or <c>nearest</c>.</summary>
    public void ScrollIntoView(string block = "nearest") => Renderer.Call(Id, "scrollIntoView", new[] { block });

    /// <summary>
    /// Scrolls this element's content to <paramref name="left"/>, <paramref name="top"/> (<c>scrollTo</c>), at once
    /// whatever its CSS <c>scroll-behavior</c>, in order with the other DOM updates. <paramref name="left"/> is the
    /// browser's <c>scrollLeft</c>: in a right-to-left element, 0 at the start (the right edge) and negative toward the end.
    /// Both axes are set, unlike the DOM's <c>scrollTo({ top })</c>: <c>ScrollTo(0, y)</c> also scrolls back to the left
    /// edge. To move one axis and keep the other, use <see cref="ScrollBy"/> with 0 for the one to keep.
    /// </summary>
    public void ScrollTo(double left, double top) => Renderer.ScrollTo(Id, relative: false, left, top);

    /// <summary>
    /// Scrolls this element's content by <paramref name="x"/>, <paramref name="y"/> from where it is (<c>scrollBy</c>), at
    /// once, in order with the other DOM updates. Relative, so it keeps a scroll the user made meanwhile: use it to keep
    /// content still when something above it changes size. A positive <paramref name="x"/> scrolls right in either
    /// direction, so in a right-to-left element it moves toward the start.
    /// </summary>
    public void ScrollBy(double x, double y) => Renderer.ScrollTo(Id, relative: true, x, y);

    /// <summary>
    /// <c>getBoundingClientRect()</c>. Flushes pending DOM updates first. Call from <c>OnMount</c> or an event handler,
    /// not while building or inside a <c>Computed</c>/<c>Effect</c>. Throws <see cref="NotSupportedException"/> when the
    /// DOM host cannot read (see <see cref="IDomQueries"/>).
    /// </summary>
    public Rect GetRect() => Renderer.Queries().GetRect(Id);

    /// <summary>
    /// The element's text as a person reads it: its <c>textContent</c> without the text of <c>aria-hidden="true"</c>
    /// elements in it (icons, check marks), with each run of white space made one space and the ends trimmed. Flushes
    /// pending DOM updates first, so it reads the text as rendered now. Same rules as <see cref="GetRect"/>; throws
    /// <see cref="NotSupportedException"/> when the DOM host cannot read text (see <see cref="IDomTextQueries"/>).
    /// </summary>
    public string GetText() => Renderer.TextQueries().GetText(Id);

    /// <summary>
    /// The selection of an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c>, or its caret
    /// (<c>selectionStart</c>/<c>selectionEnd</c>). Null for any other element, and for an input whose type has no
    /// selection (<c>number</c>, <c>email</c>, <c>date</c>…). To act only at the start of the field:
    /// <c>if (input.GetSelectionRange() is { Start: 0, End: 0 })</c>. In a <c>keydown</c> handler it is the selection
    /// before the key does anything. Same rules as <see cref="GetRect"/>; throws <see cref="NotSupportedException"/> when
    /// the DOM host cannot read selections.
    /// </summary>
    public SelectionRange? GetSelectionRange() => Renderer.SelectionQueries().GetSelectionRange(Id);

    /// <summary>
    /// The part of the page's text selection inside this element, or its caret in a <c>contenteditable</c>, as indexes
    /// into the element's <c>textContent</c>. Null when none of the selection is inside. A text field keeps its own
    /// selection (<see cref="GetSelectionRange"/>). The <c>selectionchange</c> event of the document
    /// (<see cref="Html.OnDocument(string, Action{DomEvent}, Dom.ListenerFlags, Element?)"/>) tells when it changes. Same
    /// rules as <see cref="GetRect"/>; throws <see cref="NotSupportedException"/> when the DOM host has no text selection.
    /// </summary>
    public SelectionRange? GetTextSelection() => Renderer.TextSelectionQueries().GetTextSelection(Id);

    /// <summary>
    /// Selects this element's text from <paramref name="start"/> up to <paramref name="end"/>, indexes as in
    /// <see cref="GetTextSelection"/>; the same number twice puts the caret of a <c>contenteditable</c> there. Numbers past
    /// the end of the text mean its end. The pending DOM updates are applied first; after writing a signal that the
    /// element shows, call it from <c>Scheduler.AfterFlush</c>. Same rules as <see cref="GetTextSelection"/>.
    /// </summary>
    public void SetTextSelection(int start, int end) => SetTextSelection(new SelectionRange(start, end));

    /// <summary><see cref="SetTextSelection(int, int)"/> with a direction (<see cref="SelectionRange.IsBackward"/>).</summary>
    public void SetTextSelection(SelectionRange range)
    {
        RefuseNegative(range.Start, range.End);
        Renderer.TextSelectionQueries().SetTextSelection(Id, range);
    }

    /// <summary>True when <paramref name="other"/> is this element or inside it. Same rules as <see cref="GetRect"/>.</summary>
    public bool Contains(Element other) => Renderer.Queries().Contains(Id, other.Id);

    /// <summary>True when this element has keyboard focus. Same rules as <see cref="GetRect"/>.</summary>
    public bool HasFocus() => Renderer.Queries().ActiveElementId() == Id;

    public Element Add(params Content[] content)
    {
        for (var i = 0; i < content.Length; i++)
        {
            content[i].ApplyTo(this);
        }

        return this;
    }
}

/// <summary>
/// Union of the things an element can contain: static text, nodes, attributes, listeners and components.
/// Strings convert implicitly so markup-like code stays terse.
/// </summary>
public readonly struct Content
{
    private readonly string? text;
    private readonly IContent? content;

    private Content(string text)
    {
        this.text = text;
        content = null;
    }

    private Content(IContent content)
    {
        text = null;
        this.content = content;
    }

    public static implicit operator Content(string text) => new(text);
    public static implicit operator Content(Node node) => new(node);
    public static implicit operator Content(Attr attr) => new(attr);
    public static implicit operator Content(Listener listener) => new(listener);
    public static implicit operator Content(Component component) => new(component);
    public static implicit operator Content(Fragment? fragment) => new(fragment!);

    public static Content Of(IContent content) => new(content);

    internal IContent? Inner => content;

    internal void ApplyTo(Element parent)
    {
        if (text is not null)
        {
            Renderer.AppendChild(parent.Id, new TextNode(text).Id);
        }
        else
        {
            // Null content (e.g. an unset optional Slot) renders nothing.
            content?.ApplyTo(parent);
        }
    }
}
