using System;
#if !NETSTANDARD2_1
using System.Runtime.CompilerServices;
#endif
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>An attribute or property applied to an element, optionally reactive.</summary>
public sealed class Attr : IContent
{
    private readonly Action<Element>? apply;
    private readonly string? name;
    private readonly string? value;
    private readonly Func<string?>? dynamic;

    private Attr(Action<Element> apply)
    {
        this.apply = apply;
    }

    private Attr(string name, string? value, Func<string?>? dynamic)
    {
        this.name = name;
        this.value = value;
        this.dynamic = dynamic;
    }

    internal string? Name => name;

    /// <summary>True for a plain static or reactive attribute value (not a property or custom apply).</summary>
    internal bool IsValue => apply is null;

    internal string? StaticValue => value;

    internal Func<string?>? DynamicValue => dynamic;

    void IContent.ApplyTo(Element parent)
    {
        if (apply is not null)
        {
            apply(parent);
        }
        else if (dynamic is not null)
        {
            _ = new AttrBinding(parent.Id, name!, dynamic);
        }
        else
        {
            Renderer.SetAttribute(parent.Id, name!, value!);
        }
    }

    public static Attr Static(string name, string value) => new(name, value, null);

    public static Attr Dynamic(string name, Func<string?> value) => new(name, null, value);

    /// <summary>Boolean attribute such as <c>disabled</c>: present when true, absent when false.</summary>
    public static Attr Toggle(string name, Func<bool> value) =>
        Dynamic(name, () => value() ? string.Empty : null);

    /// <summary>Sets a JavaScript property (e.g. <c>value</c>) rather than an attribute.</summary>
    public static Attr Property(string name, Func<string> value) =>
        new(e =>
        {
            var id = e.Id;
            _ = new Effect(() => Renderer.SetProperty(id, name, value()));
        });

    public static Attr BoolProperty(string name, Func<bool> value) =>
        new(e =>
        {
            var id = e.Id;
            _ = new Effect(() => Renderer.SetBoolProperty(id, name, value()));
        });

    /// <summary>Runs <paramref name="apply"/> with the element when the content is applied.</summary>
    internal static Attr Custom(Action<Element> apply) => new(apply);
}

/// <summary>An event listener. Registered with the owning scope so it is removed when the subtree goes away.</summary>
public sealed class Listener : IContent, IDisposable
{
    // An Action<DomEvent>, an Action for a listener that doesn't need the event data (no wrapper delegate), or an
    // Action<byte[]> for one that reads the host's payload itself. One field for all keeps the object the size it was
    // before Keys.
    private readonly Delegate handler;
    private readonly ListenerFlags flags;
    private int handlerId;

    public Listener(string eventName, Action<DomEvent> handler, ListenerFlags flags = ListenerFlags.None)
    {
        EventName = eventName;
        this.handler = handler;
        this.flags = Check(flags);
    }

    /// <summary>A listener that doesn't need the event data (no wrapper delegate).</summary>
    public Listener(string eventName, Action handler, ListenerFlags flags = ListenerFlags.None)
    {
        EventName = eventName;
        this.handler = handler;
        this.flags = Check(flags);
    }

    /// <summary>
    /// A listener that prevents the default action only for the keys in <paramref name="keys"/>: give
    /// <see cref="ListenerFlags.PreventDefaultKeys"/> in <paramref name="flags"/> (see there for the list's form).
    /// </summary>
    public Listener(string eventName, Action<DomEvent> handler, ListenerFlags flags, string keys)
    {
        EventName = eventName;
        this.handler = handler;
        this.flags = CheckKeys(flags, keys);
        Keys = keys;
    }

    /// <summary>Like <see cref="Listener(string, Action{DomEvent}, ListenerFlags, string)"/>, without the event data.</summary>
    public Listener(string eventName, Action handler, ListenerFlags flags, string keys)
    {
        EventName = eventName;
        this.handler = handler;
        this.flags = CheckKeys(flags, keys);
        Keys = keys;
    }

    private Listener(Listener source)
    {
        EventName = source.EventName;
        handler = source.handler;
        flags = source.flags;
        Keys = source.Keys;
    }

    public int HandlerId => handlerId;

    /// <summary>The keys whose default action is prevented (<see cref="ListenerFlags.PreventDefaultKeys"/>), else null.</summary>
    internal string? Keys { get; }

