using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Terse builder functions. Import with <c>using static NetWasm.UI.Html;</c> so component code reads
/// like markup: <c>Div(Class("card"), H1("Title"), Button("Go", OnClick(_ => ...)))</c>.
/// </summary>
public static class Html
{
    // ---- elements ----

    public static Element El(string tag, params Content[] content) => new(tag, content);

    /// <summary>
    /// An SVG element: <c>SvgEl("svg", Attr("viewBox", "0 0 10 10"), SvgEl("circle", Attr("r", "4")))</c>.
    /// Use it for the <c>svg</c> element and everything inside it; an element made with <see cref="El"/> is an
    /// HTML element, which the browser does not draw inside an <c>svg</c>.
    /// </summary>
    public static Element SvgEl(string tag, params Content[] content) => new(tag, svg: true, content);

    public static Element Div(params Content[] content) => new("div", content);
    public static Element Span(params Content[] content) => new("span", content);
    public static Element P(params Content[] content) => new("p", content);
    public static Element H1(params Content[] content) => new("h1", content);
    public static Element H2(params Content[] content) => new("h2", content);
    public static Element H3(params Content[] content) => new("h3", content);
    public static Element Ul(params Content[] content) => new("ul", content);
    public static Element Ol(params Content[] content) => new("ol", content);
    public static Element Li(params Content[] content) => new("li", content);
    public static Element Button(params Content[] content) => new("button", content);
    public static Element Input(params Content[] content) => new("input", content);
    public static Element Label(params Content[] content) => new("label", content);
    public static Element Form(params Content[] content) => new("form", content);
    public static Element Section(params Content[] content) => new("section", content);
    public static Element Header(params Content[] content) => new("header", content);
    public static Element Footer(params Content[] content) => new("footer", content);
    public static Element Main(params Content[] content) => new("main", content);
    public static Element Nav(params Content[] content) => new("nav", content);
    public static Element A(params Content[] content) => new("a", content);
    public static Element Strong(params Content[] content) => new("strong", content);
    public static Element Em(params Content[] content) => new("em", content);
    public static Element Small(params Content[] content) => new("small", content);
    public static Element Table(params Content[] content) => new("table", content);
    public static Element Thead(params Content[] content) => new("thead", content);
    public static Element Tbody(params Content[] content) => new("tbody", content);
    public static Element Tr(params Content[] content) => new("tr", content);
    public static Element Th(params Content[] content) => new("th", content);
    public static Element Td(params Content[] content) => new("td", content);
    public static Element Select(params Content[] content) => new("select", content);
    public static Element Option(params Content[] content) => new("option", content);
    public static Element Textarea(params Content[] content) => new("textarea", content);
    public static Element Pre(params Content[] content) => new("pre", content);
    public static Element Code(params Content[] content) => new("code", content);
    public static Element Img(params Content[] content) => new("img", content);
    public static Element Br() => new("br");
    public static Element Hr() => new("hr");

    // ---- text ----

    public static TextNode Text(string text) => new(text);

    /// <summary>Reactive text: re-evaluated whenever a signal read inside <paramref name="text"/> changes.</summary>
    public static TextNode Text(Func<string?> text) => new(text);

    /// <summary>Reactive text from any value, formatted with the invariant culture.</summary>
    public static TextNode Text<T>(Func<T> value) => new(() => Format(value()));

    public static TextNode Text<T>(IReadOnlySignal<T> signal) => new(() => Format(signal.Value));

    private static string Format<T>(T value) => TemplateRuntime.Str(value) ?? string.Empty;

    // ---- attributes ----

    public static Attr Attr(string name, string value) => UI.Attr.Static(name, value);
    public static Attr Attr(string name, Func<string?> value) => UI.Attr.Dynamic(name, value);
    public static Attr Class(string value) => UI.Attr.Static("class", value);
    public static Attr Class(Func<string?> value) => UI.Attr.Dynamic("class", value);
    public static Attr Id(string value) => UI.Attr.Static("id", value);
    public static Attr Type(string value) => UI.Attr.Static("type", value);
    public static Attr Href(string value) => UI.Attr.Static("href", value);
    public static Attr Src(string value) => UI.Attr.Static("src", value);

    /// <summary>
    /// The address of one of the app's files, from the app's root: <c>Img(Src(Asset("images/logo.svg")))</c> is
    /// <c>/images/logo.svg</c>, or <c>/shop/images/logo.svg</c> in an app served under <c>/shop/</c>. If the project lists the
    /// file or its folder as <c>NetWasmUIVersionedFile</c>, it is the address in the running version's folder, which
    /// browsers may keep. A page (<c>.html</c>) keeps its plain address. Templates write it as
    /// <c>src="~/images/logo.svg"</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app has not started: call it in a component's <c>Build</c>.</exception>
    /// <param name="path">The file's path from the app's root, as in a URL. A <c>~/</c> or <c>/</c> before it changes nothing.</param>
    public static string Asset(string path) => Renderer.AssetHost.Asset(path ?? throw new ArgumentNullException(nameof(path)));

    public static Attr Alt(string value) => UI.Attr.Static("alt", value);
    public static Attr Placeholder(string value) => UI.Attr.Static("placeholder", value);
    public static Attr Title(string value) => UI.Attr.Static("title", value);
    public static Attr Style(string value) => UI.Attr.Static("style", value);
    public static Attr Style(Func<string?> value) => UI.Attr.Dynamic("style", value);
    public static Attr Disabled(Func<bool> value) => UI.Attr.Toggle("disabled", value);
    public static Attr Disabled(bool value = true) => UI.Attr.Toggle("disabled", () => value);
    public static Attr Autofocus() => UI.Attr.Static("autofocus", string.Empty);

