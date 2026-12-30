using System;
using System.Collections.Generic;

namespace NetWasm.UI;

/// <summary>One touch point (<see cref="DomEvent.Touches"/>), in CSS pixels.</summary>
public readonly struct TouchPoint
{
    public TouchPoint(int identifier, double clientX, double clientY, double pageX, double pageY)
    {
        Identifier = identifier;
        ClientX = clientX;
        ClientY = clientY;
        PageX = pageX;
        PageY = pageY;
    }

    /// <summary><c>identifier</c>: stays the same for one finger from touchstart to touchend.</summary>
    public int Identifier { get; }

    public double ClientX { get; }
    public double ClientY { get; }
    public double PageX { get; }
    public double PageY { get; }
}

/// <summary>Modifier keys held while an event fired.</summary>
[Flags]
public enum EventModifiers : byte
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 4,
    Meta = 8,
}

/// <summary>
/// Event data delivered from the browser as one small binary record (see <c>payloadFor</c> in dom.mjs).
/// Irrelevant fields are zero/empty. Layout (little endian):
/// <c>u8 flags, i32 button, i32 clientX, i32 clientY, str key, str value</c>, optionally followed by
/// <c>i32 targetId, i32 relatedTargetId, str newState, str pointerType</c> (omitted when all four are empty and there
/// is no input data), optionally followed by <c>u8 inputFlags, u32 count, str values[count]</c> (omitted when
/// inputFlags is 0), optionally followed by <c>u32 fileCount, file[fileCount]</c> (only when inputFlags has hasFiles),
/// where flags = modifiers (bits 0–3) | checked (16) | repeat (32) | inside (64) | relatedInside (128),
/// inputFlags = composing (1) | hasValues (2) | hasFiles (4) | filesCut (8) | hasScroll (16), file = <c>i32 id, f64 size, f64 lastModified (ms since
/// 1970, UTC; NaN when unknown), str name, str type, str relativePath</c>, and str = u32 length + UTF-8 bytes. With hasScroll,
/// the payload ends with <c>f64 scrollTop, scrollLeft, scrollHeight, scrollWidth, clientHeight, clientWidth</c>.
/// </summary>
public readonly struct DomEvent
{
    private const byte CheckedFlag = 16;
    private const byte RepeatFlag = 32;
    private const byte InsideFlag = 64;
    private const byte RelatedInsideFlag = 128;
    private const byte ModifierMask = 15;
    private const byte ComposingFlag = 1;
    private const byte ValuesFlag = 2;
    private const byte FilesFlag = 4;
    private const byte FilesCutFlag = 8;
    private const byte ScrollFlag = 16;
    private const int ScrollLength = 6 * 8;

    public DomEvent(
        string type,
        string value = "",
        string key = "",
        bool isChecked = false,
        EventModifiers modifiers = EventModifiers.None,
        int button = 0,
        int clientX = 0,
        int clientY = 0,
        bool repeat = false)
    {
        Type = type;
        Value = value;
        Key = key;
        Checked = isChecked;
        Modifiers = modifiers;
        Button = button;
        ClientX = clientX;
        ClientY = clientY;
        Repeat = repeat;
    }

    /// <summary>DOM event type, e.g. <c>click</c>.</summary>
    public string Type { get; }

    /// <summary>The input value for input/change events.</summary>
    public string Value { get; }

    /// <summary>The key for keyboard events.</summary>
    public string Key { get; }

    /// <summary>The checkbox state for change events on checkboxes.</summary>
    public bool Checked { get; }

    public EventModifiers Modifiers { get; }

    /// <summary>Mouse button (0 = primary) for mouse/pointer events.</summary>
    public int Button { get; }

    public int ClientX { get; }
    public int ClientY { get; }

    /// <summary>True for auto-repeated keydown events.</summary>
    public bool Repeat { get; }

    /// <summary>
    /// The node id of <c>event.target</c> when it is an element the renderer created (an element built in code, or a
    /// template element that has a hole); otherwise 0. Compare with <see cref="IsTarget"/>.
    /// </summary>
    public int TargetId { get; init; }

    /// <summary>The node id of <c>event.relatedTarget</c> (focusout, pointerleave…), like <see cref="TargetId"/>.</summary>
    public int RelatedTargetId { get; init; }

    /// <summary>
    /// For a document/window listener registered with <c>within</c>: true when the event's target is that element or
    /// inside it. Use it for "click outside": <c>if (!e.Inside) Close();</c>
    /// </summary>
    public bool Inside { get; init; }

    /// <summary>
    /// True when <c>event.relatedTarget</c> is inside the element the listener is on (or the <c>within</c> element
    /// of a document/window listener). On <c>focusout</c>, false means focus left the element.
    /// </summary>
    public bool RelatedInside { get; init; }

    /// <summary><c>event.newState</c> of <c>toggle</c>/<c>beforetoggle</c> (popover, <c>&lt;details&gt;</c>, dialog): <c>open</c> or <c>closed</c>.</summary>
    public string NewState
    {
        get => newStateOrInput as string ?? (newStateOrInput as InputData)?.NewState ?? string.Empty;
        init => newStateOrInput = newStateOrInput is InputData d ? d.Copy(value, d.Files) : value;
    }

    // NewState, or the input data (IsComposing, Values, Files) when the event has any. A browser event has one or the other
    // (toggle events carry no input data), so the two share one reference and the struct every handler gets doesn't
    // grow: Renderer.Dispatch captures it in a closure, so a larger struct is a larger allocation for every event. An
    // event built in code with both keeps NewState in its InputData.
    private readonly object? newStateOrInput;

    // Decode sets the field directly, so an app that never sets NewState or the input data in code doesn't carry the
    // code that combines them.
    private object? State { init => newStateOrInput = value; }

    /// <summary>
    /// <c>event.pointerType</c> of <c>pointer*</c> events: <c>mouse</c>, <c>pen</c> or <c>touch</c>. Empty for other
    /// events. Use it to ignore touch, e.g. for a tooltip: <c>if (e.PointerType == "touch") return;</c>
    /// </summary>
    public string PointerType { get => pointerType ?? string.Empty; init => pointerType = value; }

    private readonly string? pointerType;

    /// <summary>
    /// True for an <c>input</c> event that is part of an IME composition (Japanese, Chinese, Korean input), while the
    /// user is still choosing characters. Text binders don't write the model until the composition ends.
    /// </summary>
    public bool IsComposing
    {
        get => Input is { } data && data.Read().Composing;
        init => Input = new InputData { Composing = value, Values = Input?.Read().Values, Files = Input?.Files, Given = Input?.Given, Scroll = Input?.Scroll };
    }

    /// <summary>
    /// The values of the selected options of a <c>&lt;select multiple&gt;</c>, in document order, for <c>input</c> and
    /// <c>change</c> events. Empty for other events and elements; <see cref="Value"/> holds the first one.
    /// </summary>
    public IReadOnlyList<string> Values
    {
        get => Input?.Read().Values ?? Array.Empty<string>();
        init => Input = new InputData { Composing = Input is { } data && data.Read().Composing, Values = value, Files = Input?.Files, Given = Input?.Given, Scroll = Input?.Scroll };
    }

    // IsComposing and Values: null for most events, as the browser sends them only for an IME composition and a
    // <select multiple>. A decoded event keeps the payload and reads it when IsComposing or Values is first read, so the
    // code that reads it is only in apps that read them (the binders, or a handler of the app's own). Setting it keeps
    // the NewState set before.
    private InputData? Input
    {
        get => newStateOrInput as InputData;
        init
        {
            var state = newStateOrInput is InputData d ? d.NewState : newStateOrInput as string;
            if (value is not null && state is { Length: > 0 })
            {
                value.NewState = state;
            }

            newStateOrInput = value ?? (object?)NewState;
        }
    }

    private sealed class InputData
    {
        // Set by Decode: the payload and where its input data starts. Null once read, or for an event built in code.
        public byte[]? Payload;
        public int At;
        public bool Composing;

        // Null when the event has none, which Encode keeps apart from an empty list.
        public IReadOnlyList<string>? Values;

        // The event's NewState, when it has one too (only an event built in code).
        public string? NewState;

        // The event's files, read on their own (see EventFiles), so an app that reads files doesn't decode the rest.
        public EventFiles? Files;

        // Live-member values an event built in code was given (see GivenData); null for a browser event.
        public GivenData? Given;

        // The scroll position, for a listener that asked for it (ListenerFlags.ScrollPosition): the payload, whose last
        // six doubles hold it (from Decode, read by DomEvent.Scroll), or a boxed ScrollPosition (an event built in code).
        // A reference instead of six doubles, so the input data of every other event stays small.
        public object? Scroll;

        // This input data with another NewState or other files, for an event copied with `with`. It copies the payload
        // rather than reading it: Decode reaches this through NewState, so reading here would bring binding.mjs into
        // every app.
        public InputData Copy(string? newState, EventFiles? files) =>
            new() { Payload = Payload, At = At, Composing = Composing, Values = Values, NewState = newState, Files = files, Given = Given, Scroll = Scroll };

        // u8 inputFlags, u32 count, str values[count]. Reads once; an event copied with its InputData reads the same.
        public InputData Read()
        {
            if (Payload is { } bytes)
            {
                // The browser host sends input data only with its binding module (binding.mjs), which this call brings
                // into the app.
                Dom.Renderer.UseBinding();
                var pos = At;
                var flags = bytes[pos++];
                var count = ReadInt(bytes, ref pos);
                Composing = (flags & ComposingFlag) != 0;
                if ((flags & ValuesFlag) != 0)
                {
                    var list = new string[count];
                    for (var i = 0; i < count; i++)
                    {
                        list[i] = ReadString(bytes, ref pos);
                    }

                    Values = list;
                }

                Payload = null;
            }

            return this;
        }
    }

    /// <summary>
    /// The files of the event: those picked in an <c>&lt;input type="file"&gt;</c> (<c>input</c> and <c>change</c>),
    /// dropped (<c>drop</c>) or pasted (<c>paste</c>). Empty for other events, and when no file came with it.
    /// </summary>
    /// <remarks>
    /// Read it in the handler, before any <c>await</c>: the browser holds an event's files while the event is handled,
    /// and keeps the ones read then for the scope of the handler (see <see cref="BrowserFile"/>). Files read later
    /// still have their details, but the browser has let them go.
    /// </remarks>
    public IReadOnlyList<BrowserFile> Files
    {
        get => EventFileData?.Read() ?? Array.Empty<BrowserFile>();
        init => EventFileData = new EventFiles(value) { Cut = EventFileData?.Cut ?? false };
    }

    // Decoded on first read, so an app that never reads files carries no file decoding. Kept in the input data, so
    // the struct doesn't grow.
    private EventFiles? EventFileData
    {
        get => Input?.Files;
        init => Input = Input is { } data ? data.Copy(data.NewState, value) : new InputData { Files = value };
    }

    /// <summary>
    /// True when the event can carry files and does: a file input's <c>input</c> or <c>change</c> (even with its
    /// selection cleared), a <c>drop</c> or <c>paste</c> with files, or a <c>dragenter</c>, <c>dragover</c> or
    /// <c>dragleave</c> of files (whose files can't be read before the drop, so <see cref="Files"/> is empty).
    /// </summary>
    public bool CarriesFiles => EventFileData is not null;

    /// <summary>
    /// True when a dropped folder held more files than the browser reads from one drop (10,000): <see cref="Files"/>
    /// has the first of them only, so a drop zone can tell the user.
    /// </summary>
    public bool FilesCut
    {
        get => EventFileData?.Cut ?? false;
        internal init => EventFileData = WithCut(EventFileData, value);
    }

    private static EventFiles WithCut(EventFiles? files, bool cut)
    {
        var copy = files?.Copy() ?? new EventFiles(null);
        copy.Cut = cut;
        return copy;
    }

    // The number of the dispatch that delivered this event (see Renderer.Dispatch); 0 for an event built in
    // code. The members below act on the live browser event only while that dispatch's handler runs.
    internal int DispatchId { get; init; }

    /// <summary>
    /// Set by <c>DevReload.Install</c>, which only Debug app builds call: there a live-event member used too
    /// late throws, so the mistake shows up while developing; Release builds keep the quiet empty answer, since a
    /// throw in a shipped handler would break the page for something the user can't fix.
    /// </summary>
    internal static bool ThrowWhenStale;

    // Whether an input method composes text (@onkeydown:keys). Unlike IsComposing, it needs no part of the event's payload,
    // and it knows the Enter that ends a composition in Safari.
    internal bool Composes => LiveDomHost(nameof(Composes)) is Dom.IKeyHost host && host.Composes();

    private Dom.IEventHost? LiveHost(string member) => LiveDomHost(member) as Dom.IEventHost;

    // The host of the live event, or null. Null without a throw when there was never a live event
    // (built in code, server render, tests); "too late" (a later dispatch, or none running) throws in Debug builds.
    private Dom.IDomHost? LiveDomHost(string member)
    {
        if (DispatchId == 0)
        {
            return null;
        }

        if (DispatchId != Dom.Renderer.ActiveDispatch)
        {
            if (ThrowWhenStale)
            {
                throw new InvalidOperationException(
                    $"DomEvent.{member} was used after its handler returned (after an await, or from a copy kept past the handler). " +
                    "It reads the live browser event, which exists only while the handler runs synchronously.");
            }

            return null;
        }

        return Dom.Renderer.Host;
    }

    /// <summary>
    /// Cancels the browser's default action for this event, from the handler itself. Works while the
    /// handler runs synchronously; returns false for an event the browser can't cancel (passive listener) and under a
    /// host without live events. Also false on a keyboard event while an input method composes text, so a shortcut
    /// handler can't stop the IME from committing. Used too late (after an <c>await</c>, from a copy kept past the handler) it returns
    /// false, and throws in Debug builds.
    /// </summary>
    public bool PreventDefault() => LiveHost(nameof(PreventDefault))?.PreventDefault() ?? false;

    /// <summary><c>dataTransfer.types</c>, read when asked, during the handler only (see <see cref="PreventDefault"/>).</summary>
    public IReadOnlyList<string> DataTransferTypes
    {
        get => StringsOf(nameof(DataTransferTypes), Dom.EventStrings.DataTransfer);
        init => Input = Give(Input, GivenStrings, Dom.EventStrings.DataTransfer, ToArray(value));
    }

    /// <summary><c>dataTransfer.getData("text/plain")</c>; the browser gives "" before the drop itself.</summary>
    public string DataTransferText
    {
        get => TextOf(nameof(DataTransferText), Dom.EventStrings.DataTransfer, -1);
        init => Input = Give(Input, GivenTexts, Dom.EventStrings.DataTransfer, value ?? string.Empty);
    }

    /// <summary>
    /// At most <paramref name="maxLength"/> UTF-16 code units of <see cref="DataTransferText"/>, cut in the
    /// browser before the text crosses, so a huge drop costs a handler that needs only the start nothing more.
    /// </summary>
    public string ReadDataTransferText(int maxLength) =>
        TextOf(nameof(ReadDataTransferText), Dom.EventStrings.DataTransfer, CheckMax(maxLength));

    /// <summary><c>clipboardData.types</c> (paste, copy, cut).</summary>
    public IReadOnlyList<string> ClipboardTypes
    {
        get => StringsOf(nameof(ClipboardTypes), Dom.EventStrings.Clipboard);
        init => Input = Give(Input, GivenStrings, Dom.EventStrings.Clipboard, ToArray(value));
    }

    /// <summary>The plain text of <c>clipboardData</c> (paste, copy, cut), read when asked, during the handler only.</summary>
    public string ClipboardText
    {
        get => TextOf(nameof(ClipboardText), Dom.EventStrings.Clipboard, -1);
        init => Input = Give(Input, GivenTexts, Dom.EventStrings.Clipboard, value ?? string.Empty);
    }

    /// <summary>
    /// At most <paramref name="maxLength"/> UTF-16 code units of <see cref="ClipboardText"/>, cut in the
    /// browser before the text crosses, so a huge paste costs a handler that needs only the start nothing more.
    /// </summary>
    public string ReadClipboardText(int maxLength) =>
        TextOf(nameof(ReadClipboardText), Dom.EventStrings.Clipboard, CheckMax(maxLength));

    /// <summary>
    /// <c>event.code</c> of a keyboard event: the physical key (<c>KeyA</c>, <c>Digit1</c>), the same on
    /// every layout. Use it for shortcuts placed by position; use <see cref="Key"/> for the character typed.
    /// </summary>
    public string Code
    {
        get => LiveDomHost(nameof(Code)) is Dom.IEventDataHost host ? host.Code() : Input?.Given?.Code ?? string.Empty;
        init => Input = Give(Input, GivenCode, 0, value ?? string.Empty);
    }

    /// <summary>
    /// <c>event.isTrusted</c>: true for an event the user or the browser caused, false for one page script dispatched
    /// (a scripted paste or drop can carry any data). False when there's no live event.
    /// </summary>
    public bool IsTrusted
    {
        get => Numbers(nameof(IsTrusted), Dom.EventNumbers.Trusted) is { Length: > 0 } n && n[0] != 0;
        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.Trusted, new[] { value ? 1.0 : 0.0 });
    }

    /// <summary>
    /// Whether Caps Lock was on (<c>event.getModifierState("CapsLock")</c>) for a keyboard, mouse or pointer event; false
    /// for others. Read it on both <c>keydown</c> and <c>keyup</c>, as platforms differ on which of the two reports the new
    /// state when Caps Lock itself is pressed. No browser tells the state before the first such event.
    /// </summary>
    public bool CapsLock
    {
        get => LiveDomHost(nameof(CapsLock)) is Dom.ICapsLockHost host ? host.CapsLock() : Input?.Given?.CapsLock ?? false;
        init => Input = Give(Input, GivenCapsLock, 0, value);
    }

    /// <summary>
    /// Whether what the event hit, its target or an ancestor of it, matches a CSS selector (as <c>closest</c>): for a drag
    /// that must not start on a button, <c>if (e.TargetMatches("button, a, input", within: card)) return;</c>. With
    /// <paramref name="within"/>, only an element inside that one counts, not the element itself or one around it. It asks
    /// about any element in the page, also one of a template that no code refers to. During the handler only (see
    /// <see cref="PreventDefault"/>); false when there is no live event.
    /// </summary>
    /// <remarks>
    /// Write the selector in code, never from user input: an invalid one throws. Inside a shadow root of another
    /// component the target is that component's element.
    /// </remarks>
    public bool TargetMatches(string selector, Element? within = null) =>
        TargetHost(nameof(TargetMatches)) is { } host && host.TargetMatches(selector, within?.Id ?? 0);

    /// <summary>
    /// An attribute of the event's target or, with <paramref name="selector"/>, of the closest element from the target
    /// outwards that matches it: <c>e.TargetAttribute("data-row", "tr")</c>. Null when there is no such element or it
    /// doesn't have the attribute. During the handler only, and with the same rules for the selector as
    /// <see cref="TargetMatches"/>.
    /// </summary>
    public string? TargetAttribute(string name, string? selector = null) =>
        TargetHost(nameof(TargetAttribute))?.TargetAttribute(name, selector);

    private Dom.ITargetHost? TargetHost(string member) => LiveDomHost(member) as Dom.ITargetHost ?? Input?.Given?.Target;

    // What answers the two members above for an event built in code: TestRenderer gives it to the events it dispatches.
    internal Dom.ITargetHost GivenTarget { init => Input = Give(Input, GivenTargetHost, 0, value); }

    /// <summary>
    /// The scroll position of the event's target (<c>event.target</c>; the page when that is the document or window),
    /// read from the live event when the handler asks, all six numbers in one call (reading them forces a layout). For
    /// a decision on every scroll event, <see cref="Dom.ListenerFlags.ScrollPosition"/> sends the position with the event
    /// instead (<see cref="Scroll"/>), of the element the listener is on. The two are the same element for a
    /// <c>scroll</c> event, but not for one that bubbles up from a child, such as <c>wheel</c>.
    /// </summary>
    public ScrollPosition TargetScroll
    {
        get
        {
            var n = Numbers(nameof(TargetScroll), Dom.EventNumbers.TargetScroll);
            return n.Length < 6
                ? default
                : new ScrollPosition(left: n[0], top: n[1], scrollWidth: n[2], scrollHeight: n[3], clientWidth: n[4], clientHeight: n[5]);
        }

        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.TargetScroll,
            new[] { value.Left, value.Top, value.ScrollWidth, value.ScrollHeight, value.ClientWidth, value.ClientHeight });
    }

    /// <summary>
    /// <c>offsetX</c>/<c>offsetY</c> of a mouse or pointer event: the position in the event's target, fractional under zoom.
    /// </summary>
    public (double X, double Y) Offset
    {
        get => Pair(nameof(Offset), Dom.EventNumbers.Offset);
        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.Offset, new[] { value.X, value.Y });
    }

    /// <summary><c>pageX</c>/<c>pageY</c> of a mouse or pointer event: the position in the page, with what is scrolled out of view.</summary>
    public (double X, double Y) Page
    {
        get => Pair(nameof(Page), Dom.EventNumbers.Page);
        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.Page, new[] { value.X, value.Y });
    }

    /// <summary><c>deltaX</c>, <c>deltaY</c> and <c>deltaMode</c> (0 pixels, 1 lines, 2 pages) of a wheel event.</summary>
    public (double X, double Y, int Mode) WheelDelta
    {
        get
        {
            var n = Numbers(nameof(WheelDelta), Dom.EventNumbers.Wheel);
            return n.Length < 3 ? default : (n[0], n[1], (int)n[2]);
        }

        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.Wheel, new[] { value.X, value.Y, value.Mode });
    }

    /// <summary><c>touches</c> of a touch event: every point on the surface.</summary>
    public IReadOnlyList<TouchPoint> Touches
    {
        get => TouchList(nameof(Touches), Dom.EventNumbers.Touches);
        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.Touches, Flatten(value));
    }

    /// <summary>
    /// <c>changedTouches</c> of a touch event: the points this event is about. On <c>touchend</c> the lifted finger is
    /// here only, no longer in <see cref="Touches"/>.
    /// </summary>
    public IReadOnlyList<TouchPoint> ChangedTouches
    {
        get => TouchList(nameof(ChangedTouches), Dom.EventNumbers.ChangedTouches);
        init => Input = Give(Input, GivenNumbers, Dom.EventNumbers.ChangedTouches, Flatten(value));
    }

    /// <summary>
    /// <c>event.pointerId</c>: which pointer (the mouse, a finger, a pen) a <c>pointer*</c> event is about, the same from
    /// its <c>pointerdown</c> to its <c>pointerup</c>. Keep it to follow one pointer and ignore the others, and pass it
    /// to <see cref="Element.SetPointerCapture"/>. -1 when the event has none; 0 is a real pointer in some browsers. Read
    /// it during the handler only (see <see cref="PreventDefault"/>); the number itself can be kept.
    /// </summary>
    public int PointerId
    {
        get => LiveDomHost(nameof(PointerId)) is Dom.IPointerHost host ? host.PointerId() : Input?.Given?.PointerId ?? NoPointer;
        init => Input = Give(Input, GivenPointer, 0, value);
    }

    // The Pointer Events specification reserves -1 for events that no pointing device made.
    internal const int NoPointer = -1;

    // Kinds of given data, for Give.
    private const int GivenStrings = 0;
    private const int GivenTexts = 1;
    private const int GivenNumbers = 2;
    private const int GivenCode = 3;
    private const int GivenPointer = 4;
    private const int GivenTargetHost = 5;
    private const int GivenCapsLock = 6;

    // Values an event built in code was given with init (the live members answer with them when there's no live event).
    // Kept in the input data, like Files, so the struct doesn't grow; arrays indexed by the host's kinds, so there's
    // one lookup per read and no dictionary.
    private sealed class GivenData
    {
        // One slot per Dom.EventStrings kind.
        public string[]?[] Strings = new string[]?[2];
        public string?[] Texts = new string?[2];

        // One slot per Dom.EventNumbers kind, laid out as the host returns them.
        public double[]?[] Numbers = new double[]?[Dom.EventNumbers.Count];
        public string? Code;
        public int PointerId = NoPointer;
        public Dom.ITargetHost? Target;
        public bool CapsLock;

        // A copy to change, so an event copied with `with` never changes the original's values.
        public GivenData Clone() => new()
        {
            Strings = (string[]?[])Strings.Clone(),
            Texts = (string?[])Texts.Clone(),
            Numbers = (double[]?[])Numbers.Clone(),
            Code = Code,
            PointerId = PointerId,
            Target = Target,
            CapsLock = CapsLock,
        };
    }

    // The input data with one given value set: a new InputData and a new GivenData, as an init must not change data
    // that an event this one was copied from still shares.
    private static InputData Give(InputData? input, int what, int kind, object value)
    {
        var copy = input is { } data ? data.Copy(data.NewState, data.Files) : new InputData();
        var given = input?.Given?.Clone() ?? new GivenData();
        switch (what)
        {
            case GivenStrings:
                given.Strings[kind] = (string[])value;
                break;
            case GivenTexts:
                given.Texts[kind] = (string)value;
                break;
            case GivenNumbers:
                given.Numbers[kind] = (double[])value;
                break;
            case GivenPointer:
                given.PointerId = (int)value;
                break;
            case GivenTargetHost:
                given.Target = (Dom.ITargetHost)value;
                break;
            case GivenCapsLock:
                given.CapsLock = (bool)value;
                break;
            default:
                given.Code = (string)value;
                break;
        }

        copy.Given = given;
        return copy;
    }

    private static string[] ToArray(IReadOnlyList<string>? list)
    {
        var array = new string[list?.Count ?? 0];
        for (var i = 0; i < array.Length; i++)
        {
            array[i] = list![i];
        }

        return array;
    }

    private static double[] Flatten(IReadOnlyList<TouchPoint>? points)
    {
        // The layout the host returns, so given and live points are read by the same code (TouchList).
        var n = new double[(points?.Count ?? 0) * Dom.EventNumbers.TouchStride];
        for (var j = 0; j < n.Length; j += Dom.EventNumbers.TouchStride)
        {
            var p = points![j / Dom.EventNumbers.TouchStride];
            n[j] = p.Identifier;
            n[j + 1] = p.ClientX;
            n[j + 2] = p.ClientY;
            n[j + 3] = p.PageX;
            n[j + 4] = p.PageY;
        }

        return n;
    }

    private static int CheckMax(int maxLength) =>
        maxLength >= 0 ? maxLength : throw new ArgumentOutOfRangeException(nameof(maxLength), "Must be 0 or more.");

    // The live host's answer while the handler runs; otherwise what an event built in code was given; otherwise empty.
    private string[] StringsOf(string member, int kind) =>
        LiveHost(member) is { } host ? host.Strings(kind) : Input?.Given?.Strings[kind] ?? Array.Empty<string>();

    private string TextOf(string member, int kind, int maxLength)
    {
        if (LiveHost(member) is { } host)
        {
            return host.Text(kind, maxLength);
        }

        var given = Input?.Given?.Texts[kind] ?? string.Empty;
        return maxLength >= 0 && given.Length > maxLength ? given.Substring(0, maxLength) : given;
    }

    private double[] Numbers(string member, int kind) =>
        LiveDomHost(member) is Dom.IEventDataHost host ? host.Numbers(kind) : Input?.Given?.Numbers[kind] ?? Array.Empty<double>();

    private (double X, double Y) Pair(string member, int kind)
    {
        var n = Numbers(member, kind);
        return n.Length < 2 ? default : (n[0], n[1]);
    }

    private IReadOnlyList<TouchPoint> TouchList(string member, int kind)
    {
        // One host call returns every point at a fixed stride, instead of a call per point.
        var n = Numbers(member, kind);
        if (n.Length == 0)
        {
            return Array.Empty<TouchPoint>();
        }

        var points = new TouchPoint[n.Length / Dom.EventNumbers.TouchStride];
        for (var i = 0; i < points.Length; i++)
        {
            var j = i * Dom.EventNumbers.TouchStride;
            points[i] = new TouchPoint((int)n[j], n[j + 1], n[j + 2], n[j + 3], n[j + 4]);
        }

        return points;
    }

    /// <summary>
    /// The scroll position of the element the listener is on, or of the page for a document or window listener. Only
    /// a listener added with <see cref="Dom.ListenerFlags.ScrollPosition"/> gets it; null for every other.
    /// </summary>
    public ScrollPosition? Scroll
    {
        get
        {
            // Reading it tells the host once, so the browser host's module that sends it is bundled into the apps that
            // read it only (see IScrollHost).
            Dom.Renderer.UseScrollPosition();
            return StoredScroll;
        }

        init
        {
            var data = Input is { } d ? d.Copy(d.NewState, d.Files) : new InputData();
            data.Scroll = value;
            Input = data;
        }
    }

    // What Scroll returns, without telling the host: Encode reads it, and an app that encodes events needn't bundle the module.
    private ScrollPosition? StoredScroll => Input?.Scroll switch
    {
        byte[] payload => ReadScroll(payload),
        ScrollPosition position => position,
        _ => null,
    };

    /// <summary>
    /// The rect a resize observation carries, null when the host sent none. It travels where a scroll position does, in
    /// the fields that mean the same: left and top, and the client size for the element's own. An observation is then an
    /// event like any other, and dispatching events has no case for it.
    /// </summary>
    internal Dom.Rect? ObservedRect =>
        StoredScroll is { } at ? new Dom.Rect(at.Left, at.Top, at.ClientWidth, at.ClientHeight) : null;

    // The scroll position from the end of a payload Decode checked (it has hasScroll and room for it).
    private static ScrollPosition ReadScroll(byte[] payload)
    {
        var at = payload.Length - ScrollLength;

        // In the order the host writes them: each vertical value before its horizontal one.
        var top = ReadDouble(payload, ref at);
        var left = ReadDouble(payload, ref at);
        var scrollHeight = ReadDouble(payload, ref at);
        var scrollWidth = ReadDouble(payload, ref at);
        var clientHeight = ReadDouble(payload, ref at);
        var clientWidth = ReadDouble(payload, ref at);
        return new ScrollPosition(left, top, scrollWidth, scrollHeight, clientWidth, clientHeight);
    }

    /// <summary>True when the event's target is <paramref name="element"/> itself (not a descendant).</summary>
    public bool IsTarget(Element element) => TargetId != 0 && TargetId == element.Id;

    public bool Ctrl => (Modifiers & EventModifiers.Ctrl) != 0;
    public bool Shift => (Modifiers & EventModifiers.Shift) != 0;
    public bool Alt => (Modifiers & EventModifiers.Alt) != 0;
    public bool Meta => (Modifiers & EventModifiers.Meta) != 0;

    /// <summary>
    /// Ctrl or Meta (Cmd on a Mac) is held: a shortcut that is Ctrl+K on Windows and Linux and Cmd+K on a Mac is
    /// <c>e.CtrlOrMeta &amp;&amp; e.Is("k")</c>.
    /// </summary>
    public bool CtrlOrMeta => (Modifiers & (EventModifiers.Ctrl | EventModifiers.Meta)) != 0;

    /// <summary>
    /// Whether this is the key <paramref name="key"/> (see <see cref="Keys"/>), whatever modifiers are held. A single
    /// character matches in either case, as <see cref="Key"/> is <c>"K"</c> with Shift or Caps Lock.
    /// </summary>
    public bool Is(string key) =>
        Key.Length == 1 && key.Length == 1 ? char.ToLowerInvariant(Key[0]) == char.ToLowerInvariant(key[0]) : Key == key;

    /// <summary>
    /// Whether this is <paramref name="key"/> pressed with exactly <paramref name="modifiers"/>:
    /// <c>e.Is(Keys.Enter, EventModifiers.Ctrl)</c> is Ctrl+Enter, but not Ctrl+Shift+Enter.
    /// </summary>
    public bool Is(string key, EventModifiers modifiers) => Modifiers == modifiers && Is(key);

    /// <summary>True for a primary-button click with no modifier keys, i.e. plain in-page navigation intent.</summary>
    public bool IsPlainClick => Button == 0 && Modifiers == EventModifiers.None;

    /// <summary>Decodes a payload produced by the host. An empty payload yields an event with default fields.</summary>
    public static DomEvent Decode(string type, byte[] payload) => Decode(type, payload, 0);

    // dispatchId is set here rather than with a `with` copy afterwards: DomEvent is a large struct, and every dispatch
    // decodes one, so an extra copy would cost every app, including those that never use the live members.
    internal static DomEvent Decode(string type, byte[] payload, int start, int dispatchId = 0)
    {
        if (payload.Length == start)
        {
            return new DomEvent(type) { DispatchId = dispatchId };
        }

        var pos = start;
        var flags = payload[pos++];
        var button = ReadInt(payload, ref pos);
        var clientX = ReadInt(payload, ref pos);
        var clientY = ReadInt(payload, ref pos);
        var key = ReadString(payload, ref pos);
        var value = ReadString(payload, ref pos);
        int targetId = 0, relatedTargetId = 0;
        string newState = string.Empty, pointerType = string.Empty;
        InputData? input = null;
        if (pos < payload.Length)
        {
            targetId = ReadInt(payload, ref pos);
            relatedTargetId = ReadInt(payload, ref pos);
            newState = ReadString(payload, ref pos);
            if (pos < payload.Length)
            {
                pointerType = ReadString(payload, ref pos);
            }

            if (pos < payload.Length)
            {
                // Input data: IsComposing and Values are read from it when they are.
                var inputFlags = payload[pos];
                if ((inputFlags & (ComposingFlag | ValuesFlag)) != 0)
                {
                    input = new InputData { Payload = payload, At = pos, NewState = newState };
                }

                // The files come after the values. Both are read from here when the app asks for them.
                if ((inputFlags & FilesFlag) != 0)
                {
                    (input ??= new InputData { NewState = newState }).Files = new EventFiles(payload, pos) { Cut = (inputFlags & FilesCutFlag) != 0 };
                }

                // The scroll position closes the payload. Only the payload is kept here: it is read by Scroll, so an app
                // that never reads Scroll carries none of the reading.
                if ((inputFlags & ScrollFlag) != 0 && payload.Length - ScrollLength >= pos)
                {
                    (input ??= new InputData { NewState = newState }).Scroll = payload;
                }
            }
        }

        return new DomEvent(
            type,
            value,
            key,
            (flags & CheckedFlag) != 0,
            (EventModifiers)(flags & ModifierMask),
            button,
            clientX,
            clientY,
            (flags & RepeatFlag) != 0)
        {
            TargetId = targetId,
            RelatedTargetId = relatedTargetId,
            State = (object?)input ?? (newState.Length > 0 ? newState : null),
            PointerType = pointerType,
            Inside = (flags & InsideFlag) != 0,
            RelatedInside = (flags & RelatedInsideFlag) != 0,
            DispatchId = dispatchId,
        };
    }

    /// <summary>Encodes this event in the wire format. Used by tests and fake hosts; the browser encodes in JS.</summary>
    public byte[] Encode()
    {
        // Encoding an event (tests do, to send it through the payload path) reads its files.
        var fileList = EventFileData is null ? null : Files;
        var keyBytes = Utf8.GetBytes(Key);
        var valueBytes = Utf8.GetBytes(Value);
        var stateBytes = Utf8.GetBytes(NewState);
        var pointerBytes = Utf8.GetBytes(PointerType);
        var values = Input?.Read().Values;
        var scroll = StoredScroll;
        var inputFlags = (byte)((IsComposing ? ComposingFlag : 0) | (values is not null ? ValuesFlag : 0)
            | (fileList is not null ? FilesFlag : 0) | (FilesCut ? FilesCutFlag : 0) | (scroll is not null ? ScrollFlag : 0));
        var valueList = new byte[values?.Count ?? 0][];
        var valuesLength = 0;
        for (var i = 0; i < valueList.Length; i++)
        {
            valueList[i] = Utf8.GetBytes(values![i]);
            valuesLength += 4 + valueList[i].Length;
        }

        // Each file: id, size and date (8 bytes each), then its name, type and relative path.
        var fileNames = new byte[fileList?.Count ?? 0][];
        var fileTypes = new byte[fileNames.Length][];
        var filePaths = new byte[fileNames.Length][];
        var filesLength = 0;
        for (var i = 0; i < fileNames.Length; i++)
        {
            fileNames[i] = Utf8.GetBytes(fileList![i].Name);
            fileTypes[i] = Utf8.GetBytes(fileList[i].ContentType ?? string.Empty);
            filePaths[i] = Utf8.GetBytes(fileList[i].RelativePath);
            filesLength += 4 + 8 + 8 + 4 + fileNames[i].Length + 4 + fileTypes[i].Length + 4 + filePaths[i].Length;
        }

        var extended = TargetId != 0 || RelatedTargetId != 0 || stateBytes.Length != 0 || pointerBytes.Length != 0
            || inputFlags != 0;

        // Like the browser host: pointerType only when set or when the input data follows it.
        var pointer = pointerBytes.Length != 0 || inputFlags != 0;
        var bytes = new byte[1 + 4 * 3 + 4 + keyBytes.Length + 4 + valueBytes.Length
            + (extended ? 4 * 3 + stateBytes.Length + (pointer ? 4 + pointerBytes.Length : 0) : 0)
            + (inputFlags != 0 ? 1 + 4 + valuesLength : 0)
            + (fileList is not null ? 4 + filesLength : 0)
            + (scroll is not null ? ScrollLength : 0)];
        var pos = 0;
        bytes[pos++] = (byte)((byte)Modifiers | (Checked ? CheckedFlag : 0) | (Repeat ? RepeatFlag : 0)
            | (Inside ? InsideFlag : 0) | (RelatedInside ? RelatedInsideFlag : 0));
        WriteInt(bytes, ref pos, Button);
        WriteInt(bytes, ref pos, ClientX);
        WriteInt(bytes, ref pos, ClientY);
        WriteInt(bytes, ref pos, keyBytes.Length);
        Array.Copy(keyBytes, 0, bytes, pos, keyBytes.Length);
        pos += keyBytes.Length;
        WriteInt(bytes, ref pos, valueBytes.Length);
        Array.Copy(valueBytes, 0, bytes, pos, valueBytes.Length);
        pos += valueBytes.Length;
        if (extended)
        {
            WriteInt(bytes, ref pos, TargetId);
            WriteInt(bytes, ref pos, RelatedTargetId);
            WriteInt(bytes, ref pos, stateBytes.Length);
            Array.Copy(stateBytes, 0, bytes, pos, stateBytes.Length);
            pos += stateBytes.Length;
            if (pointer)
            {
                WriteInt(bytes, ref pos, pointerBytes.Length);
                Array.Copy(pointerBytes, 0, bytes, pos, pointerBytes.Length);
                pos += pointerBytes.Length;
            }

            if (inputFlags != 0)
            {
                bytes[pos++] = inputFlags;
                WriteInt(bytes, ref pos, valueList.Length);
                for (var i = 0; i < valueList.Length; i++)
                {
                    WriteInt(bytes, ref pos, valueList[i].Length);
                    Array.Copy(valueList[i], 0, bytes, pos, valueList[i].Length);
                    pos += valueList[i].Length;
                }

                if (fileList is not null)
                {
                    WriteInt(bytes, ref pos, fileList.Count);
                    for (var i = 0; i < fileList.Count; i++)
                    {
                        WriteInt(bytes, ref pos, fileList[i].Id);
                        WriteDouble(bytes, ref pos, fileList[i].Size);
                        WriteDouble(bytes, ref pos, ToUnixMilliseconds(fileList[i].LastModified));
                        WriteBytes(bytes, ref pos, fileNames[i]);
                        WriteBytes(bytes, ref pos, fileTypes[i]);
                        WriteBytes(bytes, ref pos, filePaths[i]);
                    }
                }

                if (scroll is { } at)
                {
                    WriteDouble(bytes, ref pos, at.Top);
                    WriteDouble(bytes, ref pos, at.Left);
                    WriteDouble(bytes, ref pos, at.ScrollHeight);
                    WriteDouble(bytes, ref pos, at.ScrollWidth);
                    WriteDouble(bytes, ref pos, at.ClientHeight);
                    WriteDouble(bytes, ref pos, at.ClientWidth);
                }
            }
        }

        return bytes;
    }

    // Where the files of input data at pos start: after its flags, the count of values and the values.
    private static int AfterValues(byte[] b, int pos)
    {
        var flags = b[pos++];
        var count = ReadInt(b, ref pos);
        if ((flags & ValuesFlag) != 0)
        {
            for (var i = 0; i < count; i++)
            {
                // Not pos += ReadInt(…): that adds the length to pos as it was before the length was read.
                var length = ReadInt(b, ref pos);
                pos += length;
            }
        }

        return pos;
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
        var s = len == 0 ? string.Empty : Utf8.GetString(b, pos, len);
        pos += len;
        return s;
    }

    // Doubles travel as their IEEE bits, little endian, as JavaScript's DataView.setFloat64(…, true) writes them.
    private static double ReadDouble(byte[] b, ref int pos)
    {
        var low = (uint)ReadInt(b, ref pos);
        var high = (uint)ReadInt(b, ref pos);
        return BitConverter.Int64BitsToDouble((long)(((ulong)high << 32) | low));
    }

    private static void WriteDouble(byte[] b, ref int pos, double value)
    {
        var bits = BitConverter.DoubleToInt64Bits(value);
        WriteInt(b, ref pos, (int)bits);
        WriteInt(b, ref pos, (int)(bits >> 32));
    }

    private static void WriteBytes(byte[] b, ref int pos, byte[] value)
    {
        WriteInt(b, ref pos, value.Length);
        Array.Copy(value, 0, b, pos, value.Length);
        pos += value.Length;
    }

    // File dates are JavaScript times: milliseconds since 1970 (UTC). A date the browser didn't give travels as NaN, and
    // so does one outside what DateTimeOffset can hold.
    private static DateTimeOffset? FromUnixMilliseconds(double ms) =>
        ms >= -62135596800000d && ms <= 253402300799999d ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null;

    private static double ToUnixMilliseconds(DateTimeOffset? date) =>
        date is { } d ? d.ToUnixTimeMilliseconds() : double.NaN;

    // The files of an event, read from its payload the first time the app asks (DomEvent.Files), or given in code. Only
    // Files reaches Read, so the decoding below, BrowserFile and its release are trimmed from an app that never reads
    // files. Shared by the copies of the DomEvent struct, so the files are decoded and kept once.
    private sealed class EventFiles
    {
        // A copy for an event copied with `with`, so setting Cut on it leaves the original as it was.
        public EventFiles Copy() => new(payload, start, list) { Cut = Cut };

        private EventFiles(byte[]? payload, int start, IReadOnlyList<BrowserFile>? list)
        {
            this.payload = payload;
            this.start = start;
            this.list = list;
        }

        private readonly byte[]? payload;
        private readonly int start;
        private IReadOnlyList<BrowserFile>? list;

        public EventFiles(byte[] payload, int start)
        {
            this.payload = payload;
            this.start = start;
        }

        public EventFiles(IReadOnlyList<BrowserFile>? list) => this.list = list ?? Array.Empty<BrowserFile>();

        // DomEvent.FilesCut: a dropped folder had more files than were read.
        public bool Cut { get; set; }

        public IReadOnlyList<BrowserFile> Read()
        {
            if (list is null)
            {
                // start is where the input data starts: the files follow its values.
                var pos = AfterValues(payload!, start);
                var files = new BrowserFile[ReadInt(payload!, ref pos)];
                for (var i = 0; i < files.Length; i++)
                {
                    var id = ReadInt(payload!, ref pos);
                    var size = ReadDouble(payload!, ref pos);
                    var modified = ReadDouble(payload!, ref pos);
                    var name = ReadString(payload!, ref pos);
                    var contentType = ReadString(payload!, ref pos);
                    var path = ReadString(payload!, ref pos);
                    files[i] = new BrowserFile(name, (long)size, contentType, FromUnixMilliseconds(modified), path)
                    {
                        Id = id,
                    };
                }

                // The browser holds the event's files only while it is handled: keep them for the handler's scope.
                BrowserFile.Keep(files, Reactive.Tracker.HandlerOwner);
                list = files;
            }

            return list;
        }
    }

    private static void WriteInt(byte[] b, ref int pos, int value)
    {
        b[pos++] = (byte)value;
        b[pos++] = (byte)(value >> 8);
        b[pos++] = (byte)(value >> 16);
        b[pos++] = (byte)(value >> 24);
    }
}