    internal static ListenerFlags Check(ListenerFlags flags)
    {
        if ((flags & ListenerFlags.Passive) != 0 &&
            (flags & (ListenerFlags.PreventDefault | ListenerFlags.PreventDefaultPlainClick | ListenerFlags.PreventDefaultKeys)) != 0)
        {
            throw new ArgumentException("A passive listener cannot prevent the default action.", nameof(flags));
        }

        if ((flags & ListenerFlags.PreventDefaultKeys) != 0)
        {
            throw new ArgumentException("ListenerFlags.PreventDefaultKeys needs the list of keys to prevent, after the flags.", nameof(flags));
        }

        return flags;
    }

    /// <summary>
    /// Checks a <see cref="ListenerFlags.PreventDefaultKeys"/> listener's flags and key list. Only the overloads that
    /// take a key list call it, so an app without one carries none of this.
    /// </summary>
    internal static ListenerFlags CheckKeys(ListenerFlags flags, string keys)
    {
        if ((flags & ListenerFlags.PreventDefaultKeys) == 0)
        {
            throw new ArgumentException("A list of keys to prevent needs ListenerFlags.PreventDefaultKeys.", nameof(flags));
        }

        if ((flags & ListenerFlags.Passive) != 0)
        {
            throw new ArgumentException("A passive listener cannot prevent the default action.", nameof(flags));
        }

        if (string.IsNullOrEmpty(keys))
        {
            throw new ArgumentException("The list of keys to prevent is empty.", nameof(keys));
        }

        // The separators are exactly the ones dom.mjs and the template compiler split on. Any other whitespace or
        // control character would be read differently on each side (.NET and JS disagree on U+0085 and U+FEFF), so
        // the host could prevent a key this check never saw.
        foreach (var c in keys)
        {
            if (c is not (' ' or '\t' or '\r' or '\n') && (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\uFEFF'))
            {
                throw new ArgumentException("The list of keys to prevent separates keys with U+" + ((int)c).ToString("X4") + "; use spaces, tabs or line breaks.", nameof(keys));
            }
        }

        var parts = keys.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            throw new ArgumentException("The list of keys to prevent is empty.", nameof(keys));
        }

        // As dom.mjs reads the list: the last "+" that is not the final character ends the modifiers ("+" and "Ctrl++"
        // name the plus key).
        foreach (var key in parts)
        {
            var at = key.Length > 1 ? key.LastIndexOf('+', key.Length - 2) : -1;
            if (at <= 0)
            {
                continue;
            }

            foreach (var modifier in key.Substring(0, at).Split('+'))
            {
                if (modifier is not ("Ctrl" or "Alt" or "Shift" or "Meta"))
                {
                    throw new ArgumentException("Unknown modifier '" + modifier + "' in the key '" + key + "' (Ctrl, Alt, Shift or Meta).", nameof(keys));
                }
            }
        }

        return flags;
    }

    /// <summary>A not-yet-attached listener with the same handler and flags.</summary>
    internal Listener Copy() => new(this);

    // A listener that reads the host's payload itself, for observations whose payload isn't an event record (a resize
    // observation's rect).
    internal Listener(string eventName, Action<byte[]> raw)
    {
        EventName = eventName;
        handler = raw;
    }

    /// <summary>True when the payload goes to the handler as it came, without being decoded as a <see cref="DomEvent"/>.</summary>
    internal bool TakesPayload => handler is Action<byte[]>;

    internal string EventName { get; }

    /// <summary>The scope that was current when the listener was attached; errors are reported there.</summary>
    internal Scope? Owner { get; set; }

    internal void InvokeRaw(byte[] payload) => ((Action<byte[]>)handler)(payload);

    internal void Invoke(DomEvent e)
    {
        if (handler is Action simple)
        {
            simple();
        }
        else
        {
#if NETSTANDARD2_1
            ((Action<DomEvent>)handler)(e);
#else
            // The public constructors take only Action or Action<DomEvent>; a payload listener (Action<byte[]>) gets its
            // payload through InvokeRaw instead. So no checked cast is needed on the event path.
            Unsafe.As<Action<DomEvent>>(handler)(e);
#endif
        }
    }

    void IContent.ApplyTo(Element parent)
    {
        Owner = Scope.Current;
        handlerId = Renderer.AddListener(parent.Id, this, flags);
        Owner?.Register(this);
    }

    public void Dispose()
    {
        // The node is released by its scope, which drops the JS listener too; just forget the handler.
        Renderer.ForgetListener(handlerId);
    }
}