    /// <summary>Sets the <c>value</c> property (not attribute) so it tracks the signal after user edits.</summary>
    public static Attr Value(Func<string> value) => UI.Attr.Property("value", value);
    public static Attr Value(string value) => UI.Attr.Property("value", () => value);
    public static Attr Checked(Func<bool> value) => UI.Attr.BoolProperty("checked", value);

    // ---- events ----

    public static Listener On(string eventName, Action<DomEvent> handler, ListenerFlags flags = ListenerFlags.None) =>
        new(eventName, handler, flags);

    public static Listener On(string eventName, Action handler, ListenerFlags flags = ListenerFlags.None) =>
        new(eventName, handler, flags);

    /// <summary>
    /// A listener that prevents the default action only for the keys in <paramref name="keys"/>, with
    /// <see cref="ListenerFlags.PreventDefaultKeys"/> in <paramref name="flags"/>:
    /// <c>On("keydown", OnKey, ListenerFlags.PreventDefaultKeys, "ArrowUp ArrowDown Home End")</c> keeps the page from
    /// scrolling on the keys the handler handles, and leaves Tab, typing and shortcuts alone. See
    /// <see cref="ListenerFlags.PreventDefaultKeys"/> for modifiers, repeats and input methods.
    /// </summary>
    public static Listener On(string eventName, Action<DomEvent> handler, ListenerFlags flags, string keys) =>
        new(eventName, handler, flags, keys);

    /// <summary>Like <see cref="On(string, Action{DomEvent}, ListenerFlags, string)"/>, without the event data.</summary>
    public static Listener On(string eventName, Action handler, ListenerFlags flags, string keys) =>
        new(eventName, handler, flags, keys);

    public static Listener OnClick(Action<DomEvent> handler) => new("click", handler);
    public static Listener OnClick(Action handler) => new("click", handler);
    public static Listener OnInput(Action<DomEvent> handler) => new("input", handler);
    public static Listener OnChange(Action<DomEvent> handler) => new("change", handler);
    public static Listener OnKeyDown(Action<DomEvent> handler) => new("keydown", handler);
    public static Listener OnSubmit(Action<DomEvent> handler) => new("submit", handler, ListenerFlags.PreventDefault);
    public static Listener OnDblClick(Action<DomEvent> handler) => new("dblclick", handler);
    public static Listener OnBlur(Action<DomEvent> handler) => new("blur", handler);

    // ---- two-way binding ----

    /// <summary>Two-way binds a text input to a string signal.</summary>
    public static Content[] Bind(Signal<string> signal) => new Content[]
    {
        Value(() => signal.Value),
        OnInput(e => signal.Value = e.Value),
    };

    /// <summary>Two-way binds a checkbox to a bool signal.</summary>
    public static Content[] Bind(Signal<bool> signal) => new Content[]
    {
        Type("checkbox"),
        Checked(() => signal.Value),
        OnChange(e => signal.Value = e.Checked),
    };

    /// <summary>
    /// Two-way binds a radio button to a string signal: the button is checked while the signal equals
    /// <paramref name="value"/>, and selecting it sets the signal to <paramref name="value"/>. Set the button's own
    /// <c>type</c>, <c>name</c> and <c>value</c> as usual; give every button of a group the same signal and name.
    /// In a .nwui template, <c>@bind</c> on <c>&lt;input type="radio"&gt;</c> calls this with the <c>value</c> attribute.
    /// </summary>
    public static Content[] BindRadio(Signal<string> signal, string value) => BindRadio(signal, () => value);

    /// <summary>
    /// Like <see cref="BindRadio(Signal{string}, string)"/>, for a button whose value can change; the getter is read
    /// when the checked state is computed and when the button is selected.
    /// </summary>
    public static Content[] BindRadio(Signal<string> signal, Func<string> value) => new Content[]
    {
        Checked(() => signal.Value == value()),
        OnChange(e =>
        {
            if (e.Checked)
            {
                signal.Value = value();
            }
        }),
    };

    /// <summary>
    /// Two-way binds a text input to a form field: sets <c>id</c>, marks the field touched on blur, and sets
    /// <c>aria-invalid</c> and <c>aria-describedby</c> (pointing at <see cref="FieldError"/>) while an error shows.
    /// </summary>
    public static Content[] Bind(Field<string> field)
    {
        var content = FieldBinding(field, 2);
        content[1] = Value(() => field.Value ?? string.Empty);
        content[2] = OnInput(e => field.Value = e.Value);
        return content;
    }

    /// <summary>Two-way binds a checkbox to a form field, with the same accessibility attributes as the text overload.</summary>
    public static Content[] Bind(Field<bool> field)
    {
        var content = FieldBinding(field, 3);
        content[1] = Type("checkbox");
        content[2] = Checked(() => field.Value);
        content[3] = OnChange(e =>
        {
            field.Value = e.Checked;
            field.MarkTouched();
        });
        return content;
    }

    /// <summary>
    /// The error message element for <paramref name="field"/>: <c>&lt;span id="{ErrorId}" class="field-error"&gt;</c>,
    /// empty until the error should show. Announced politely by screen readers.
    /// </summary>
    public static Element FieldError(FormField field) => new(
        "span",
        Id(field.ErrorId),
        Class("field-error"),
        Attr("aria-live", "polite"),
        Text(() => field.ShownError));

