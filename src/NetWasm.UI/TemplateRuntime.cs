using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>Helpers called by code generated from <c>.nwui</c> templates. Not meant to be called by hand.</summary>
public static class TemplateRuntime
{
    /// <summary>Formats a value for an attribute or text: null stays null, numbers etc. use the invariant culture.</summary>
    /// <remarks>
    /// The <c>typeof(T)</c> checks fold away per instantiation, so a <c>Str&lt;int&gt;</c> only carries integer
    /// formatting. An <c>IFormattable</c> interface call would make every number type's formatting reachable.
    /// </remarks>
    public static string? Str<T>(T value)
    {
        if (value is null) return null;
        if (typeof(T) == typeof(string)) return (string)(object)value;
        if (typeof(T) == typeof(int)) return ((int)(object)value).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(long)) return ((long)(object)value).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(double)) return ((double)(object)value).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(float)) return ((float)(object)value).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(decimal)) return ((decimal)(object)value).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(bool)) return (bool)(object)value ? "True" : "False";

        return value.ToString();
    }

    /// <summary>
    /// Like <see cref="Str{T}"/> but for attribute values: a <c>bool</c> becomes <c>true</c>/<c>false</c>
    /// (what <c>aria-*</c> and <c>data-*</c> attributes expect) instead of <c>True</c>/<c>False</c>.
    /// </summary>
    public static string? AttrStr<T>(T value)
    {
        if (typeof(T) == typeof(bool)) return (bool)(object)value! ? "true" : "false";
        if (typeof(T) == typeof(bool?)) return value is null ? null : (bool)(object)value ? "true" : "false";
        return Str(value);
    }

    /// <summary>
    /// <see cref="AttrStr{T}"/> for templates built with <c>NetWasmUIModelBinding</c>: also writes a
    /// <see cref="DateTime"/> in the <c>yyyy-MM-ddTHH:mm</c> form of <c>datetime-local</c> inputs and
    /// <c>&lt;time datetime&gt;</c> (and a <c>DateOnly</c> or <c>TimeOnly</c> in the forms of <c>date</c> and
    /// <c>time</c> inputs), which the binders read back, instead of a culture's form. Without the property,
    /// templates keep <see cref="AttrStr{T}"/>, so their attributes don't change.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string? ModelAttrStr<T>(T value)
    {
        if (typeof(T) == typeof(DateTime)) return ValueText.FormatDateTime((DateTime)(object)value!);
        if (typeof(T) == typeof(DateTime?)) return value is null ? null : ValueText.FormatDateTime((DateTime)(object)value);
#if NET6_0_OR_GREATER
        // The forms date and time inputs use, which BindDate and BindTime read back.
        if (typeof(T) == typeof(DateOnly)) return ValueText.FormatDate((DateOnly)(object)value!);
        if (typeof(T) == typeof(TimeOnly)) return ValueText.FormatTime((TimeOnly)(object)value!);
        if (typeof(T) == typeof(DateOnly?)) return value is null ? null : ValueText.FormatDate((DateOnly)(object)value);
        if (typeof(T) == typeof(TimeOnly?)) return value is null ? null : ValueText.FormatTime((TimeOnly)(object)value);
#endif
        return AttrStr(value);
    }

    /// <summary>A <c>srcset</c> with its <c>~/</c> addresses resolved (see <see cref="Html.Asset"/>).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string AssetSet(string value) => Dom.Renderer.AssetHost.AssetSet(value);

    /// <summary><c>@render(expr)</c> with one argument: the content as-is.</summary>
    public static Content Render(Content content) => content;

    /// <summary><c>@render(Slot, arg)</c>: builds a <see cref="Slot{T}"/> for <paramref name="arg"/>.</summary>
    public static Content Render<T>(Slot<T>? slot, T arg) => slot is null ? Html.Spread() : slot.With(arg);

    /// <summary>
    /// <c>@attributes</c> on a template element with a static <c>class</c> or <c>style</c>: like
    /// <see cref="Html.Splat(Content[], string?, string?)"/>, but <paramref name="baseClass"/>/<paramref name="baseStyle"/>
    /// are already in the element's markup, so they are only written again (joined with the attributes' values) when
    /// the attributes add a class or style.
    /// </summary>
    public static Content Splat(Content[]? attributes, string? baseClass, string? baseStyle) =>
        Content.Of(new UI.Splat(attributes, baseClass, baseStyle, baseInMarkup: true));

    /// <summary>
    /// <c>@render(Header) { … }</c>: the slot, or <paramref name="fallback"/> whenever the slot renders nothing (it
    /// isn't set, or nothing inside it renders an element or text). See <see cref="FallbackSlot"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content RenderOr(Fragment? slot, Func<Node> fallback) => slot is null ? fallback() : new FallbackSlot(slot, fallback);

    /// <summary><c>@render(Cell, row) { … }</c>: <see cref="RenderOr(Fragment, Func{Node})"/> for a slot with an argument.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content RenderOr<T>(Slot<T>? slot, T arg, Func<Node> fallback) => slot is null ? fallback() : new FallbackSlot(slot.With(arg), fallback);

    /// <summary>
    /// A component tag whose type arguments were inferred: <paramref name="component"/> comes from a generated
    /// generic method (which is how C# infers them), and <paramref name="init"/> sets the tag's other properties.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T With<T>(T component, Action<T> init)
        where T : Component
    {
        init(component);
        return component;
    }

    /// <summary>
    /// The getter that an inferred tag passes for a <c>Prop&lt;T&gt;</c> given <c>@expr</c>, called through
    /// <see cref="SignalGetter"/>: <c>SignalGetter.Of(() =&gt; expr)</c>.
    /// </summary>
    /// <remarks>
    /// C# overload resolution drops a base class's methods whenever a derived class has an applicable one. So
    /// <c>SignalGetter.Of(() =&gt; count)</c> picks <see cref="SignalGetter.Of{T}(Func{IReadOnlySignal{T}})"/> for a
    /// signal and this method for anything else. With both in one class, C# would prefer <c>Func&lt;T&gt;</c> with
    /// <c>T = Signal&lt;X&gt;</c> (the better conversion) and infer the signal's type instead of its value's. This is
    /// the choice <c>new Prop&lt;X&gt;(() =&gt; expr)</c> makes on an explicit tag, where <c>X</c> is already known.
    /// Both return <c>Func&lt;T&gt;</c>, which is covariant, so <c>T = List&lt;int&gt;</c> still infers
    /// <c>IReadOnlyList&lt;TItem&gt;</c>.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class Getter
    {
        private protected Getter()
        {
        }

        /// <summary>A getter of a plain value: returned as-is.</summary>
        public static Func<T> Of<T>(Func<T> getter) => getter;
    }

    /// <summary>See <see cref="Getter"/>: adds the overloads for a getter that returns a signal or a <see cref="Prop{T}"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class SignalGetter : Getter
    {
        private SignalGetter()
        {
        }

        /// <summary>A getter returning a signal (<c>Count="@count"</c>) reads its value, so <c>T</c> is the value's type.</summary>
        public static Func<T> Of<T>(Func<IReadOnlySignal<T>> signal) => () => signal().Value;

        /// <summary>
        /// A getter returning a <see cref="Prop{T}"/> (a template passing on its own <c>@prop</c>: <c>Count="@Count"</c>)
        /// reads its value, as <c>new Prop&lt;X&gt;(() =&gt; prop)</c> does on an explicit tag through the conversion to
        /// <c>X</c>. It never competes with the signal overload: <c>Prop</c> is a struct, not a signal.
        /// </summary>
        public static Func<T> Of<T>(Func<Prop<T>> prop) => () => prop().Value;
    }

    /// <summary>
    /// <c>@bind-Count="count"</c> on an inferred tag whose property is a <c>Prop&lt;X&gt;</c>: the template passes the
    /// bound expression itself (<c>BoundSignal.Of(count)</c>), not a getter of it, and gets a getter of its value, as
    /// the explicit tag's conversion to <c>Prop&lt;X&gt;</c> makes. This base class takes a plain value, which the
    /// conversion keeps as it is; C# only looks here when no overload of <see cref="BoundSignal"/> applies.
    /// </summary>
    /// <remarks>
    /// Apart from <see cref="Getter"/>, whose overloads take getters: a value overload there would also take a lambda,
    /// which has a natural type, and move the error for a lambda returning a method group off the attribute.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class BoundValue
    {
        private protected BoundValue()
        {
        }

        /// <summary>A plain value: a getter that returns it.</summary>
        public static Func<T> Of<T>(T value) => () => value;
    }

    /// <summary>See <see cref="BoundValue"/>: adds the overloads for a signal and a <see cref="Prop{T}"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class BoundSignal : BoundValue
    {
        private BoundSignal()
        {
        }

        /// <summary>A signal: a getter of its value, as <c>Signal&lt;T&gt;</c>'s conversion to <c>Prop&lt;T&gt;</c> makes.</summary>
        public static Func<T> Of<T>(IReadOnlySignal<T> signal) => () => signal.Value;

        /// <summary>A template's own <c>@prop</c> passed on: a getter of its value.</summary>
        public static Func<T> Of<T>(Prop<T> prop) => () => prop.Value;
    }

    /// <summary><c>@if / else if / else</c>: <paramref name="selector"/> returns the index of the branch to show (or -1 for none).</summary>
    public static Content Chain(Func<int> selector, params Func<Node>[] branches) => Chain(selector, branches, false);

    /// <summary><c>@if (…) animate-exit { … } else if …</c>: <see cref="Chain(Func{int}, Func{Node}[])"/> whose branches animate out.</summary>
    public static Content AnimatedChain(Func<int> selector, params Func<Node>[] branches) => Chain(selector, branches, true);

    private static Content Chain(Func<int> selector, Func<Node>[] branches, bool animateExit)
    {
        var selected = new Computed<int>(selector);
        var parts = new Content[branches.Length];
        for (var i = 0; i < branches.Length; i++)
        {
            var index = i;
            var show = Html.When(() => selected.Value == index, branches[i]);
            parts[i] = animateExit ? show.AnimateExit() : show;
        }

        return Html.Spread(parts);
    }

    /// <summary>
    /// <c>@if (Selected is { } item) { … } else { … }</c>, whose blocks use variables of the conditions. <paramref name="selector"/>
    /// returns the index of the block to show and the values of the variables it uses, or null for none; the block is built
    /// again for another value, as a row of an <c>@foreach</c> is for another item.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content Match(Func<object?[]?> selector, params Func<Node>[] branches) => new MatchedBlock(selector, branches, false);

    /// <summary><see cref="Match"/> whose blocks animate out.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content AnimatedMatch(Func<object?[]?> selector, params Func<Node>[] branches) => new MatchedBlock(selector, branches, true);

    public static For<T, TKey> Each<T, TKey>(Func<IReadOnlyList<T>> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        new(items, key, render);

    /// <summary><c>@foreach (var x in signal)</c>: the signal's list.</summary>
    public static For<T, TKey> Each<T, TKey>(Func<IReadOnlySignal<IReadOnlyList<T>>> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        new(() => items().Value, key, render);

    /// <summary>
    /// <c>@foreach (var x in list)</c> over a <see cref="SignalList{T}"/>: its changes are applied to their rows one at
    /// a time, instead of a diff of every key.
    /// </summary>
    public static For<T, TKey> Each<T, TKey>(Func<SignalList<T>> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        For<T, TKey>.Replaying(items, key, render, null, keyIsItem: false);

    /// <summary>
    /// A keyed list whose rows are clones of <paramref name="template"/>; what the template compiler emits for a
    /// <c>@foreach</c> over an element. Three functions of the row fill it in, so a row needs no closure, delegate,
    /// effect or listener per binding: <paramref name="setup"/> runs once when the row is created, for content
    /// that is applied once; <paramref name="bind"/> writes the row's reactive text and attributes (each with a
    /// slot below <paramref name="slots"/>) and runs again when something it read changes; <paramref name="events"/>
    /// receives the events of the template's listeners (see <see cref="Template.Listen(int, string, Dom.ListenerFlags)"/>) with the listener's slot.
    /// </summary>
    /// <remarks>
    /// A row shows the item its key has in the current list. When a new list has a different item for a key that
    /// stays (another object, or for a value type or a string a value that is not equal), a row without
    /// <paramref name="setup"/> takes it in place, and a row with <paramref name="setup"/> is disposed and built
    /// again for the new item.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static For<T, TKey> Rows<T, TKey>(Func<IReadOnlyList<T>> items, Func<T, TKey> key, Template template, int slots,
        Action<TemplateRow, T>? setup, Action<TemplateRow, T>? bind, Action<TemplateRow, T, int, DomEvent>? events = null)
        where TKey : notnull =>
        Rows(items, key, new RowBindings<T>(template, slots, setup, bind, events), keyIsItem: false);

    /// <inheritdoc cref="Rows{T, TKey}(Func{IReadOnlyList{T}}, Func{T, TKey}, Template, int, Action{TemplateRow, T}?, Action{TemplateRow, T}?, Action{TemplateRow, T, int, DomEvent}?)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static For<T, TKey> Rows<T, TKey>(Func<IReadOnlySignal<IReadOnlyList<T>>> items, Func<T, TKey> key, Template template, int slots,
        Action<TemplateRow, T>? setup, Action<TemplateRow, T>? bind, Action<TemplateRow, T, int, DomEvent>? events = null)
        where TKey : notnull
    {
        var signal = items();
        return Rows(() => signal.Value, key, new RowBindings<T>(template, slots, setup, bind, events), keyIsItem: false);
    }

    /// <inheritdoc cref="Rows{T, TKey}(Func{IReadOnlyList{T}}, Func{T, TKey}, Template, int, Action{TemplateRow, T}?, Action{TemplateRow, T}?, Action{TemplateRow, T, int, DomEvent}?)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static For<T, TKey> Rows<T, TKey>(Func<SignalList<T>> items, Func<T, TKey> key, Template template, int slots,
        Action<TemplateRow, T>? setup, Action<TemplateRow, T>? bind, Action<TemplateRow, T, int, DomEvent>? events = null)
        where TKey : notnull
    {
        var rows = new RowBindings<T>(template, slots, setup, bind, events);
        return For<T, TKey>.Replaying(items, key, rows.Render, rows, keyIsItem: false);
    }

    /// <summary>Without <c>@key</c> the items themselves are the keys.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static For<T, T> Rows<T>(Func<IReadOnlyList<T>> items, Template template, int slots,
        Action<TemplateRow, T>? setup, Action<TemplateRow, T>? bind, Action<TemplateRow, T, int, DomEvent>? events = null)
        where T : notnull =>
        Rows(items, static item => item, new RowBindings<T>(template, slots, setup, bind, events), keyIsItem: true);

    /// <inheritdoc cref="Rows{T}(Func{IReadOnlyList{T}}, Template, int, Action{TemplateRow, T}?, Action{TemplateRow, T}?, Action{TemplateRow, T, int, DomEvent}?)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static For<T, T> Rows<T>(Func<IReadOnlySignal<IReadOnlyList<T>>> items, Template template, int slots,
        Action<TemplateRow, T>? setup, Action<TemplateRow, T>? bind, Action<TemplateRow, T, int, DomEvent>? events = null)
        where T : notnull
    {
        var signal = items();
        return Rows(() => signal.Value, static item => item, new RowBindings<T>(template, slots, setup, bind, events), keyIsItem: true);
    }

    /// <inheritdoc cref="Rows{T}(Func{IReadOnlyList{T}}, Template, int, Action{TemplateRow, T}?, Action{TemplateRow, T}?, Action{TemplateRow, T, int, DomEvent}?)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static For<T, T> Rows<T>(Func<SignalList<T>> items, Template template, int slots,
        Action<TemplateRow, T>? setup, Action<TemplateRow, T>? bind, Action<TemplateRow, T, int, DomEvent>? events = null)
        where T : notnull
    {
        var rows = new RowBindings<T>(template, slots, setup, bind, events);
        return For<T, T>.Replaying(items, static item => item, rows.Render, rows, keyIsItem: true);
    }

    private static For<T, TKey> Rows<T, TKey>(Func<IReadOnlyList<T>> items, Func<T, TKey> key, RowBindings<T> rows, bool keyIsItem)
        where TKey : notnull =>
        new(items, key, rows, keyIsItem);

    /// <summary>Calls a row's event handler, whichever of the two shapes <c>@on…</c> accepts it has.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Invoke(Action handler, DomEvent e) => handler();

    /// <inheritdoc cref="Invoke(Action, DomEvent)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Invoke(Action<DomEvent> handler, DomEvent e) => handler(e);

    // ---- @onkeydown:keys="Enter Ctrl+S" ----

    /// <summary>The handler of an event with <c>:keys</c>: runs <paramref name="handler"/> for the keys of the list only.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<DomEvent> OnKeys(string keys, Action handler) => e =>
    {
        if (IsKey(keys, e))
        {
            handler();
        }
    };

    /// <inheritdoc cref="OnKeys(string, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<DomEvent> OnKeys(string keys, Action<DomEvent> handler) => e =>
    {
        if (IsKey(keys, e))
        {
            handler(e);
        }
    };

    /// <summary>
    /// Whether <paramref name="keys"/> names the key of <paramref name="e"/>, by the rules of
    /// <see cref="Dom.ListenerFlags.PreventDefaultKeys"/>. The template compiler has checked the list and put one space
    /// between its keys. Read in place on each event, as it is short and a parsed copy would be kept for every listener.
    /// Never while an input method composes text: the Enter that commits it would send a half-written message.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool IsKey(string keys, DomEvent e)
    {
        for (var start = 0; start < keys.Length;)
        {
            var end = keys.IndexOf(' ', start);
            if (end < 0)
            {
                end = keys.Length;
            }

            // The last '+' that is not the final character ends the modifiers, so "+" and "Ctrl++" name the plus key.
            var modifiers = EventModifiers.None;
            var name = start;
            for (var i = start; i < end - 1; i++)
            {
                if (keys[i] == '+' && i > start)
                {
                    // The first letter tells the four apart.
                    modifiers |= keys[name] switch
                    {
                        'C' => EventModifiers.Ctrl,
                        'A' => EventModifiers.Alt,
                        'S' => EventModifiers.Shift,
                        _ => EventModifiers.Meta,
                    };
                    name = i + 1;
                }
            }

            // A key named without Shift also matches with Shift held.
            if (((e.Modifiers ^ modifiers) & ~EventModifiers.Shift) == 0 && (e.Shift || (modifiers & EventModifiers.Shift) == 0)
                && IsKeyName(keys, name, end - name, e))
            {
                // Asked last, for a key of the list only: it is a call to the browser.
                return !e.Composes;
            }

            start = end + 1;
        }

        return false;
    }

    private static bool IsKeyName(string keys, int start, int length, DomEvent e) =>
        length == 5 && string.CompareOrdinal(keys, start, "Space", 0, 5) == 0 ? e.Key == Keys.Space
            : length == 1 ? e.Key.Length == 1 && char.ToLowerInvariant(e.Key[0]) == char.ToLowerInvariant(keys[start])
            : e.Key.Length == length && string.CompareOrdinal(keys, start, e.Key, 0, length) == 0;

    // ---- @on… given code to run ----
    // The generator emits @onclick="Flip(post)" as Handler(() => Flip(post)). A call that returns a handler is a value
    // of the attribute too (@onclick="MakeHandler(post)"), and only the call's type tells the two apart: C# prefers an
    // overload that takes the returned value over one that drops it.

    private const string NotAHandler = "This value is a delegate that is not a handler for this event, so it would never run. "
        + "To run the code on each event and drop the delegate, end the value with ';'.";

    private const string MadeFromEvent = "This call returns a handler, but uses the event 'e', which is known only when the event fires, so the handler would never run. "
        + "Write a lambda, such as 'e => Handle(e)', or end the value with ';' to drop the handler.";

    /// <summary><c>@onclick="Flip(post)"</c>: the call runs on each event, and its result is dropped.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action Handler(Action run) => run;

    /// <summary><c>@onclick="MakeHandler(post)"</c>: the call runs now, and the handler it returns on each event.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action Handler(Func<Action> make) => make();

    /// <inheritdoc cref="Handler(Func{Action})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<DomEvent> Handler(Func<Action<DomEvent>> make) => make();

    /// <summary>A build error: without it, a delegate of another type would be dropped without a word.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(NotAHandler, error: true)]
    public static Action Handler(Func<Delegate> make) => throw new NotSupportedException(NotAHandler);

    /// <summary><c>@onkeydown="OnKey(e, post)"</c>: a call that uses the event.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<DomEvent> Handler(Action<DomEvent> run) => run;

    /// <inheritdoc cref="Handler(Func{Delegate})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(MadeFromEvent, error: true)]
    public static Action<DomEvent> Handler(Func<DomEvent, Delegate> make) => throw new NotSupportedException(MadeFromEvent);

    // The same for a component's event, whose delegate type comes from `of`: always null, of the property's type.

    /// <summary><c>@onpick="MakeHandler(post)"</c> on a component's event: the call runs now and returns the handler.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Handler<T>(Func<T> make, T? of)
        where T : Delegate? => make();

    /// <inheritdoc cref="Handler(Func{Delegate})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(NotAHandler, error: true)]
    public static T Handler<T>(Func<Delegate> make, T? of)
        where T : Delegate => throw new NotSupportedException(NotAHandler);

    /// <summary><c>@onpick="Log(e)"</c> on a component's event: a call that uses the event's value.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T> Handler<T>(Action<T> run, Action<T>? of) => run;

    /// <inheritdoc cref="Handler{T}(Action{T}, Action{T})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T, TResult> Handler<T, TResult>(Func<T, TResult> run, Func<T, TResult>? of) => run;

    /// <inheritdoc cref="Handler(Func{DomEvent, Delegate})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(MadeFromEvent, error: true)]
    public static Action<T> Handler<T>(Func<T, Delegate> make, Action<T>? of) => throw new NotSupportedException(MadeFromEvent);

    /// <summary><c>@onpick="Flip(post)"</c> on a component's event: the call runs on each event, without the event's arguments.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action Handler(Action run, Action? of) => run;

    /// <inheritdoc cref="Handler(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T> Handler<T>(Action run, Action<T>? of) => _ => run();

    /// <inheritdoc cref="Handler(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T1, T2> Handler<T1, T2>(Action run, Action<T1, T2>? of) => (_, _) => run();

    /// <inheritdoc cref="Handler(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T1, T2, T3> Handler<T1, T2, T3>(Action run, Action<T1, T2, T3>? of) => (_, _, _) => run();

    /// <inheritdoc cref="Handler(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<TResult> Handler<TResult>(Func<TResult> run, Func<TResult>? of) => run;

    /// <inheritdoc cref="Handler(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T, TResult> Handler<T, TResult>(Func<TResult> run, Func<T, TResult>? of) => _ => run();

    /// <inheritdoc cref="Handler(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T1, T2, TResult> Handler<T1, T2, TResult>(Func<TResult> run, Func<T1, T2, TResult>? of) => (_, _) => run();

    /// <summary>
    /// Statements on a component's event, <c>@onpick="Save(); Close()"</c>. Apart from <c>Handler</c>, whose overload
    /// for a call that returns the handler would also take statements that always throw.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action Run(Action run, Action? of) => run;

    /// <inheritdoc cref="Run(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T> Run<T>(Action run, Action<T>? of) => _ => run();

    /// <inheritdoc cref="Run(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T1, T2> Run<T1, T2>(Action run, Action<T1, T2>? of) => (_, _) => run();

    /// <inheritdoc cref="Run(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<T1, T2, T3> Run<T1, T2, T3>(Action run, Action<T1, T2, T3>? of) => (_, _, _) => run();

    /// <inheritdoc cref="Run(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<TResult> Run<TResult>(Func<TResult> run, Func<TResult>? of) => run;

    /// <inheritdoc cref="Run(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T, TResult> Run<T, TResult>(Func<TResult> run, Func<T, TResult>? of) => _ => run();

    /// <inheritdoc cref="Run(Action, Action)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T1, T2, TResult> Run<T1, T2, TResult>(Func<TResult> run, Func<T1, T2, TResult>? of) => (_, _) => run();

    // 'await' on an event that returns a ValueTask: an async lambda is taken for a Task unless the parameter says otherwise.

    /// <summary><c>@onsave="await SaveAsync()"</c> on a component's event that returns a <see cref="ValueTask"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<ValueTask> Run(Func<ValueTask> run, Func<ValueTask>? of) => run;

    /// <inheritdoc cref="Run(Func{ValueTask}, Func{ValueTask})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T, ValueTask> Run<T>(Func<ValueTask> run, Func<T, ValueTask>? of) => _ => run();

    /// <inheritdoc cref="Run(Func{ValueTask}, Func{ValueTask})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<T1, T2, ValueTask> Run<T1, T2>(Func<ValueTask> run, Func<T1, T2, ValueTask>? of) => (_, _) => run();

    /// <summary>Without <c>@key</c> the items themselves are the keys.</summary>
    public static For<T, T> Each<T>(Func<IReadOnlyList<T>> items, Func<T, Node> render)
        where T : notnull =>
        new(items, static x => x, render, keyIsItem: true);

    public static For<T, T> Each<T>(Func<IReadOnlySignal<IReadOnlyList<T>>> items, Func<T, Node> render)
        where T : notnull =>
        new(() => items().Value, static x => x, render, keyIsItem: true);

    /// <summary>Without <c>@key</c>, over a <see cref="SignalList{T}"/>: see <see cref="Each{T, TKey}(Func{SignalList{T}}, Func{T, TKey}, Func{T, Node})"/>.</summary>
    public static For<T, T> Each<T>(Func<SignalList<T>> items, Func<T, Node> render)
        where T : notnull =>
        For<T, T>.Replaying(items, static x => x, render, null, keyIsItem: true);

    // ---- @bind ----
    // The generator emits Bind, BindCheckbox, BindRadio, BindSelect, BindMultiple, BindDate, BindTime, BindMonth,
    // BindWeek, BindFile or BindText by element, with a BindOptions when the element has @bind:event, @bind:after or
    // @bind:debounce; overload resolution picks by the bound expression's type. A Signal<string|bool> or
    // Field<string|bool> without options keeps the Html binder it had, so existing templates behave as they did;
    // anything else goes to the Binding class. A value attribute (radio buttons, checkbox lists) is text, read
    // through a function because it may change, and parsed in the invariant culture.

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Signal<string> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Signal<bool> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Field<string> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Field<bool> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<string> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<bool> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<int> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<long> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<double> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<decimal> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] Bind(Model<DateTime> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    /// <summary><c>@bind</c> on a checkbox: a <c>bool</c>, or a list that the checkbox's <c>value</c> is in or not.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Signal<bool> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Field<bool> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<bool> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Signal<bool> signal, Func<string> value) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Field<bool> field, Func<string> value) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<bool> model, Func<string> value, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<IReadOnlyList<string>> list, Func<string> value, BindOptions? options = null) =>
        Binding.InText(list, value, Binding.ParseString, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<IReadOnlyList<int>> list, Func<string> value, BindOptions? options = null) =>
        Binding.InText(list, value, Binding.ParseInt, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<IReadOnlyList<long>> list, Func<string> value, BindOptions? options = null) =>
        Binding.InText(list, value, Binding.ParseLong, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<IReadOnlyList<double>> list, Func<string> value, BindOptions? options = null) =>
        Binding.InText(list, value, Binding.ParseDouble, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<IReadOnlyList<decimal>> list, Func<string> value, BindOptions? options = null) =>
        Binding.InText(list, value, Binding.ParseDecimal, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox(Model<IReadOnlyList<DateTime>> list, Func<string> value, BindOptions? options = null) =>
        Binding.InText(list, value, ValueText.TryParseDateTime, options);

    /// <summary><c>@bind</c> on a radio button: checked while the model, as text, is the button's <c>value</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Signal<string> signal, Func<string> value) =>
        Html.BindRadio(signal, value);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<string> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => v ?? string.Empty, Binding.ParseString, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<bool> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => v ? "true" : "false", Binding.ParseBool, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<int> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => Str(v)!, Binding.ParseInt, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<long> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => Str(v)!, Binding.ParseLong, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<double> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => Str(v)!, Binding.ParseDouble, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<decimal> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => Str(v)!, Binding.ParseDecimal, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio(Model<DateTime> model, Func<string> value, BindOptions? options = null) =>
        Binding.RadioText(model, value, static v => ValueText.FormatDateTime(v), ValueText.TryParseDateTime, options);

    /// <summary><c>@bind</c> on a <c>&lt;select&gt;</c>: like <c>Bind</c>, and a <c>bool</c> as <c>"true"</c> or <c>"false"</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Signal<string> signal)
    {
        // Html.Bind doesn't bring the browser's select support (it binds inputs in apps without model binding).
        Dom.Renderer.UseBinding();
        return Binding.WithDefaultOption(Html.Bind(signal), value => signal.Value = value);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Field<string> field)
    {
        Dom.Renderer.UseBinding();
        return Binding.WithDefaultOption(Html.Bind(field), value => field.Value = value);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<string> model, BindOptions? options = null) =>
        Binding.BindSelect(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<int> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<long> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<double> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<decimal> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<DateTime> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect(Model<bool> model, BindOptions? options = null) =>
        Binding.BindSelect(model, static () => Bools, static b => b ? "true" : "false", options);

    private static readonly bool[] Bools = { false, true };

    /// <summary><c>@bind</c> on <c>&lt;input type="date"&gt;</c>: a string keeps the input's own text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindDate(Signal<string> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindDate(Field<string> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindDate(Model<string> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindDate(Model<DateTime> model, BindOptions? options = null) =>
        Binding.BindDate(model, options);

    /// <summary><c>@bind</c> on <c>&lt;input type="time"&gt;</c>: a string keeps the input's own text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindTime(Signal<string> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindTime(Field<string> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindTime(Model<string> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindTime(Model<TimeSpan> model, BindOptions? options = null) =>
        Binding.BindTime(model, options);

#if NET6_0_OR_GREATER
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindDate(Model<DateOnly> model, BindOptions? options = null) =>
        Binding.BindDate(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindTime(Model<TimeOnly> model, BindOptions? options = null) =>
        Binding.BindTime(model, options);
#endif

    /// <summary><c>@bind</c> on <c>&lt;input type="month"&gt;</c>: a string keeps the input's own text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMonth(Signal<string> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMonth(Field<string> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMonth(Model<string> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMonth(Model<DateTime> model, BindOptions? options = null) =>
        Binding.BindMonth(model, options);

    /// <summary><c>@bind</c> on <c>&lt;input type="week"&gt;</c>: a string keeps the input's own text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindWeek(Signal<string> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindWeek(Field<string> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindWeek(Model<string> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindWeek(Model<DateTime> model, BindOptions? options = null) =>
        Binding.BindWeek(model, options);

    /// <summary>
    /// <c>@bind</c> on <c>&lt;input type="file"&gt;</c> to a string: the input's value (the browser gives the first
    /// file's name, after a made-up folder: <c>C:\fakepath\name</c>), as without model binding.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFile(Signal<string> signal) =>
        Html.Bind(signal);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFile(Field<string> field) =>
        Html.Bind(field);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFile(Model<string> model, BindOptions? options = null) =>
        Binding.Bind(model, options);

    /// <summary><c>@bind</c> on <c>&lt;input type="file"&gt;</c>: the file picked, or null.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFile(Model<BrowserFile?> model, BindOptions? options = null) =>
        Binding.BindFile(model, options);

    /// <summary><c>@bind</c> on <c>&lt;input type="file"&gt;</c> to a list: the files picked (the input gets <c>multiple</c>).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFile(Model<IReadOnlyList<BrowserFile>> model, BindOptions? options = null) =>
        Binding.BindFile(model, options);

    /// <summary><c>@bind</c> on a <c>contenteditable</c> element: its text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindText(Model<string> model, BindOptions? options = null) =>
        Binding.BindText(model, options);

    /// <summary><c>@bind</c> on <c>&lt;select multiple&gt;</c>: a list of strings, numbers or dates.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple(Model<IReadOnlyList<string>> list, BindOptions? options = null) =>
        Binding.BindMultiple(list, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple(Model<IReadOnlyList<int>> list, BindOptions? options = null) =>
        Binding.BindMultiple(list, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple(Model<IReadOnlyList<long>> list, BindOptions? options = null) =>
        Binding.BindMultiple(list, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple(Model<IReadOnlyList<double>> list, BindOptions? options = null) =>
        Binding.BindMultiple(list, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple(Model<IReadOnlyList<decimal>> list, BindOptions? options = null) =>
        Binding.BindMultiple(list, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple(Model<IReadOnlyList<DateTime>> list, BindOptions? options = null) =>
        Binding.BindMultiple(list, options);

    // ---- @bind:format and @bind:culture, on text inputs and textareas ----

    /// <summary><c>@bind</c> with <c>@bind:format</c> or <c>@bind:culture</c>: a number or date in that format and culture.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFormatted(Model<int> model, string? format, IFormatProvider? culture, BindOptions? options = null) =>
        Binding.BindFormatted(model, format, culture, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFormatted(Model<long> model, string? format, IFormatProvider? culture, BindOptions? options = null) =>
        Binding.BindFormatted(model, format, culture, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFormatted(Model<double> model, string? format, IFormatProvider? culture, BindOptions? options = null) =>
        Binding.BindFormatted(model, format, culture, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFormatted(Model<decimal> model, string? format, IFormatProvider? culture, BindOptions? options = null) =>
        Binding.BindFormatted(model, format, culture, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindFormatted(Model<DateTime> model, string? format, IFormatProvider? culture, BindOptions? options = null) =>
        Binding.BindFormatted(model, format, culture, options);

    // ---- enums, by member name: the text value="@Color.Red" writes ----
    // Generic methods don't infer T through Model<T>'s conversions from Signal<T> and Field<T>, so each binder has
    // an overload for each. The Enum constraint keeps them out of the way of the string and number overloads above.

    /// <summary><c>@bind</c> on a <c>&lt;select&gt;</c> of an enum.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect<T>(Signal<T> signal, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.BindSelect<T>(signal, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect<T>(Field<T> field, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.BindSelect<T>(field, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindSelect<T>(Model<T> model, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.BindSelect(model, options);

    /// <summary><c>@bind</c> on a <c>&lt;select multiple&gt;</c> of an enum.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple<T>(Signal<IReadOnlyList<T>> signal, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.BindMultiple<T>(signal, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple<T>(Field<IReadOnlyList<T>> field, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.BindMultiple<T>(field, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindMultiple<T>(Model<IReadOnlyList<T>> list, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.BindMultiple(list, options);

    /// <summary><c>@bind</c> on a radio button of an enum: checked while the model's name is the button's <c>value</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio<T>(Signal<T> signal, Func<string> value, BindOptions? options = null)
        where T : struct, Enum =>
        BindRadio((Model<T>)signal, value, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio<T>(Field<T> field, Func<string> value, BindOptions? options = null)
        where T : struct, Enum =>
        BindRadio((Model<T>)field, value, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindRadio<T>(Model<T> model, Func<string> value, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.RadioText(model, value, static v => v.ToString(), Binding.ParseEnum, options);

    /// <summary><c>@bind</c> on a checkbox with a <c>value</c>, of a list of an enum.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox<T>(Signal<IReadOnlyList<T>> signal, Func<string> value, BindOptions? options = null)
        where T : struct, Enum =>
        BindCheckbox((Model<IReadOnlyList<T>>)signal, value, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox<T>(Field<IReadOnlyList<T>> field, Func<string> value, BindOptions? options = null)
        where T : struct, Enum =>
        BindCheckbox((Model<IReadOnlyList<T>>)field, value, options);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Content[] BindCheckbox<T>(Model<IReadOnlyList<T>> list, Func<string> value, BindOptions? options = null)
        where T : struct, Enum =>
        Binding.InText(list, value, Binding.ParseEnum, options);

    // ---- @bind on any assignable expression ----

    /// <summary>
    /// <c>@bind="form.Name"</c>, with model binding on: a model that reads the expression and assigns it. The
    /// generator emits <c>Assign(() =&gt; expr, v =&gt; expr = v)</c>; <typeparamref name="T"/> comes from the getter.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Model<T> Assign<T>(Func<T> get, Action<T> set) => new(get, set);

    /// <summary>
    /// <c>@bind-Value="name"</c> on a generic tag that infers its type arguments from a
    /// <see cref="Model{T}"/> property: C# infers nothing through the implicit conversions to <see cref="Model{T}"/>,
    /// so the generator passes a signal, form field or model through <c>ModelOf(name)</c>, which has its type.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Model<T> ModelOf<T>(Model<T> model) => model;

    /// <inheritdoc cref="ModelOf{T}(Model{T})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Model<T> ModelOf<T>(Signal<T> signal) => signal;

    /// <inheritdoc cref="ModelOf{T}(Model{T})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Model<T> ModelOf<T>(Field<T> field) => field;

    // ---- @bind:after ----
    // Code to run that is a call, @bind:after="Save(item)", goes to AfterCall: only the call's type tells whether it
    // returns the handler, as for Handler above. Not overloads of After, which a lambda that only throws would then fit twice.

    /// <summary><c>@bind:after="Save(item)"</c>: the call runs after each write, and its result is dropped.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action AfterCall(Action after) => after;

    /// <summary><c>@bind:after="SaveAsync(item)"</c>: as <see cref="After(Func{System.Threading.Tasks.Task})"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action AfterCall(Func<System.Threading.Tasks.Task> after) => After(after);

    /// <summary><c>@bind:after="MakeAfter(item)"</c>: the call runs now, and what it returns after each write.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action AfterCall(Func<Action> make) => make();

    /// <inheritdoc cref="AfterCall(Func{Action})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action AfterCall(Func<Func<System.Threading.Tasks.Task>> make) => After(make());

    /// <inheritdoc cref="Handler(Func{Delegate})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete(NotAHandler, error: true)]
    public static Action AfterCall(Func<Delegate> make) => throw new NotSupportedException(NotAHandler);

    /// <summary><c>@bind:after</c> with a method or lambda that returns nothing: run as it is.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action After(Action after) => after;

    /// <summary>
    /// <c>@bind:after</c> with an async method or lambda: started after the write; a failure goes to the nearest
    /// <see cref="ErrorBoundary"/>, as with <see cref="BindOptions.AfterAsync"/>. Kept out of <see cref="BindOptions"/>'s
    /// initializer so the generator can emit one form for both kinds of method.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action After(Func<System.Threading.Tasks.Task> after) =>
        after is null ? throw new ArgumentNullException(nameof(after)) : () => AsyncAfter.Start(after);
}
