using System;
using System.Collections.Generic;
using System.Text;

namespace NetWasm.UI;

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
/// inputFlags is 0), where flags = modifiers (bits 0–3) | checked (16) | repeat (32) | inside (64) |
/// relatedInside (128), inputFlags = composing (1) | hasValues (2), and str = u32 length + UTF-8 bytes.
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
        init => newStateOrInput = newStateOrInput is InputData d ? d.Copy(value) : value;
    }

    // NewState, or the input data (IsComposing, Values) when the event has any. A browser event has one or the other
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
        init => Input = new InputData { Composing = value, Values = Input?.Read().Values };
    }

    /// <summary>
    /// The values of the selected options of a <c>&lt;select multiple&gt;</c>, in document order, for <c>input</c> and
    /// <c>change</c> events. Empty for other events and elements; <see cref="Value"/> holds the first one.
    /// </summary>
    public IReadOnlyList<string> Values
    {
        get => Input?.Read().Values ?? Array.Empty<string>();
        init => Input = new InputData { Composing = Input is { } data && data.Read().Composing, Values = value };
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

        // This input data with another NewState, for an event copied with `with`. It copies the payload rather than
        // reading it: Decode reaches this through NewState, so reading here would bring binding.mjs into every app.
        public InputData Copy(string newState) =>
            new() { Payload = Payload, At = At, Composing = Composing, Values = Values, NewState = newState };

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

    /// <summary>True when the event's target is <paramref name="element"/> itself (not a descendant).</summary>
    public bool IsTarget(Element element) => TargetId != 0 && TargetId == element.Id;

    public bool Ctrl => (Modifiers & EventModifiers.Ctrl) != 0;
    public bool Shift => (Modifiers & EventModifiers.Shift) != 0;
    public bool Alt => (Modifiers & EventModifiers.Alt) != 0;
    public bool Meta => (Modifiers & EventModifiers.Meta) != 0;

    /// <summary>True for a primary-button click with no modifier keys, i.e. plain in-page navigation intent.</summary>
    public bool IsPlainClick => Button == 0 && Modifiers == EventModifiers.None;

    /// <summary>Decodes a payload produced by the host. An empty payload yields an event with default fields.</summary>
    public static DomEvent Decode(string type, byte[] payload) => Decode(type, payload, 0);

    internal static DomEvent Decode(string type, byte[] payload, int start)
    {
        if (payload.Length == start)
        {
            return new DomEvent(type);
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
                // Input data: read by IsComposing and Values when they are.
                input = new InputData { Payload = payload, At = pos, NewState = newState };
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
        };
    }

    /// <summary>Encodes this event in the wire format. Used by tests and fake hosts; the browser encodes in JS.</summary>
    public byte[] Encode()
    {
        var keyBytes = Encoding.UTF8.GetBytes(Key);
        var valueBytes = Encoding.UTF8.GetBytes(Value);
        var stateBytes = Encoding.UTF8.GetBytes(NewState);
        var pointerBytes = Encoding.UTF8.GetBytes(PointerType);
        var values = Input?.Read().Values;
        var inputFlags = (byte)((IsComposing ? ComposingFlag : 0) | (values is not null ? ValuesFlag : 0));
        var valueList = new byte[values?.Count ?? 0][];
        var valuesLength = 0;
        for (var i = 0; i < valueList.Length; i++)
        {
            valueList[i] = Encoding.UTF8.GetBytes(values![i]);
            valuesLength += 4 + valueList[i].Length;
        }

        var extended = TargetId != 0 || RelatedTargetId != 0 || stateBytes.Length != 0 || pointerBytes.Length != 0
            || inputFlags != 0;

        // Like the browser host: pointerType only when set or when the input data follows it.
        var pointer = pointerBytes.Length != 0 || inputFlags != 0;
        var bytes = new byte[1 + 4 * 3 + 4 + keyBytes.Length + 4 + valueBytes.Length
            + (extended ? 4 * 3 + stateBytes.Length + (pointer ? 4 + pointerBytes.Length : 0) : 0)
            + (inputFlags != 0 ? 1 + 4 + valuesLength : 0)];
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
            }
        }

        return bytes;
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
        var s = len == 0 ? string.Empty : Encoding.UTF8.GetString(b, pos, len);
        pos += len;
        return s;
    }

    private static void WriteInt(byte[] b, ref int pos, int value)
    {
        b[pos++] = (byte)value;
        b[pos++] = (byte)(value >> 8);
        b[pos++] = (byte)(value >> 16);
        b[pos++] = (byte)(value >> 24);
    }
}