    /// <summary>
    /// What <see cref="Bind(Field{string})"/> adds besides the value, for controls it does not cover: a number input
    /// bound to a <c>Field&lt;int&gt;</c>, a <c>&lt;select&gt;</c> of enum values, the input of a custom component. Sets
    /// <c>id</c>, marks the field touched on blur, sets <c>aria-invalid</c> and <c>aria-describedby</c> while an error
    /// shows, and makes the element the one <see cref="Form.Submit(System.Action)"/> focuses when the field is the first
    /// invalid one. Bind the value yourself:
    /// <code>
    /// Input(Type("number"), Value(() => age.Value.ToString()),
    ///       OnInput(e => age.Value = int.TryParse(e.Value, out var n) ? n : 0), Spread(FieldAttributes(age)))
    /// </code>
    /// In a .nwui template: <c>@attributes="FieldAttributes(age)"</c>. Unlike <c>@bind</c> on a checkbox, this marks the
    /// field touched on blur only; call <see cref="FormField.MarkTouched"/> in the change handler of a control that
    /// changes without moving focus to show its error right away.
    /// </summary>
    public static Content[] FieldAttributes(FormField field) => FieldBinding(field, 0);

    // The id first, then the value binding, then touched on blur and the aria attributes.
    internal static Content[] FieldBinding(FormField field, Content[] binding)
    {
        var content = FieldBinding(field, binding.Length);
        binding.CopyTo(content, 1);
        return content;
    }

    // The id first, then `binding` slots (1..binding) the caller fills with the value binding, then touched on blur and
    // the aria attributes. One array, filled in place: no params array to copy from.
    private static Content[] FieldBinding(FormField field, int binding)
    {
        var content = new Content[binding + 3];
        content[0] = Id(field.Id);
        content[binding + 1] = OnBlur(_ => field.MarkTouched());
        content[binding + 2] = FieldAria(field);
        return content;
    }

    private static Attr FieldAria(FormField field) => UI.Attr.Custom(e =>
    {
        field.ElementId = e.Id;
        _ = new AttrBinding(e.Id, "aria-invalid", () => field.ShowError ? "true" : null);
        _ = new AttrBinding(e.Id, "aria-describedby", () => field.ShowError ? field.ErrorId : null);
    });

    // ---- control flow ----

    /// <summary>
    /// Shows the component <paramref name="component"/> returns, and builds a new one when it returns a different
    /// factory (Vue's <c>&lt;component :is&gt;</c>). Null shows nothing. <paramref name="attributes"/> (classes,
    /// handlers and other attributes) are added to the component's <see cref="Component.Attributes"/>; set its own
    /// properties inside the factory.
    /// <code>
    /// DynamicComponent(() =&gt; editing.Value ? Editor : Viewer, Class("panel"))
    /// Component Editor() =&gt; new Editor { Doc = doc };
    /// </code>
    /// </summary>
    /// <remarks>
    /// Factories are compared with delegate equality (same method, same target), so method groups and lambdas that
    /// capture nothing or only <c>this</c> rebuild only when the choice changes. The old component is disposed, with
    /// its state, before the new one is built.
    /// </remarks>
    public static Fragment DynamicComponent(Func<Func<Component>?> component, params Content[] attributes) =>
        new DynamicRegion(component, attributes);

    public static Show When(Func<bool> condition, Func<Node> render, Func<Node>? otherwise = null) =>
        new(condition, render, otherwise);

    /// <summary>Renders <paramref name="content"/>, or <paramref name="fallback"/> once something inside it throws.</summary>
    public static ErrorBoundary ErrorBoundary(Func<Node> content, Func<BoundaryError, Node> fallback) =>
        new(content, fallback);

    /// <summary>Renders <paramref name="fallback"/> until the resources created inside <paramref name="content"/> have loaded.</summary>
    public static Suspense Suspense(Func<Node> content, Func<Node> fallback) =>
        new(content, fallback);

    /// <summary>
    /// Content whose code a build with code splitting (<c>NetWasmCodeSplitting</c>) moves into the piece
    /// <paramref name="piece"/>, fetched the first time it's shown. Chain <see cref="NetWasm.UI.Lazy.Fallback"/> for
    /// what to show meanwhile. Without code splitting, <paramref name="body"/> builds the content at once.
    /// </summary>
    /// <param name="piece">
    /// The piece's name: a string constant of 1 to 64 lowercase letters, digits and hyphens, starting with a letter or
    /// digit; another name throws <see cref="ArgumentException"/>. Calls with the same name share one piece.
    /// </param>
    /// <param name="body">
    /// Builds the content: a lambda written at the call. A method group, a name that isn't a constant or a lambda the
    /// call also stores elsewhere keeps the code in the main module, and the build warns <c>NW1022</c>.
    /// </param>
#if NETWASM
    [NetWasm.Splitting.LazyLoadForwarder(nameof(piece), nameof(body))]
#endif
    public static Lazy Lazy(string piece, Func<Node> body) => new(piece, body);

    /// <summary>
    /// A route page whose code a build with code splitting moves into the piece <paramref name="piece"/>:
    /// <c>Route("/reports", LazyPage("reports", p =&gt; new ReportsPage().Render()))</c>. It renders into a
    /// <c>&lt;div&gt;</c> of its own. The rules for <paramref name="piece"/> and <paramref name="body"/> are those of
    /// <see cref="Lazy(string, Func{Node})"/>.
    /// </summary>
#if NETWASM
    [NetWasm.Splitting.LazyLoadForwarder(nameof(piece), nameof(body))]
#endif
    public static LazyPage LazyPage(string piece, Func<Routing.RouteParams, Node> body) => new(piece, body);

    /// <summary>
    /// Starts fetching <paramref name="piece"/> without building anything, for example before a navigation. Completes
    /// once it's loaded; at once when it's loaded already or the build doesn't split. A failed load throws, and leaves
    /// the piece unloaded. A name outside the rule for <see cref="Lazy(string, Func{Node})"/> throws
    /// <see cref="ArgumentException"/>, and a name the build has no piece for fails the load.
    /// </summary>
    public static Task PreloadLazy(string piece) => LazyLoading.Preload(LazyLoading.CheckName(piece));

    /// <summary>
    /// Preloads <paramref name="piece"/> when the pointer moves over the element this is in, or the element gets focus:
    /// <c>NavLink("/reports", "active", PreloadLazyOn("reports"), "Reports")</c>. It tries once per element: a failed
    /// preload is ignored, and opening the view loads the piece again and reports the error there.
    /// </summary>
    public static Fragment PreloadLazyOn(string piece) => new LazyPreloadOn(piece);

    public static For<T, TKey> Each<T, TKey>(Func<IReadOnlyList<T>> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        new(items, key, render);

    public static For<T, TKey> Each<T, TKey>(IReadOnlySignal<IReadOnlyList<T>> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        new(() => items.Value, key, render);

    /// <summary>
    /// Over a <see cref="SignalList{T}"/>: its changes are applied to their rows one at a time (an insert builds one
    /// row, a removal disposes one, a move moves one), instead of a diff of every key.
    /// </summary>
    public static For<T, TKey> Each<T, TKey>(Func<SignalList<T>> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        For<T, TKey>.Replaying(items, key, render, null, keyIsItem: false);

    /// <inheritdoc cref="Each{T, TKey}(Func{SignalList{T}}, Func{T, TKey}, Func{T, Node})"/>
    public static For<T, TKey> Each<T, TKey>(SignalList<T> items, Func<T, TKey> key, Func<T, Node> render)
        where TKey : notnull =>
        For<T, TKey>.Replaying(() => items, key, render, null, keyIsItem: false);

    // ---- context & lifecycle ----

    /// <summary>Provides <paramref name="value"/> to everything built after this call in the current component and its descendants.</summary>
    public static void Provide<T>(Context<T> context, T value) => context.Provide(value);

    /// <summary>Builds <paramref name="render"/> in a child scope where <paramref name="context"/> is <paramref name="value"/>.</summary>
    public static Node Provide<T>(Context<T> context, T value, Func<Node> render)
    {
        var scope = new Scope();
        scope.SetContext(context, value);
        return scope.Run(render);
    }

    /// <summary>
    /// Provides the current value of <paramref name="value"/> to everything built after this call in the current
    /// component and its descendants, so the provider can replace the value itself later. A <c>Use</c> in reactive
    /// code follows the signal; see <see cref="Context{T}.Provide(IReadOnlySignal{T})"/>.
    /// </summary>
    public static void Provide<T>(Context<T> context, IReadOnlySignal<T> value) => context.Provide(value);

    /// <summary>
    /// The nearest provided value of <paramref name="context"/>. Call while building, or inside an effect, reactive
    /// lambda or event handler created while building.
    /// </summary>
    public static T Use<T>(Context<T> context) => context.Use();

    /// <summary>
    /// Like <see cref="Use{T}"/>, but returns whether an ancestor provided a value instead of throwing (like
    /// <see cref="TryInject{T}"/>). When nothing was provided, <paramref name="value"/> is the context's default, or
    /// <c>default(T)</c>.
    /// </summary>
    public static bool TryUse<T>(Context<T> context, out T value) => context.TryUse(out value);

    /// <summary>
    /// Makes <paramref name="services"/> available to everything built after this call in the current component
    /// and its descendants. Overrides services of the same type provided further up.
    /// </summary>
    public static void Provide(Services services)
    {
        var scope = Scope.Current ?? throw new InvalidOperationException(
            "Provide(services) must be called while building a component (there is no current scope).");
        services.ApplyTo(scope);
    }

    /// <summary>Builds <paramref name="render"/> in a child scope where <paramref name="services"/> are available.</summary>
    public static Node Provide(Services services, Func<Node> render)
    {
        var scope = new Scope();
        services.ApplyTo(scope);
        return scope.Run(render);
    }

    /// <summary>
    /// The nearest <typeparamref name="T"/> service (see <see cref="Services"/>). Call while building, or inside an
    /// effect, reactive lambda or event handler created while building; each looks from the scope it belongs to.
    /// </summary>
    public static T Inject<T>()
    {
        if (Services.TryResolve<T>(out var value))
        {
            return value;
        }

        throw new InvalidOperationException(
            "No service of the requested type is registered. Register it with Services.Add/AddLazy (passed to BrowserApp.Start or Provide) " +
            "and call Inject while building a component, in an effect or in an event handler.");
    }

    /// <summary>Like <see cref="Inject{T}"/>, but returns false instead of throwing when no <typeparamref name="T"/> service is registered.</summary>
    public static bool TryInject<T>(out T value) => Services.TryResolve(out value);

    /// <summary>Runs after this component's DOM has been applied by the host. See <see cref="Lifecycle.OnMount"/>.</summary>
    public static void OnMount(Action callback) => Lifecycle.OnMount(callback);

    /// <summary>
    /// Runs each time the kept page or content this is in is shown, the first time included (see
    /// <see cref="Routing.Route.KeepAlive"/>), and once, as <see cref="OnMount"/>, anywhere else. What it starts (a
    /// timer, an effect, a document listener) is stopped when the page is put aside.
    /// </summary>
    public static void OnActivated(Action callback) => KeptContent.OnActivated(_ => callback());

    /// <summary>
    /// As <see cref="OnActivated(Action)"/>, telling the callback whether the page or content comes back (true) or is
    /// shown for the first time (false). To load data again on each return, and not twice on the first visit:
    /// <code>OnActivated(returning => { if (returning) orders.Refetch(); });</code>
    /// </summary>
    public static void OnActivated(Action<bool> callback) => KeptContent.OnActivated(callback);

    /// <summary>
    /// Asks <paramref name="stale"/> each time the kept page or content this is in is about to be shown again. When it
    /// returns true, the kept one is disposed and a new one is built, as on a first visit. Never asked anywhere else.
    /// <code>
    /// var loaded = Orders.Version.Peek();
    /// RefreshIf(() => Orders.Version.Peek() != loaded);
    /// </code>
    /// To keep the page and only load its data again, use <see cref="OnActivated(Action{bool})"/>.
    /// </summary>
    public static void RefreshIf(Func<bool> stale) => KeptContent.RefreshIf(stale);

    /// <summary>Runs each time the kept page or content this is in is put aside; never anywhere else, nor when it's disposed.</summary>
    public static void OnDeactivated(Action callback) => KeptContent.OnDeactivated(callback);

    /// <summary>
    /// Shows the content <paramref name="render"/> builds for the current <paramref name="key"/>, and keeps the content of
    /// earlier keys out of the DOM with its state, as <see cref="Routing.Route.KeepAlive"/> does for pages: tabs, or the
    /// steps of a wizard.
    /// </summary>
    /// <param name="key">Which content to show. Reactive.</param>
    /// <param name="render">Builds the content for a key, the first time it's shown.</param>
    /// <param name="max">The most contents put aside. Past it, the one shown longest ago is disposed.</param>
    public static Fragment KeepAlive<TKey>(Func<TKey> key, Func<TKey, Node> render, int max = 10) =>
        new KeptRegion<TKey>(key, render, max);

    /// <summary>Runs when the current component/branch (or effect run) is torn down. See <see cref="Lifecycle.OnCleanup"/>.</summary>
    public static void OnCleanup(Action cleanup) => Lifecycle.OnCleanup(cleanup);

    /// <summary>
    /// Calls <paramref name="changed"/> with the new and the old value each time <paramref name="value"/> gives another
    /// one: <c>Watch(() => Selected, (now, before) => Log(before, now))</c>. Not for the value it starts with; for code
    /// that also runs at the start, or that follows whatever it reads, see <see cref="Effect"/>.
    /// </summary>
    /// <remarks>
    /// Only what <paramref name="value"/> reads is followed. <paramref name="changed"/> runs once per update, as an event
    /// handler does: it may write signals, and an exception goes to the nearest <c>ErrorBoundary</c>. It stops with the
    /// component or branch it was started in; dispose the returned handle to stop it earlier.
    /// </remarks>
    public static IDisposable Watch<T>(Func<T> value, Action<T, T> changed) => new Watcher<T>(value, changed);

    /// <summary>As <see cref="Watch{T}(Func{T}, Action{T, T})"/>, with the new value only.</summary>
    public static IDisposable Watch<T>(Func<T> value, Action<T> changed) => new Watcher<T>(value, (now, _) => changed(now));

    /// <summary>As <see cref="Watch{T}(Func{T}, Action{T, T})"/>, for a signal: <c>Watch(count, (now, before) => …)</c>.</summary>
    public static IDisposable Watch<T>(IReadOnlySignal<T> signal, Action<T, T> changed) => new Watcher<T>(() => signal.Value, changed);

    /// <summary>As <see cref="Watch{T}(IReadOnlySignal{T}, Action{T, T})"/>, with the new value only.</summary>
    public static IDisposable Watch<T>(IReadOnlySignal<T> signal, Action<T> changed) => new Watcher<T>(() => signal.Value, (now, _) => changed(now));

    /// <summary>
    /// Runs <paramref name="tick"/> every <paramref name="milliseconds"/> until the current component/branch
    /// (or effect run) is torn down, or until the returned handle is disposed. Each tick is one batched update;
    /// an exception goes to the nearest <c>ErrorBoundary</c>. Call it while building a component or inside an Effect.
    /// </summary>
    public static IDisposable SetInterval(Action tick, int milliseconds) => Interval.Start(tick, milliseconds);

    /// <summary>
    /// Runs <paramref name="action"/> once, <paramref name="milliseconds"/> from now, as one batched update (like an
    /// event handler; an exception goes to the nearest <c>ErrorBoundary</c>). Dispose the returned handle to cancel it,
    /// for example to restart a hover delay. Started while building a component or inside an Effect, it is cancelled
    /// when the component/branch is torn down or the effect runs again. Started from an event handler or another
    /// timer, it is skipped if that handler's component (or list row) has been removed by the time it fires, not if
    /// only the branch the handler's element is in has; started from <c>OnMount</c>, if the scope that called it has.
    /// </summary>
    public static IDisposable After(int milliseconds, Action action) => OneShotTimer.Start(milliseconds, action);

    // ---- document, window and DOM reads ----

    /// <summary>
    /// Listens for <paramref name="eventName"/> on <c>document</c> (keydown for Escape, pointerdown for "click outside",
    /// focusin…). Built in a component or Effect, or added from <c>OnMount</c>, it is removed with what built it. Added
    /// from an event handler, it is removed when that handler's component (or list row) goes, not with the <c>When</c>
    /// or <c>Show</c> branch its element is in, so a button that hides itself keeps what it adds; dispose the returned
    /// handle to remove it sooner. Added outside all of these, dispose it yourself. With <paramref name="within"/>,
    /// <see cref="DomEvent.Inside"/> tells whether the event happened inside that element. An event that is already being dispatched when the listener is added (the click that opened a
    /// popover) is not delivered to it.
    /// </summary>
    public static IDisposable OnDocument(string eventName, Action<DomEvent> handler, ListenerFlags flags = ListenerFlags.None, Element? within = null) =>
        GlobalListener.Add(GlobalTarget.Document, eventName, handler, flags, null, within);

    /// <summary>
    /// Like <see cref="OnDocument(string, Action{DomEvent}, ListenerFlags, Element?)"/>, preventing the default action
    /// only for the keys in <paramref name="keys"/> (<see cref="ListenerFlags.PreventDefaultKeys"/>):
    /// <c>OnDocument("keydown", OnKey, ListenerFlags.PreventDefaultKeys, within: null, keys: "Ctrl+K Meta+K")</c>.
    /// The keys come after <paramref name="within"/>, so a call that passes <c>null</c> for <c>within</c> means the
    /// same as before this overload.
    /// </summary>
    public static IDisposable OnDocument(string eventName, Action<DomEvent> handler, ListenerFlags flags, Element? within, string keys) =>
        GlobalListener.Add(GlobalTarget.Document, eventName, handler, flags, keys, within);

    /// <summary>Like <see cref="OnDocument(string, Action{DomEvent}, ListenerFlags, Element?)"/>, on <c>window</c> (resize, scroll, blur…).</summary>
    public static IDisposable OnWindow(string eventName, Action<DomEvent> handler, ListenerFlags flags = ListenerFlags.None, Element? within = null) =>
        GlobalListener.Add(GlobalTarget.Window, eventName, handler, flags, null, within);

    /// <summary>Like <see cref="OnDocument(string, Action{DomEvent}, ListenerFlags, Element?, string)"/>, on <c>window</c>.</summary>
    public static IDisposable OnWindow(string eventName, Action<DomEvent> handler, ListenerFlags flags, Element? within, string keys) =>
        GlobalListener.Add(GlobalTarget.Window, eventName, handler, flags, keys, within);

    /// <summary>
    /// Scrolls the page to <paramref name="left"/>, <paramref name="top"/> (<c>window.scrollTo</c>), at once, in order
    /// with the other DOM updates, as <see cref="Element.ScrollTo"/> does for an element. Both axes are set; to move one
    /// and keep the other, use <see cref="ScrollWindowBy"/> with 0 for the one to keep.
    /// </summary>
    public static void ScrollWindowTo(double left, double top) => Renderer.ScrollTo(0, relative: false, left, top);

    /// <summary>
    /// Scrolls the page by <paramref name="x"/>, <paramref name="y"/> from where it is (<c>window.scrollBy</c>), at
    /// once, in order with the other DOM updates: to keep content still when something above it changes size.
    /// </summary>
    public static void ScrollWindowBy(double x, double y) => Renderer.ScrollTo(0, relative: true, x, y);

    /// <summary>
    /// Calls <paramref name="handler"/> with the element's new <see cref="Element.GetRect"/> whenever its size changes
    /// (a <c>ResizeObserver</c>), including once after it is first laid out. The rect is measured once per observation,
    /// before any handler runs: with several handlers on one element, all get the same one, whatever an earlier handler
    /// changed since (call <see cref="Element.GetRect"/> for the size at that moment). Owned like <see cref="OnDocument(string, Action{DomEvent}, ListenerFlags, Element?)"/>.
    /// </summary>
    public static IDisposable OnResize(Element element, Action<Rect> handler) => GlobalListener.Resize(element, handler);

    /// <summary>
    /// Calls <paramref name="handler"/> after the form of <paramref name="control"/> was reset, by a
    /// <c>&lt;button type="reset"&gt;</c> or <c>form.reset()</c>. The browser puts its own inputs back to their initial
    /// values, but doesn't tell a control that keeps its value in a signal: <c>OnFormReset(root, () => value.Value = initial)</c>.
    /// </summary>
    /// <remarks>
    /// <paramref name="control"/> is a form control, also one tied to its form with the <c>form</c> attribute, or any
    /// element inside the form, which is looked up at each reset. The handler runs once the browser has reset its own
    /// controls, and not when a listener prevented the reset. Owned like
    /// <see cref="OnDocument(string, Action{DomEvent}, ListenerFlags, Element?)"/>. It never runs on a server.
    /// </remarks>
    public static IDisposable OnFormReset(Element control, Action handler) => GlobalListener.FormReset(control, handler);

    /// <summary>
    /// The node id of the focused element (compare with <see cref="Node.Id"/>), or 0. Same rules as
    /// <see cref="Element.GetRect"/>: call from <c>OnMount</c> or an event handler.
    /// </summary>
    public static int ActiveElementId() => Renderer.Queries().ActiveElementId();

    /// <summary>
    /// Moves keyboard focus to the element with node id <paramref name="elementId"/>, typically one saved earlier
    /// with <see cref="ActiveElementId"/> (e.g. to restore focus when a panel closes). Does nothing for 0 or an
    /// element that is gone.
    /// </summary>
    public static void Focus(int elementId)
    {
        if (elementId != 0)
        {
            Renderer.Focus(elementId);
        }
    }

    /// <summary>
    /// Sets <paramref name="order"/> to the indices of the nodes <paramref name="nodeIds"/> (see <see cref="Node.Id"/>)
    /// in document order, so a component can move through its items in the order they are shown, whatever order they
    /// were built in. <paramref name="order"/> must be as long as <paramref name="nodeIds"/>. Call from an event
    /// handler, as for <see cref="Element.GetRect"/>; a host that cannot tell (see <see cref="IDomOrderQueries"/>),
    /// such as the server, leaves the order as given, and a node that is gone or not in the document stays where it
    /// is. Nodes that are in order already take one host call each.
    /// </summary>
    public static void DocumentOrder(ReadOnlySpan<int> nodeIds, Span<int> order)
    {
        if (order.Length != nodeIds.Length)
        {
            throw new ArgumentException("order must be as long as nodeIds.", nameof(order));
        }

        Renderer.DocumentOrder(nodeIds, order);
    }

    /// <summary>
    /// The text the user selected on the page (<c>getSelection().toString()</c>), for a "quote" or "share" button; empty
    /// when there is none. For text in a field, use <see cref="Element.GetSelectionRange"/>: browsers differ on whether
    /// it is included here. Same rules as <see cref="Element.GetTextSelection"/>.
    /// </summary>
    public static string SelectedText() => Renderer.TextSelectionQueries().SelectedText();

    /// <summary>The viewport size (<c>innerWidth</c>, <c>innerHeight</c>). Same rules as <see cref="Element.GetRect"/>.</summary>
    public static Rect Viewport() => Renderer.Queries().Viewport();

    /// <summary>
    /// A page-unique id like <c>nw7</c>, for <c>id</c>/<c>for</c>/<c>aria-labelledby</c>/<c>aria-controls</c> pairs.
    /// Call it once while building (a field, or a local in <c>Build</c>), not inside a reactive expression.
    /// </summary>
    public static string UseId(string prefix = "nw") => prefix + Ids.Next().ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Renders <paramref name="content"/> at the end of the element matching <paramref name="target"/> (<c>body</c> by
    /// default) instead of in place: for toasts and overlays that must escape <c>overflow: hidden</c> or a stacking
    /// context. It still belongs to the current component: its listeners, context and cleanup work as usual.
    /// </summary>
    public static Component Portal(string target, params Content[] content) =>
        new Portal { Target = target, ChildContent = new Slot(() => content) };

    // ---- routing ----

    /// <summary>An in-app link: renders <c>&lt;a href&gt;</c> (prefixed with the router's base path) and routes plain clicks through <see cref="Routing.Router.Current"/>.
    /// Modified/middle clicks fall through to the browser so "open in new tab" keeps working.</summary>
    public static Element Link(string href, params Content[] content)
    {
        var a = new Element("a", Href(Routing.Router.Current?.Href(href) ?? href), On("click", e =>
        {
            if (e.IsPlainClick)
            {
                Routing.Router.Current?.Navigate(href);
            }
        }, ListenerFlags.PreventDefaultPlainClick));
        return a.Add(content);
    }

    /// <summary>
    /// A <see cref="Link(string, Content[])"/> that, with <paramref name="reload"/>, rebuilds the page when it is
    /// clicked while its path is already shown (<see cref="Routing.Router.Reload"/>). From another page it
    /// navigates as usual.
    /// </summary>
    public static Element Link(string href, bool reload, params Content[] content)
    {
        if (!reload)
        {
            return Link(href, content);
        }

        var a = new Element("a", Href(Routing.Router.Current?.Href(href) ?? href), On("click", e =>
        {
            if (e.IsPlainClick && Routing.Router.Current is { } router)
            {
                if (router.PeekPath() == href)
                {
                    router.Reload();
                }
                else
                {
                    router.Navigate(href);
                }
            }
        }, ListenerFlags.PreventDefaultPlainClick));
        return a.Add(content);
    }

    /// <summary>A <see cref="NavLink(string, string, Content[])"/> that, with <paramref name="reload"/>, rebuilds the page when clicked on it.</summary>
    public static Element NavLink(string href, string activeClass, bool reload, params Content[] content) =>
        Link(href, reload, Content.Of(new UI.Splat(
            content,
            baseClass: null,
            baseStyle: null,
            lastClass: Class(() => Routing.Router.Current is { } r && r.IsActive(href) ? activeClass : null),
            copyListeners: false)));

    /// <summary>
    /// A <see cref="Link(string, Content[])"/> that adds <paramref name="activeClass"/> while its route is active. <c>class</c> values in
    /// <paramref name="content"/> (static, reactive or from a <see cref="Splat"/>) are kept: the active class is joined
    /// after them, as in <c>class="nav-item active"</c>.
    /// </summary>
    public static Element NavLink(string href, string activeClass, params Content[] content) =>
        Link(href, Content.Of(new UI.Splat(
            content,
            baseClass: null,
            baseStyle: null,
            lastClass: Class(() => Routing.Router.Current is { } r && r.IsActive(href) ? activeClass : null),
            copyListeners: false)));

    public static Routing.Route Route(string pattern, Func<Routing.RouteParams, Node> render) => new(pattern, render);
    public static Routing.Route Route(string pattern, Func<Node> render) => new(pattern, _ => render());

    /// <summary>A route with a name, title, metadata or children; see <see cref="Routing.Route"/>.</summary>
    public static Routing.Route Route(string pattern, Func<Routing.RouteParams, Node> render, string? name = null, string? title = null, object? meta = null, IReadOnlyList<Routing.Route>? children = null) =>
        new(pattern, render, name, title, meta, children);

    /// <summary>A route with a name, title, metadata or children; see <see cref="Routing.Route"/>.</summary>
    public static Routing.Route Route(string pattern, Func<Node> render, string? name = null, string? title = null, object? meta = null, IReadOnlyList<Routing.Route>? children = null) =>
        new(pattern, _ => render(), name, title, meta, children);

    /// <summary>A route whose nested routes can change; see <see cref="Routing.Route"/>.</summary>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static Routing.Route Route(string pattern, Func<Routing.RouteParams, Node> render, Func<IReadOnlyList<Routing.Route>> children, string? name = null, string? title = null, object? meta = null) =>
        new(pattern, render, children, name, title, meta);

    /// <summary>A route whose nested routes can change; see <see cref="Routing.Route"/>.</summary>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static Routing.Route Route(string pattern, Func<Node> render, Func<IReadOnlyList<Routing.Route>> children, string? name = null, string? title = null, object? meta = null) =>
        new(pattern, _ => render(), children, name, title, meta);

    /// <summary>
    /// Sets the document title while it's in the page, over the title of the page's route and of the layouts around
    /// it; when it goes, the title goes back. For a title from the route's parameters
    /// (<c>p =&gt; Div(PageTitle("User " + p.Get("id")), ...)</c>) or from loaded data. A child page's route or page
    /// title wins over it, as the innermost does. Renders nothing. Needs an installed <see cref="Routing.Router"/>,
    /// whose history sets the title.
    /// </summary>
    public static Fragment PageTitle(string title) => new Routing.PageTitle(() => title);

    /// <summary>
    /// A page title that follows the signals it reads: <c>PageTitle(() =&gt; user.Value?.Name)</c>. Null leaves the
    /// title to the route (or another page title) until it has a value. See <see cref="PageTitle(string)"/>.
    /// </summary>
    public static Fragment PageTitle(Func<string?> title) => new Routing.PageTitle(title);

    /// <summary>
    /// Renders the first matching route in <paramref name="routes"/>; <paramref name="notFound"/> when none matches.
    /// The array is always the table, even when it's empty: <c>Routes(notFound)</c> with no routes renders the
    /// children declared on the current route instead.
    /// </summary>
    public static Routing.Routes Routes(Func<Node>? notFound, params Routing.Route[] routes) => new(routes, notFound);

    /// <summary>
    /// Renders the first matching route in <paramref name="routes"/>. The array is always the table, even when it's
    /// empty: <c>Routes()</c> renders the children declared on the current route instead.
    /// </summary>
    public static Routing.Routes Routes(params Routing.Route[] routes) => new(routes);

    /// <summary>
    /// Renders the children declared (with <c>children:</c>) on the route whose page this is in. Throws
    /// <see cref="InvalidOperationException"/> when shown anywhere else.
    /// </summary>
    public static Routing.Routes Routes() => Routing.Routes.ChildrenOfCurrent(null);

    /// <summary>
    /// Renders the children declared (with <c>children:</c>) on the route whose page this is in;
    /// <paramref name="notFound"/> when none of them matches. Throws <see cref="InvalidOperationException"/> when
    /// shown anywhere else.
    /// </summary>
    public static Routing.Routes Routes(Func<Node>? notFound) => Routing.Routes.ChildrenOfCurrent(notFound);

    /// <summary>
    /// Renders the first matching route of a table that can change; <paramref name="notFound"/> when none matches. See
    /// <see cref="Routing.Routes"/>.
    /// </summary>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static Routing.Routes Routes(Func<IReadOnlyList<Routing.Route>> routes, Func<Node>? notFound = null) => new(routes, notFound);

    /// <summary>Spreads a content array (e.g. from <see cref="Bind(Signal{string})"/>) into an element.</summary>
    public static Content Spread(params Content[] content) => Content.Of(new SpreadContent(content));

    /// <summary>
    /// Applies attributes and listeners (e.g. a component's <see cref="Component.Attributes"/>) in order, later
    /// ones winning. <c>class</c> and <c>style</c> are joined with <paramref name="baseClass"/>/<paramref name="baseStyle"/>
    /// and with each other instead of replacing them; the base values are applied even when the attributes have no
    /// <c>class</c> or <c>style</c>. Nested splats are flattened; <c>null</c> attributes apply only the base values.
    /// </summary>
    public static Content Splat(Content[]? attributes, string? baseClass = null, string? baseStyle = null) =>
        Content.Of(new UI.Splat(attributes, baseClass, baseStyle));

    private sealed class SpreadContent : IContent
    {
        private readonly Content[] content;

        public SpreadContent(Content[] content)
        {
            this.content = content;
        }

        public void ApplyTo(Element parent) => parent.Add(content);
    }
}
