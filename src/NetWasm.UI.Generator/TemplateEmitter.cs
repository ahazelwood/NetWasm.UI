using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>Turns a parsed template into a C# partial class built on <c>NetWasm.UI.Html</c>.</summary>
internal sealed class TemplateEmitter
{
    private const string H = "global::NetWasm.UI.Html.";
    private const string R = "global::NetWasm.UI.TemplateRuntime.";

    private static readonly HashSet<string> BooleanAttributes = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "disabled", "checked", "hidden", "readonly", "required", "selected", "multiple", "autofocus", "open",
        "inert", "novalidate", "formnovalidate", "default", "playsinline", "nomodule",
    };

    private static readonly HashSet<string> VoidTags = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    // Elements whose content the HTML parser doesn't treat as markup; their children are added in code.
    private static readonly HashSet<string> OpaqueTags = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "textarea", "title", "template",
    };

    private readonly LineMap lines;
    private readonly string path;
    private readonly ISet<string> reactiveProps;
    private readonly IReadOnlyDictionary<string, string[]>? injectedConstructors;
    private readonly ISet<string> componentEvents;
    private readonly ISet<string> componentProps;
    private readonly List<TemplateException> warnings;
    private readonly IReadOnlyDictionary<string, GenericComponent>? genericComponents;

    // Names the template's own usings give, with what each stands for (@using Table = Kit.Table<string>: Kit.Table).
    private readonly Dictionary<string, string> aliases = new(System.StringComparer.Ordinal);
    // The generic methods that infer type arguments for component tags (see BeginInferred), added to the class.
    private readonly List<string> factories = new();

    // Model binding (<NetWasmUIModelBinding>): off, on, or the first pass that finds the bound expressions' types.
    private readonly BindSettings binding;

    // The TemplateRuntime helper that writes attribute values. Model binding's helper writes dates in the forms the binders read
    // back; without the property, templates keep AttrStr, so their attributes are what they were.
    private string AttrFormat => binding.ModelBinding ? "ModelAttrStr" : "AttrStr";
    private readonly StringBuilder sb = new();

    // Names the parameter of each <Lazy> body's Lazy.TemplateScope, unique in the generated file.
    private int lazyCount;
    private readonly List<(string Type, string Name)> refs = new();
    private readonly List<string> templates = new();
    // Per template: its ".Listen(...)" calls (rows of an @foreach), or "" for a plain template.
    private readonly List<string> templateListeners = new();
    // Per template: whether its markup is SVG content (it is cloned inside an <svg>; see Template.Svg).
    private readonly List<bool> templateSvg = new();
    // Per template: its holes in document order, as Template's constructor takes them ("tr,$,a,@").
    private readonly List<string> templateHoles = new();

    // Whether the template being emitted is cloned inside an <svg> element (and not inside a <foreignObject>).
    private bool svgContext;

    // Lower-case tags that are no element, by where they are in the template: UnknownComponentAnalyzer looks for a component
    // of that name. By position, as an element's markup may be built more than once.
    private readonly SortedDictionary<int, string> unknownTags = new();

    // The events a template can listen for: the ones dom.mjs delegates (Template.CanListen has the same list;
    // a test compares the three).
    internal static readonly HashSet<string> DelegatedEvents = new(System.StringComparer.Ordinal)
    {
        "click", "dblclick", "contextmenu", "input", "change", "beforeinput", "submit",
        "keydown", "keyup", "mousedown", "mouseup", "pointerdown", "pointerup", "focusin", "focusout",
    };

    // Standard DOM events, all lower case. An @on name that matches one of these in any case is written in lower case
    // (@onClick and @onCLICK listen for "click"); any other name is a custom event and keeps its case, since event types
    // are case-sensitive.
    private static readonly HashSet<string> DomEvents = new(System.StringComparer.Ordinal)
    {
        "click", "dblclick", "auxclick", "contextmenu",
        "mousedown", "mouseup", "mousemove", "mouseover", "mouseout", "mouseenter", "mouseleave",
        "pointerdown", "pointerup", "pointermove", "pointerover", "pointerout", "pointerenter", "pointerleave",
        "pointercancel", "gotpointercapture", "lostpointercapture",
        "touchstart", "touchend", "touchmove", "touchcancel", "wheel",
        "keydown", "keyup", "keypress",
        "focus", "blur", "focusin", "focusout",
        "input", "beforeinput", "change", "submit", "reset", "invalid", "select", "selectionchange", "search", "formdata",
        "compositionstart", "compositionupdate", "compositionend",
        "copy", "cut", "paste",
        "drag", "dragstart", "dragend", "dragenter", "dragleave", "dragover", "drop",
        "scroll", "scrollend", "resize", "load", "error", "abort",
        "toggle", "beforetoggle", "close", "cancel",
        "animationstart", "animationend", "animationiteration", "animationcancel",
        "transitionrun", "transitionstart", "transitionend", "transitioncancel",
        "play", "playing", "pause", "ended", "seeking", "seeked", "waiting", "timeupdate", "volumechange", "ratechange",
        "durationchange", "loadstart", "loadeddata", "loadedmetadata", "canplay", "canplaythrough", "progress",
        "emptied", "stalled", "suspend",
        "fullscreenchange", "fullscreenerror",
        "beforematch", "cuechange", "selectstart", "slotchange", "securitypolicyviolation",
        "command", "contextlost", "contextrestored", "pointerrawupdate", "scrollsnapchange", "scrollsnapchanging",
    };

    /// <summary>
    /// Whether <paramref name="name"/> (any case) is a standard DOM event. A component event can't have such a name:
    /// <c>@onclick</c> on a component tag stays a DOM listener, so C# <c>On…</c> properties named after DOM events
    /// aren't treated as declared events, and <c>@event Click;</c> is an error.
    /// </summary>
    internal static bool IsDomEvent(string name) => DomEvents.Contains(name.ToLowerInvariant());

    /// <summary>
    /// The event type for the name written after <c>@on</c>: a standard DOM event, matched ignoring case, is its
    /// lower-case type; any other name is a custom event, as written.
    /// </summary>
    internal static string EventName(string written)
    {
        var lower = written.ToLowerInvariant();
        return DomEvents.Contains(lower) ? lower : written;
    }

    /// <summary>What an @foreach row's template turns into besides its markup; see <see cref="EmitRows"/>.</summary>
    private sealed class RowParts
    {
        public readonly List<System.Action> Bind = new();
        public readonly List<System.Action> Events = new();
        public readonly StringBuilder Listeners = new();
        public int Slots;
    }
    private int boundIds; // numbers the pattern variables of the id an input gives its bound field
    private readonly HashSet<int> fieldIdsSet = new(); // where the @bind is, for an input whose field id Build sets first
    private int foreachDepth; // > 0 while a @foreach body is emitted, where a field keeps its generated id
    private bool noSep;
    private bool lineHidden;

    // NwUiElementAttributes: put on every element of the template; none by default.
    private IReadOnlyList<ElementAttribute> elementAttributes = System.Array.Empty<ElementAttribute>();

    // Component.Slot names of slot properties marked [SlotText]: content that is only text goes to them as Slot(string).
    private ISet<string> textSlots = EmptySet;
    private static readonly ISet<string> EmptySet = new HashSet<string>();

    // For the [Effect] and [Watch] methods: the app's own attributes of those names, and the preprocessor symbols.
    private string? ownEffects;
    private string? symbols;

    private TemplateEmitter(string text, string path, ISet<string> reactiveProps, IReadOnlyDictionary<string, string[]>? injectedConstructors, IReadOnlyDictionary<string, GenericComponent>? genericComponents, ISet<string>? componentEvents, List<TemplateException>? warnings, BindSettings binding, ISet<string>? componentProps)
    {
        this.genericComponents = genericComponents;
        this.componentEvents = componentEvents ?? new HashSet<string>();
        this.componentProps = componentProps ?? new HashSet<string>();
        this.warnings = warnings ?? new List<TemplateException>();
        this.binding = binding;
        lines = new LineMap(text);
        this.path = path.Replace("\"", string.Empty);
        this.reactiveProps = reactiveProps;
        this.injectedConstructors = injectedConstructors;
    }

    /// <param name="reactiveProps"><c>Component.Prop</c> names whose type is <c>Prop&lt;T&gt;</c>; the parent passes those as getters.</param>
    /// <param name="injectedConstructors">Component simple name to constructor parameter types; a tag fills them with <c>Inject&lt;T&gt;()</c>.</param>
    /// <param name="genericComponents">Generic component simple name to its type parameters; a tag gives them as <c>TItem="Type"</c>, or leaves them to be inferred.</param>
    /// <param name="componentEvents"><c>Class.Event</c> for the events components declare, and <c>Class.</c> for every known component.</param>
    /// <param name="warnings">Receives warnings (<c>NWUI004</c>); errors are thrown.</param>
    /// <param name="binding">Model binding settings; <see cref="BindSettings.Off"/> when <c>null</c>.</param>
    /// <param name="elementAttributes">Attributes for every element of the template (<c>NwUiElementAttributes</c>); none when null.</param>
    /// <param name="componentProps"><c>Class.Prop</c> for the properties components have, so <c>@bind-open</c> finds <c>Open</c>.</param>
    /// <param name="textSlots"><c>Class.Prop</c> for the slot properties marked <c>[SlotText]</c>; none when null.</param>
    /// <param name="lazyTypes">What the name <c>Lazy</c> can mean (see <see cref="LazyName"/>); only the built-in view when null.</param>
    /// <param name="ownEffects">The app's own attributes named <c>Effect</c> or <c>Watch</c> (<see cref="EffectNames.OwnOf"/>); none when null.</param>
    /// <param name="symbols">The project's preprocessor symbols, separated by <c>;</c>, for <c>#if</c> in <c>@code</c>.</param>
    public static string Emit(TemplateFile file, string text, string path, string? ns, string className, ISet<string>? reactiveProps = null, IReadOnlyDictionary<string, string[]>? injectedConstructors = null, IReadOnlyDictionary<string, GenericComponent>? genericComponents = null, ISet<string>? componentEvents = null, List<TemplateException>? warnings = null, BindSettings? binding = null, ISet<string>? componentProps = null, IReadOnlyList<ElementAttribute>? elementAttributes = null, ISet<string>? textSlots = null, string? lazyTypes = null, string? ownEffects = null, string? symbols = null)
    {
        var e = new TemplateEmitter(text, path, reactiveProps ?? new HashSet<string>(), injectedConstructors, genericComponents, componentEvents, warnings, binding ?? BindSettings.Off, componentProps);
        foreach (var u in file.Usings)
        {
            var equals = u.Code.IndexOf('=');
            if (equals > 0)
            {
                e.aliases[u.Code.Substring(0, equals).Trim()] = TemplateCompiler.TypeName(SyntaxFactory.ParseTypeName(u.Code.Substring(equals + 1)));
            }
        }

        e.elementAttributes = elementAttributes ?? System.Array.Empty<ElementAttribute>();
        e.textSlots = textSlots ?? EmptySet;
        e.ownEffects = ownEffects;
        e.symbols = symbols;
        e.lazyIsComponent = new System.Lazy<bool>(() => LazyName.IsComponent(
            lazyTypes, ns, file.Usings, genericComponents is not null && genericComponents.TryGetValue("Lazy", out var generic) ? generic.TypeParams.Length : 0));
        return e.EmitFile(file, ns, className);
    }

    private string EmitFile(TemplateFile file, string? ns, string className)
    {
        this.file = file;
        this.className = className;
        var root = SingleRoot(file.Nodes, "A template", 0);
        if (root is null)
        {
            throw new TemplateException("NWUI002", "A template must contain exactly one root element.", 0, 1);
        }

        // Build the body first so @ref fields are known.
        var header = new StringBuilder();
        header.Append("// <auto-generated/>\n#nullable enable\n#pragma warning disable CS1591\n");
        header.Append(DefaultUsings);

        var bodyStart = sb.Length;
        sb.Append("    protected override global::NetWasm.UI.Node Build()\n    {\n");
        foreach (var inj in file.Injects)
        {
            sb.Append("        ").Append(inj.Name.Code).Append(" = global::NetWasm.UI.Html.Inject<").Append(inj.Type.Code).Append(">();\n");
        }

        sb.Append("        OnInit();\n");

        // [Effect] and [Watch] methods start after OnInit, which may still set what they read.
        foreach (var (before, method, after) in TemplateReactive.Starts(file, ns, ownEffects, symbols))
        {
            sb.Append("        ").Append(before);
            User(method);
            sb.Append(after).Append(";\n");
        }

        if (binding.ModelBinding)
        {
            // Without NetWasmUIModelBinding a template emits what it always did: the field's id replaces a written one.
            CheckFieldIds(root);
            EmitFieldIds(root);
        }
        sb.Append("        return ");
        EmitNode(root, nodePosition: true);
        Hidden();
        sb.Append(";\n    }\n");
        var body = sb.ToString(bodyStart, sb.Length - bodyStart);
        sb.Length = bodyStart;

        foreach (var u in file.Usings)
        {
            User(u, "using ", ";", header);
        }

        HiddenIn(header);
        if (ns is { Length: > 0 })
        {
            header.Append("namespace ").Append(ns).Append(";\n");
        }

        header.Append("\npublic partial class ").Append(className);
        if (file.TypeParams.Count > 0)
        {
            header.Append('<');
            for (var i = 0; i < file.TypeParams.Count; i++)
            {
                header.Append(i == 0 ? string.Empty : ", ").Append(file.TypeParams[i].Name.Code);
            }

            header.Append('>');
        }

        header.Append(" : global::NetWasm.UI.Component");
        foreach (var (_, constraint) in file.TypeParams)
        {
            if (constraint is not null)
            {
                header.Append(' ').Append(constraint.Code);
            }
        }

        header.Append("\n{\n");
        if (binding.Probe)
        {
            // First pass only: TemplateCompiler reads the type of each argument, then emits the template again.
            header.Append("    private static T ").Append(ProbeMethod).Append("<T>(T value, int at) => value;\n");
            header.Append("    private static string ").Append(LiteralProbeMethod).Append("(string value, int at) => value;\n");
        }

        foreach (var (type, name) in refs)
        {
            header.Append("    private ").Append(type).Append(' ').Append(name).Append(" = null!;\n");
        }

        for (var i = 0; i < templates.Count; i++)
        {
            header.Append("    private static readonly global::NetWasm.UI.Template __nwT").Append(i.ToString(CultureInfo.InvariantCulture));
            if (templateSvg[i])
            {
                header.Append(" = global::NetWasm.UI.Template.Svg(").Append(Literal(templates[i])).Append(", ").Append(Literal(templateHoles[i])).Append(')')
                    .Append(templateListeners[i]).Append(";\n");
            }
            else if (templateListeners[i].Length == 0)
            {
                header.Append(" = new(").Append(Literal(templates[i])).Append(", ").Append(Literal(templateHoles[i])).Append(");\n");
            }
            else
            {
                header.Append(" = new global::NetWasm.UI.Template(").Append(Literal(templates[i])).Append(", ").Append(Literal(templateHoles[i])).Append(')')
                    .Append(templateListeners[i]).Append(";\n");
            }
        }

        foreach (var p in file.Props)
        {
            header.Append(p.Required ? "\n    public required global::NetWasm.UI.Prop<" : "\n    public global::NetWasm.UI.Prop<");
            User(p.Type, string.Empty, string.Empty, header);
            HiddenIn(header);
            header.Append("    >");
            User(p.Name, string.Empty, string.Empty, header);
            HiddenIn(header);
            header.Append("    { get; set; }");
            if (p.Default is not null)
            {
                var typed = TakesTypeFromTarget(p.Default.Code);
                header.Append(typed ? " = (" + p.Type.Code + ")(" : " =");
                User(p.Default, string.Empty, string.Empty, header);
                HiddenIn(header);
                header.Append(typed ? ");" : ";");
            }

            // Without a default the auto-property ends at '}': a ';' there is error CS1597.
            header.Append('\n');
        }

        foreach (var ev in file.Events)
        {
            // '@event Action<Item> Choose;' → 'public Action<Item>? OnChoose { get; set; }'. Raise it with OnChoose?.Invoke(item).
            header.Append("\n    /// <summary>The '").Append(ev.Name.Code).Append("' event: a parent sets it with @on")
                .Append(ev.Name.Code.ToLowerInvariant()).Append("=\"…\" or On").Append(ev.Name.Code).Append("=\"@…\".</summary>\n    public ");
            User(ev.Type, string.Empty, ev.Type.Code.EndsWith("?", System.StringComparison.Ordinal) ? string.Empty : "?", header);
            HiddenIn(header);
            header.Append("    ");
            User(ev.Name, "On", string.Empty, header);
            HiddenIn(header);
            header.Append("    { get; set; }\n");
        }

        foreach (var inj in file.Injects)
        {
            header.Append("\n    private ");
            User(inj.Type, string.Empty, string.Empty, header);
            HiddenIn(header);
            header.Append("    ");
            User(inj.Name, string.Empty, string.Empty, header);
            HiddenIn(header);
            header.Append("    = default!;\n");
        }

        header.Append("\n    /// <summary>Runs at the start of Build, inside the component's scope (Use/Provide/OnMount work here).</summary>\n");
        header.Append("    partial void OnInit();\n\n");
        header.Append(body);
        foreach (var factory in factories)
        {
            header.Append(factory);
        }

        lineHidden = true;
        foreach (var block in file.CodeBlocks)
        {
            User(block, string.Empty, string.Empty, header);
        }

        header.Append("\n#line default\n");
        var holder = new StringBuilder(className);
        if (file.TypeParams.Count > 0)
        {
            holder.Append('<');
            for (var i = 0; i < file.TypeParams.Count; i++)
            {
                holder.Append(i == 0 ? string.Empty : ", ").Append(file.TypeParams[i].Name.Code);
            }

            holder.Append('>');
        }

        foreach (var block in file.CodeBlocks)
        {
            TemplateReactive.Emit(block, header, warnings, holder.ToString());
        }

        header.Append("}\n");
        AppendUnknownTags(root, header);
        return header.ToString();
    }

    /// <summary>
    /// Lists the lower-case tags that are no element after the class, each in a comment that a span <c>#line</c> maps to the
    /// tag. Which components the template sees is only known once all generators have run, so an analyzer reads the list.
    /// Nearly every template has none, and its code stays as it was.
    /// </summary>
    private void AppendUnknownTags(TNode root, StringBuilder header)
    {
        foreach (var tag in unknownTags)
        {
            // <stepper> around the content of Stepper.nwui can't be meant as the component, which would show itself forever.
            if (root is TElement { TagStart: var rootStart } && rootStart == tag.Key
                && string.Equals(tag.Value, className, System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (line, column) = lines.Position(tag.Key);
            var at = (line + 1).ToString(CultureInfo.InvariantCulture);
            header.Append("#line (").Append(at).Append(',').Append((column + 1).ToString(CultureInfo.InvariantCulture))
                .Append(")-(").Append(at).Append(',').Append((column + tag.Value.Length).ToString(CultureInfo.InvariantCulture))
                .Append(") \"").Append(path).Append("\"\n").Append(UnknownComponentAnalyzer.TagComment).Append(tag.Value).Append("\n#line default\n");
        }
    }

    // ---- nodes ----

    // '[1, 2]', 'x => x + 1' and 'new() { … }' take their type from what they are assigned to. For a '@prop' that is a
    // Prop<T>, where they mean the T: 'new()' would make an empty Prop. 'new(() => …)' does make the Prop, as it always has.
    private static bool TakesTypeFromTarget(string code) =>
        SyntaxFactory.ParseExpression(code) is CollectionExpressionSyntax or AnonymousFunctionExpressionSyntax
            or ImplicitObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 };

    /// <summary>Emits a node as Content (inside an element) or as a Node (root / branch body).</summary>
    private void EmitNode(TNode node, bool nodePosition)
    {
        // The parser caps nesting (TemplateParser.MaxDepth); this catches a host whose generator thread has
        // too small a stack even for that, as an InsufficientExecutionStackException TemplateCompiler reports.
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (node)
        {
            case TText t:
                var literal = Literal(Decode(t.Raw, t.Start));
                sb.Append(nodePosition ? H + "Text(" + literal + ")" : literal);
                break;
            case TExpr x:
                sb.Append(H).Append("Text(() => ");
                User(x.Code);
                sb.Append(')');
                break;
            case TRender { Fallback: { } fallback } r:
            {
                // @render(Header) { … }: the block shows whenever the slot renders nothing. Like an @if block it has one
                // root, which the runtime inserts and removes as the slot's content empties and fills.
                var root = SingleRoot(fallback, "A '@render' fallback block", r.Start)
                    ?? throw Structure("A '@render' fallback block must contain exactly one element.", r.Start, 7);
                sb.Append(R).Append("RenderOr(");
                User(r.Code);
                sb.Append(", () => ");
                EmitNode(root, nodePosition: true);
                sb.Append(')');
                break;
            }
            case TRender r:
                // @render(Cell, row) renders a Slot<T> with an argument; without the call it would be a tuple.
                sb.Append(CSharpScanner.ScanUntil(r.Code.Code, 0, ',') >= 0 ? R + "Render(" : "(");
                User(r.Code);
                sb.Append(')');
                break;
            case TElement el when el.IsComponent:
                EmitComponent(el, nodePosition);
                break;
            case TElement el:
                EmitElement(el);
                break;
            case TIf i:
                if (nodePosition)
                {
                    throw Structure("'@if' cannot be the only content of a template or block; wrap it in an element.", i.Start, 3);
                }

                EmitIf(i);
                break;
            case TSwitch w:
                if (nodePosition)
                {
                    throw Structure("'@switch' cannot be the only content of a template or block; wrap it in an element.", w.Start, 7);
                }

                EmitSwitch(w);
                break;
            case TForeach f:
                if (nodePosition)
                {
                    throw Structure("'@foreach' cannot be the only content of a template or block; wrap it in an element.", f.Start, 8);
                }

                EmitForeach(f);
                if (f.AnimateExit)
                {
                    sb.Append(".AnimateExit()");
                }

                break;
        }
    }

    /// <summary>
    /// A native element becomes a clone of a static <c>Template</c>: literal markup goes into the HTML once,
    /// and only the dynamic parts (bound attributes, handlers, <c>@expr</c> text, components, blocks) are
    /// filled in per instance through holes.
    /// </summary>
    private void EmitElement(TElement el, TAttribute? skip = null)
    {
        var html = new StringBuilder();
        var calls = new List<System.Action>();
        var holes = new List<string>();
        BuildTemplate(el, skip, isRoot: true, html, calls, holes, svgContext);

        var index = TemplateIndex(html.ToString(), holes, string.Empty);
        sb.Append("__nwT").Append(index.ToString(CultureInfo.InvariantCulture)).Append(".Clone()");
        foreach (var call in calls)
        {
            call();
        }

        sb.Append(".Root");
    }

    private int TemplateIndex(string markup, List<string> holes, string listeners)
    {
        for (var i = 0; i < templates.Count; i++)
        {
            if (templates[i] == markup && templateListeners[i] == listeners && templateSvg[i] == svgContext)
            {
                return i;
            }
        }

        templates.Add(markup);
        templateListeners.Add(listeners);
        templateSvg.Add(svgContext);
        templateHoles.Add(string.Join(",", holes));
        return templates.Count - 1;
    }

    /// <summary>
    /// The element of an <c>@foreach</c> body as rows of a template (<c>TemplateRuntime.Rows</c>). What a row
    /// needs is emitted as functions of the loop variable, shared by all rows, instead of a closure, effect and
    /// listener per row and binding: <c>@expr</c> text and plain bound attributes go into one bind function,
    /// delegated <c>@on…</c> handlers become listeners of the template plus one events function, and everything
    /// else (components, blocks, <c>@bind</c>, <c>@ref</c>, …) stays content applied once per row.
    /// </summary>
    private void EmitRows(TForeach node, TElement root, TAttribute? key)
    {
        var html = new StringBuilder();
        var calls = new List<System.Action>();
        var holes = new List<string>();
        var row = new RowParts();
        BuildTemplate(root, key, isRoot: true, html, calls, holes, svgContext, row);
        var index = TemplateIndex(html.ToString(), holes, row.Listeners.ToString());

        // With a typed loop variable every lambda parameter needs its type.
        var typed = node.Type is not null;
        var head = typed
            ? "(global::NetWasm.UI.TemplateRow __nwRow, " + node.Type + " " + node.Variable
            : "(__nwRow, " + node.Variable;

        sb.Append(R).Append("Rows(() => ");
        User(node.Collection);
        if (key is not null)
        {
            sb.Append(", ").Append(typed ? "(" + node.Type + " " + node.Variable + ")" : node.Variable).Append(" => ");
            WithParts(node, value: true, () => User(key.Code ?? throw Parse("'@key' needs a value.", key.Start, 4)));
        }

        sb.Append(", __nwT").Append(index.ToString(CultureInfo.InvariantCulture))
            .Append(", ").Append(row.Slots.ToString(CultureInfo.InvariantCulture)).Append(", ");
        if (calls.Count == 0)
        {
            sb.Append("null");
        }
        else
        {
            sb.Append(head).Append(") => ");
            WithParts(node, value: false, () =>
            {
                sb.Append("__nwRow.Instance");
                foreach (var call in calls)
                {
                    call();
                }
            });
        }

        sb.Append(", ");
        if (row.Bind.Count == 0)
        {
            sb.Append("null");
        }
        else
        {
            sb.Append(head).Append(") => { ");
            TakeApart(node);
            foreach (var bind in row.Bind)
            {
                bind();
            }

            sb.Append(" }");
        }

        if (row.Events.Count > 0)
        {
            sb.Append(", ").Append(head)
                .Append(typed ? ", int __nwSlot, global::NetWasm.UI.DomEvent __nwEvent) => { " : ", __nwSlot, __nwEvent) => { ");
            TakeApart(node);
            sb.Append("switch (__nwSlot) { ");
            foreach (var handler in row.Events)
            {
                handler();
            }

            sb.Append(" } }");
        }

        sb.Append(')');
    }

    // The body of a lambda that takes one item: 'body' itself or, in a loop that takes its items apart, a block that does
    // that first, and returns the value of 'body' if it has one.
    private void WithParts(TForeach node, bool value, System.Action body)
    {
        if (node.Parts is null)
        {
            body();
            return;
        }

        sb.Append("{ ");
        TakeApart(node);
        sb.Append(value ? "return " : string.Empty);
        body();
        sb.Append("; }");
    }

    // 'var (key, value) = item;' as a statement, so C#'s rules for it apply: Deconstruct methods, conversions, '_'.
    private void TakeApart(TForeach node)
    {
        if (node.Parts is { } parts)
        {
            User(parts);
            sb.Append(" = ").Append(node.Variable).Append("; ");
        }
    }

    // In a row, a bound attribute that is plain text (not value, not a boolean attribute) is written by the
    // row's bind function.
    private static bool IsRowAttribute(TAttribute a)
    {
        if (a.IsDirective || !a.HasValue || a.Name == "value" || (a.Segments.Count == 1 && BooleanAttributes.Contains(a.Name)))
        {
            return false;
        }

        foreach (var seg in a.Segments)
        {
            if (seg.IsCode)
            {
                return true;
            }
        }

        return false;
    }

    // Records a hole where its marker goes into the markup, and returns its number.
    private static int AddHole(List<string> holes, string hole)
    {
        holes.Add(hole);
        return holes.Count - 1;
    }

    /// <param name="holes">The template's holes so far: the tag of an element, <c>$</c> for text, <c>@</c> for an
    /// insertion point. The root is the first.</param>
    /// <param name="svg">Whether <paramref name="el"/> sits in SVG content: inside an <c>&lt;svg&gt;</c> and not inside a
    /// <c>&lt;foreignObject&gt;</c>. Blocks and components inside it are emitted in the same context, so their
    /// templates are SVG content too (<c>Template.Svg</c>).</param>
    private void BuildTemplate(TElement el, TAttribute? skip, bool isRoot, StringBuilder html, List<System.Action> calls, List<string> holes, bool svg, RowParts? row = null)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); // see EmitNode
        var childSvg = (svg || string.Equals(el.Tag, "svg", System.StringComparison.OrdinalIgnoreCase))
            && !string.Equals(el.Tag, "foreignObject", System.StringComparison.OrdinalIgnoreCase);
        var refName = RefOf(el, "global::NetWasm.UI.Element");
        var dynamic = new TElement(el.Tag) { Origin = el.Origin ?? el };
        var statics = new List<TAttribute>();
        var splat = HasSplat(el, skip);
        var afterSplat = false;
        string? baseClass = null;
        string? baseStyle = null;
        CheckElementAttributes(el, skip, notRendered: null);
        if (!ElementNames.IsElement(el.Tag))
        {
            unknownTags[(el.Origin ?? el).TagStart] = el.Tag;
        }

        if (splat)
        {
            // Package attributes are written first in the markup, as the element's own static attributes after them;
            // a splat joins its class and style onto theirs, as it does onto the element's own.
            foreach (var p in elementAttributes)
            {
                if (p.Value is null)
                {
                    continue;
                }

                if (string.Equals(p.Name, "class", System.StringComparison.OrdinalIgnoreCase))
                {
                    baseClass = p.Value;
                }
                else if (string.Equals(p.Name, "style", System.StringComparison.OrdinalIgnoreCase))
                {
                    baseStyle = p.Value;
                }
            }
        }

        foreach (var a in el.Attributes)
        {
            if (a == skip || a.Name == "@ref")
            {
                continue;
            }

            afterSplat |= a.Name == "@attributes";

            var asset = HasAssetUrl(el, a);
            if (asset)
            {
                assetAttributes.Add(a);
            }

            // 'value' stays a property (as before) so it also works on <select> and after user edits.
            if (asset || a.IsDirective || a.Name == "value" || !IsLiteral(a))
            {
                dynamic.Attributes.Add(a);
            }
            else if (splat && a.Name is "class" or "style")
            {
                // Stays in the markup; the splat joins its own class/style onto it.
                statics.Add(a);
                var value = LiteralValue(a);
                if (a.Name == "class")
                {
                    baseClass = baseClass is null ? value : baseClass + " " + value;
                }
                else
                {
                    baseStyle = baseStyle is null ? value : baseStyle + ";" + value;
                }
            }
            else if (afterSplat)
            {
                // A static attribute after @attributes overrides the splat, so it is applied after it.
                dynamic.Attributes.Add(a);
            }
            else
            {
                statics.Add(a);
            }
        }

        var children = Trim(el.Children);
        var isVoid = VoidTags.Contains(el.Tag);
        var opaque = OpaqueTags.Contains(el.Tag);

        // Trailing components/blocks are appended to the element itself; earlier ones need an insertion point.
        var tail = children.Count;
        if (opaque)
        {
            tail = 0;
        }
        else
        {
            while (tail > 0 && IsInsertable(children[tail - 1]))
            {
                tail--;
            }
        }

        var needsHole = refName is not null || dynamic.Attributes.Count > 0 || tail < children.Count;
        var hole = isRoot || needsHole ? AddHole(holes, el.Tag.ToLowerInvariant()) : -1;

        html.Append('<').Append(el.Tag);
        if (!isRoot && needsHole)
        {
            html.Append(" $");
        }

        foreach (var a in elementAttributes)
        {
            html.Append(' ').Append(a.Html);
        }

        foreach (var a in statics)
        {
            html.Append(' ').Append(a.Name);
            if (a.HasValue)
            {
                var value = new StringBuilder();
                foreach (var seg in a.Segments)
                {
                    value.Append(Decode(seg.Text, seg.Start));
                }

                html.Append("=\"").Append(Escape(value.ToString(), attribute: true)).Append('"');
            }
        }

        html.Append('>');

        if (refName is not null)
        {
            calls.Add(() => sb.Append(".Ref(").Append(hole.ToString(CultureInfo.InvariantCulture)).Append(", out ").Append(refName).Append(')'));
        }

        if (row is not null && !splat)
        {
            // Listeners first, in source order: a handler's modifiers decide its flags wherever they stand.
            var handlers = new List<TAttribute>();
            foreach (var a in dynamic.Attributes)
            {
                if (a.IsDirective && a.Name.StartsWith("@on", System.StringComparison.Ordinal) && a.Name.Length > 3)
                {
                    handlers.Add(a);
                }
            }

            var listened = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var (evt, handler, flags, keys, only) in ResolveHandlers(handlers))
            {
                // Capture (8) and passive (16) listeners are added on the element itself, not delegated.
                if (!DelegatedEvents.Contains(evt) || (flags & (8 | 16)) != 0 || row.Events.Count == 255)
                {
                    continue;
                }

                listened.Add(evt);
                var slot = row.Events.Count;
                row.Listeners.Append(".Listen(").Append(hole.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(Literal(evt))
                    .Append(", (global::NetWasm.UI.Dom.ListenerFlags)").Append(flags.ToString(CultureInfo.InvariantCulture));
                if (keys is not null)
                {
                    row.Listeners.Append(", ").Append(Literal(keys));
                }

                row.Listeners.Append(')');
                row.Events.Add(() =>
                {
                    sb.Append("case ").Append(slot.ToString(CultureInfo.InvariantCulture)).Append(": ");
                    if (only is not null)
                    {
                        sb.Append("if (").Append(R).Append("IsKey(").Append(Literal(only)).Append(", __nwEvent)) ");
                    }

                    sb.Append(R).Append("Invoke(");
                    EmitHandler(handler);
                    sb.Append(", __nwEvent); break; ");
                });
            }

            var rest = new TElement(el.Tag) { Origin = el.Origin ?? el };
            foreach (var a in dynamic.Attributes)
            {
                if (IsRowAttribute(a))
                {
                    var slot = row.Slots++;
                    row.Bind.Add(() =>
                    {
                        sb.Append("__nwRow.Attr(").Append(slot.ToString(CultureInfo.InvariantCulture)).Append(", ")
                            .Append(hole.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(Literal(a.Name)).Append(", ");
                        EmitAttributeText(a);
                        sb.Append("); ");
                    });
                }
                else if (!(a.IsDirective && a.Name.StartsWith("@on", System.StringComparison.Ordinal) && listened.Contains(EventOf(a))))
                {
                    rest.Attributes.Add(a);
                }
            }

            dynamic = rest;
        }

        // A browser drops a select's value that matches none of its options, so the attributes of a select with a value
        // are applied once its options have theirs.
        var valueLast = SetsSelectValue(dynamic);
        void AddAttributes() => calls.Add(() =>
        {
            sb.Append(".With(").Append(hole.ToString(CultureInfo.InvariantCulture));
            EmitAttributes(dynamic, null, baseClass, baseStyle, baseInMarkup: BaseInMarkup(el, skip));
            sb.Append(')');
        });

        if (dynamic.Attributes.Count > 0 && !valueLast)
        {
            AddAttributes();
        }

        if (isVoid)
        {
            return;
        }

        for (var i = 0; i < tail; i++)
        {
            var child = children[i];
            switch (child)
            {
                case TText t:
                    html.Append(Escape(Decode(t.Raw, t.Start), attribute: false));
                    break;
                case TExpr x:
                {
                    html.Append("<!--$-->");
                    var h = AddHole(holes, "$");
                    if (row is not null)
                    {
                        var slot = row.Slots++;
                        row.Bind.Add(() =>
                        {
                            sb.Append("__nwRow.Text(").Append(slot.ToString(CultureInfo.InvariantCulture)).Append(", ")
                                .Append(h.ToString(CultureInfo.InvariantCulture)).Append(", ");
                            User(x.Code);
                            sb.Append("); ");
                        });
                        break;
                    }

                    calls.Add(() =>
                    {
                        sb.Append(".Text(").Append(h.ToString(CultureInfo.InvariantCulture)).Append(", () => ");
                        User(x.Code);
                        sb.Append(')');
                    });
                    break;
                }

                case TElement e when !e.IsComponent:
                    // A row's bind function runs after the calls, too late for the text of an option that is its value.
                    BuildTemplate(e, null, isRoot: false, html, calls, holes, childSvg, valueLast ? null : row);
                    break;
                default:
                {
                    html.Append("<!--@-->");
                    var h = AddHole(holes, "@");
                    calls.Add(() =>
                    {
                        sb.Append(".With(").Append(h.ToString(CultureInfo.InvariantCulture)).Append(", ");
                        InSvgContext(childSvg, () => EmitNode(child, nodePosition: false));
                        sb.Append(')');
                    });
                    break;
                }
            }
        }

        if (tail < children.Count)
        {
            calls.Add(() =>
            {
                sb.Append(".With(").Append(hole.ToString(CultureInfo.InvariantCulture));
                for (var i = tail; i < children.Count; i++)
                {
                    sb.Append(", ");
                    var child = children[i];
                    InSvgContext(childSvg, () => EmitNode(child, nodePosition: false));
                }

                sb.Append(')');
            });
        }

        if (valueLast)
        {
            AddAttributes();
        }

        html.Append("</").Append(el.Tag).Append('>');
    }

    /// <summary>
    /// Whether the element is a <c>&lt;select&gt;</c> whose value the template sets, with <c>value</c> or <c>@bind</c>.
    /// With model binding, <c>@bind</c> needs no order: the browser module applies the value again after the options.
    /// </summary>
    private bool SetsSelectValue(TElement el) =>
        el.Tag == "select" && el.Attributes.Exists(a => a.Name == "value" || (a.Name == "@bind" && !binding.ModelBinding));

    private void InSvgContext(bool svg, System.Action emit)
    {
        var saved = svgContext;
        svgContext = svg;
        try
        {
            emit();
        }
        finally
        {
            svgContext = saved;
        }
    }

    private static bool IsInsertable(TNode node) =>
        node is TRender or TIf or TForeach or TSwitch || node is TElement { IsComponent: true };

    private string LiteralValue(TAttribute a)
    {
        var value = new StringBuilder();
        foreach (var seg in a.Segments)
        {
            value.Append(Decode(seg.Text, seg.Start));
        }

        return value.ToString();
    }

    /// <summary>
    /// For each input with a literal <c>id</c> and <c>@bind</c> that Build itself creates (not inside <c>@if</c>,
    /// <c>@foreach</c> or a component's content, whose variables don't exist yet), sets the bound form field's id to it
    /// before anything is built. A label's <c>for="@field.Id"</c> and <c>FieldError(field)</c> read the id as they are
    /// built, so this way they get it wherever they are written. A value that isn't a field is left alone.
    /// </summary>
    private void EmitFieldIds(TNode node)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); // see EmitNode
        if (node is not TElement { IsComponent: false } el)
        {
            return;
        }

        var bind = el.Attributes.Find(x => x.Name == "@bind" && x.Code is not null);
        if (bind is not null && LiteralId(el) is { } id)
        {
            var name = "__nwId" + (boundIds++).ToString(CultureInfo.InvariantCulture);
            User(
                bind.Code!,
                "        if ((object)(",
                ") is global::NetWasm.UI.Forms.FormField " + name + ") " + name + ".Id = " + Literal(id) + ";",
                sb);
            fieldIdsSet.Add(bind.Start);
        }

        foreach (var child in el.Children)
        {
            EmitFieldIds(child);
        }
    }

    /// <summary>
    /// A written id on a bound input becomes its field's id, so two such inputs that can be on the page together can't
    /// share one: both fields, and their labels, would get it. Two inputs are apart only in different branches of one
    /// <c>@if</c>/<c>else</c> chain or different cases of one <c>@switch</c>; separate <c>@if</c> blocks can both be
    /// true. Inside <c>@foreach</c> the fields keep generated ids, so rows are left out. Reported at the second input's
    /// <c>id</c>.
    /// </summary>
    private void CheckFieldIds(TNode root)
    {
        // A branch is the index of an @if branch or a @switch case in its chain (TIf or TSwitch).
        var seen = new Dictionary<string, List<(TNode Chain, int Branch)[]>>(System.StringComparer.Ordinal);
        var path = new List<(TNode Chain, int Branch)>();
        Visit(root);

        void Visit(TNode node)
        {
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); // see EmitNode
            switch (node)
            {
                case TElement el:
                    if (!el.IsComponent && el.Attributes.Exists(x => x.Name == "@bind" && x.Code is not null) && LiteralId(el) is { } id)
                    {
                        if (!seen.TryGetValue(id, out var others))
                        {
                            seen[id] = others = new List<(TNode Chain, int Branch)[]>();
                        }

                        foreach (var other in others)
                        {
                            if (!Apart(path, other))
                            {
                                var a = (el.Origin ?? el).Attributes.Find(x => x.Name == "id")!;
                                throw Structure($"The id '{id}' is written on two inputs bound with '@bind' that can be on the page together. Each becomes its field's id, so it must be unique; for inputs shown one at a time, put them in the branches of one '@if'/'else'.", a.Start, a.Name.Length);
                            }
                        }

                        others.Add(path.ToArray());
                    }

                    foreach (var child in el.Children)
                    {
                        Visit(child);
                    }

                    break;

                case TIf chain:
                    for (var i = 0; i < chain.Branches.Count; i++)
                    {
                        path.Add((chain, i));
                        foreach (var child in chain.Branches[i].Body)
                        {
                            Visit(child);
                        }

                        path.RemoveAt(path.Count - 1);
                    }

                    break;

                case TSwitch cases:
                    for (var i = 0; i < cases.Cases.Count; i++)
                    {
                        path.Add((cases, i));
                        foreach (var child in cases.Cases[i].Body)
                        {
                            Visit(child);
                        }

                        path.RemoveAt(path.Count - 1);
                    }

                    break;

                case TRender { Fallback: { } fallback }:
                    // Shown when the slot renders nothing, next to everything else in the template.
                    foreach (var child in fallback)
                    {
                        Visit(child);
                    }

                    break;
            }
        }

        static bool Apart(List<(TNode Chain, int Branch)> a, (TNode Chain, int Branch)[] b)
        {
            foreach (var x in a)
            {
                foreach (var y in b)
                {
                    if (ReferenceEquals(x.Chain, y.Chain) && x.Branch != y.Branch)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The element's <c>id</c> as written, when it is a literal; <c>null</c> otherwise, and for an empty or blank one,
    /// which would give the label an empty <c>for</c>: the field keeps its own id then.
    /// </summary>
    private string? LiteralId(TElement el)
    {
        var a = (el.Origin ?? el).Attributes.Find(x => x.Name == "id" && x.HasValue && IsLiteral(x));
        return a is not null && LiteralValue(a) is { } id && id.Trim().Length > 0 ? id : null;
    }

    private static bool IsLiteral(TAttribute a)
    {
        foreach (var seg in a.Segments)
        {
            if (seg.IsCode)
            {
                return false;
            }
        }

        return true;
    }

    private static string Escape(string text, bool attribute)
    {
        var b = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': b.Append("&amp;"); break;
                case '<': b.Append(attribute ? "<" : "&lt;"); break;
                case '>': b.Append(attribute ? ">" : "&gt;"); break;
                case '"': b.Append(attribute ? "&quot;" : "\""); break;
                default: b.Append(c); break;
            }
        }

        return b.ToString();
    }

    private void EmitChildren(List<TNode> children)
    {
        foreach (var child in Trim(children))
        {
            sb.Append(", ");
            EmitNode(child, nodePosition: false);
        }
    }

    private void EmitAttributes(TElement el, TAttribute? skip, string? baseClass = null, string? baseStyle = null, bool baseInMarkup = false)
    {
        var handlers = new List<TAttribute>();
        var splat = HasSplat(el, skip);
        if (splat)
        {
            // With @attributes, the element's own attributes go through the splat so source order decides who wins.
            // When the base class/style is the template's static one, already in the markup, the runtime skips
            // writing it again if the splat adds nothing to it.
            Sep();
            sb.Append(baseInMarkup && (baseClass is not null || baseStyle is not null) ? R : H)
                .Append("Splat(new global::NetWasm.UI.Content[] { ");
            noSep = true;
        }

        foreach (var a in el.Attributes)
        {
            if (a == skip || a.Name == "@ref")
            {
                continue;
            }

            if (binding.ModelBinding && foreachDepth == 0 && a.Name == "@bind" && !fieldIdsSet.Contains(a.Start)
                && LiteralId(el) is { } id)
            {
                // @bind on a form field gives the input the field's id, so labels, the error message and the ARIA
                // attributes agree. With model binding, an id written on the input becomes the field's id first, so it
                // is the one used. This is for an input inside @if or a component's content; see EmitFieldIds for the
                // rest. A label or FieldError written after the input gets the id; one before it gets the field's own.
                // Inside @foreach every row would get the same id, so there the field keeps its generated one. For a
                // value that isn't a field, it adds nothing.
                var name = "__nwId" + (boundIds++).ToString(CultureInfo.InvariantCulture);
                var value = Literal(id);
                Sep();
                User(
                    a.Code!,
                    "((object)(",
                    ") is global::NetWasm.UI.Forms.FormField " + name + " ? " + H + "Id(" + name + ".Id = " + value
                    + ") : default(global::NetWasm.UI.Content))",
                    sb);
            }

            if (a.IsDirective)
            {
                if (a.Name == "@attributes")
                {
                    Sep();
                    EmitSplatExpression(a);
                }
                else if (a.Name == "@bind" && !binding.ModelBinding)
                {
                    // Without <NetWasmUIModelBinding>: the binders as they were before model binding, so templates
                    // don't bring its code. The exception is a select: only BindSelect's browser module can apply the
                    // value again when options arrive, and write the first option when the value is empty.
                    Sep();
                    var radioValue = RadioValue(el, a);
                    var select = BinderFor(el) == "BindSelect";
                    sb.Append(H).Append("Spread(").Append(select || binding.Assigns(a.Start) ? R : H)
                        .Append(select ? "BindSelect(" : radioValue is null ? "Bind(" : "BindRadio(");
                    EmitBindTarget(a);
                    if (radioValue is not null)
                    {
                        // Selecting the button writes its own value attribute, so read it from the same source.
                        sb.Append(", () => ");
                        EmitStringValue(radioValue);
                    }

                    sb.Append("))");
                }
                else if (a.Name == "@bind")
                {
                    Sep();
                    var radioValue = RadioValue(el, a);
                    var options = BindOptionsOf(el);

                    // @bind:format and @bind:culture choose the formatted binder; the rest stay options.
                    var format = options.Find(o => o.Name == "@bind:format");
                    var culture = options.Find(o => o.Name == "@bind:culture");
                    options.RemoveAll(o => o == format || o == culture);
                    var binder = radioValue is not null ? "BindRadio" : BinderFor(el);
                    if (format is not null || culture is not null)
                    {
                        binder = FormattedBinder(el, binder, format ?? culture!);
                    }

                    // A radio button's or a checkbox's value attribute goes along as text: selecting the radio button
                    // writes it, and a checkbox with one can bind a list that holds it or not.
                    var value = radioValue ?? (binder == "BindCheckbox" ? ValueAttribute(el) : null);
                    sb.Append(H).Append("Spread(").Append(R).Append(binder).Append('(');
                    EmitBindTarget(a);
                    if (value is not null)
                    {
                        sb.Append(", () => ");
                        EmitStringValue(value);
                    }

                    if (binder == "BindFormatted")
                    {
                        // The format is text, as in Blazor (@bind:format="N2"); the culture is a C# expression.
                        sb.Append(", ");
                        EmitFormat(format);
                        sb.Append(", ");
                        if (culture is null)
                        {
                            sb.Append("null");
                        }
                        else
                        {
                            User(culture.Code!);
                        }
                    }

                    EmitBindOptions(options);
                    sb.Append("))");
                }
                else if (a.Name.StartsWith("@bind:", System.StringComparison.Ordinal))
                {
                    // Emitted with the element's @bind; BindOptionsOf checks it.
                    if (!binding.ModelBinding)
                    {
                        throw Unsupported($"'{a.Name}' needs model binding, which is opt-in for now: add <NetWasmUIModelBinding>true</NetWasmUIModelBinding> to the project file.", a.Start, a.Name.Length);
                    }

                    if (!el.Attributes.Exists(b => b.Name == "@bind"))
                    {
                        throw Structure($"'{a.Name}' needs '@bind' on the same element.", a.Start, a.Name.Length);
                    }
                }
                else if (a.Name.StartsWith("@bind.", System.StringComparison.Ordinal))
                {
                    // Vue writes modifiers as v-model.number; say what replaces each here rather than "unknown directive".
                    throw Unsupported(VueModifierMessage(a.Name, a.Name.Substring(6)), a.Start, a.Name.Length);
                }
                else if (a.Name.StartsWith("@on", System.StringComparison.Ordinal) && a.Name.Length > 3)
                {
                    handlers.Add(a);
                }
                else if (a.Name == "@key")
                {
                    throw Structure("'@key' is only allowed on the root element of an '@foreach' body.", a.Start, a.Name.Length);
                }
                else
                {
                    throw Unsupported($"Unknown directive attribute '{a.Name}' (supported: @attributes, @bind[:event|:after|:debounce|:format|:culture], @ref, @key, @on<event>[:preventDefault|:stopPropagation|:capture|:passive]).", a.Start, a.Name.Length);
                }

                continue;
            }

            Sep();
            EmitAttribute(a);
        }

        if (splat)
        {
            noSep = false;
            sb.Append(" }, ").Append(baseClass is null ? "null" : Literal(baseClass))
                .Append(", ").Append(baseStyle is null ? "null" : Literal(baseStyle)).Append(')');
        }

        EmitHandlers(handlers);
    }

    /// <summary>
    /// Whether the element's markup holds exactly the base class/style its splat joins: not when an attribute is
    /// given twice (in any case), since the browser keeps only the first one in the markup.
    /// </summary>
    private static bool BaseInMarkup(TElement el, TAttribute? skip)
    {
        var classes = 0;
        var styles = 0;
        foreach (var a in el.Attributes)
        {
            if (a == skip || a.IsDirective)
            {
                continue;
            }

            if (string.Equals(a.Name, "class", System.StringComparison.OrdinalIgnoreCase))
            {
                classes++;
            }
            else if (string.Equals(a.Name, "style", System.StringComparison.OrdinalIgnoreCase))
            {
                styles++;
            }
        }

        return classes <= 1 && styles <= 1;
    }

    /// <summary>
    /// Reports <c>NWUI003</c> when a package attribute (<c>NwUiElementAttributes</c>) has the name of an attribute
    /// written on the element, in any case, as HTML attribute names are. Neither is chosen silently: which one the
    /// browser keeps would depend on the element, and a package's attribute (a scope, say) or the author's own would be
    /// lost without a word. Directives aren't compared, nor <paramref name="notRendered"/> (NavLink's
    /// <c>activeClass</c>), which don't become attributes of the element; what an <c>@attributes</c> splat adds is known
    /// only at run time, and it is applied after the package attributes, as after the element's static ones.
    /// </summary>
    private void CheckElementAttributes(TElement el, TAttribute? skip, TAttribute? notRendered)
    {
        if (elementAttributes.Count == 0)
        {
            return;
        }

        foreach (var a in el.Attributes)
        {
            if (a == skip || a == notRendered || a.IsDirective)
            {
                continue;
            }

            foreach (var p in elementAttributes)
            {
                if (string.Equals(a.Name, p.Name, System.StringComparison.OrdinalIgnoreCase))
                {
                    throw Unsupported(
                        $"'{a.Name}' on <{el.Tag}> is also an attribute that a package puts on every element of this template (NwUiElementAttributes: '{p.Html}'), and neither is chosen over the other. "
                        + $"In the template, rename or remove '{a.Name}' here. In the package, use an attribute name of its own, such as 'data-<package>-…', which templates don't write. "
                        + "See docs/templates.md#attributes-on-every-element.",
                        a.Start,
                        a.Name.Length);
                }
            }
        }
    }

    private static bool HasSplat(TElement el, TAttribute? skip)
    {
        foreach (var a in el.Attributes)
        {
            if (a != skip && a.Name == "@attributes")
            {
                return true;
            }
        }

        return false;
    }

    private void EmitSplatExpression(TAttribute a)
    {
        sb.Append(H).Append("Splat(");
        User(a.Code ?? throw Parse("'@attributes' needs a value, e.g. @attributes=\"Attributes\".", a.Start, a.Name.Length));
        sb.Append(')');
    }

    /// <summary>Starts the next item of an argument or array list (no comma before the first array item).</summary>
    private void Sep()
    {
        if (noSep)
        {
            noSep = false;
        }
        else
        {
            sb.Append(", ");
        }
    }

    /// <summary>
    /// On a component tag, a name that starts lowercase or contains '-' (<c>class</c>, <c>aria-label</c>,
    /// <c>data-x</c>) is an HTML attribute for <c>Component.Attributes</c>; PascalCase names are properties.
    /// </summary>
    private static bool IsHtmlAttribute(string name) =>
        (name.Length > 0 && name[0] >= 'a' && name[0] <= 'z') || name.IndexOf('-') >= 0;

    /// <summary>
    /// For <c>@bind</c> on <c>&lt;input type="radio"&gt;</c>, the button's <c>value</c> attribute; otherwise <c>null</c>.
    /// A radio button's <c>value</c> is fixed: binding it to the signal would give every button of the group the
    /// signal's value, so <c>@bind</c> there compares the signal with the button's value instead.
    /// </summary>
    private static TAttribute? RadioValue(TElement el, TAttribute bind)
    {
        if (el.Tag != "input")
        {
            return null;
        }

        TAttribute? type = null;
        TAttribute? value = null;
        foreach (var a in (el.Origin ?? el).Attributes)
        {
            if (a.Name == "type")
            {
                type = a;
            }
            else if (a.Name == "value")
            {
                value = a;
            }
        }

        if (type is null || !type.HasValue || !IsLiteral(type) || !IsRadio(type))
        {
            return null;
        }

        if (value is null || !value.HasValue)
        {
            throw Structure(
                "'@bind' on a radio button needs a 'value' attribute: the value the bound signal takes when this button is selected.",
                bind.Start,
                bind.Name.Length);
        }

        return value;
    }

    private static bool IsRadio(TAttribute type) => IsType(type, "radio");

    private static bool IsType(TAttribute type, string name)
    {
        var text = new StringBuilder();
        foreach (var seg in type.Segments)
        {
            text.Append(Decode(seg.Text, seg.Start));
        }

        // HTML attribute values for type are matched without regard to ASCII case.
        return string.Equals(text.ToString().Trim(), name, System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The <c>@bind:event</c>, <c>@bind:after</c> and <c>@bind:debounce</c> attributes of an element with <c>@bind</c>.
    /// They become a <c>BindOptions</c>, so the element gets the binder that takes one.
    /// </summary>
    private static List<TAttribute> BindOptionsOf(TElement el)
    {
        var options = new List<TAttribute>();
        foreach (var a in el.Attributes)
        {
            if (!a.Name.StartsWith("@bind:", System.StringComparison.Ordinal))
            {
                continue;
            }

            var name = a.Name.Substring(6);
            if (name is "number" or "trim" or "lazy")
            {
                throw Unsupported(VueModifierMessage(a.Name, name), a.Start, a.Name.Length);
            }

            if (name != "event" && name != "after" && name != "debounce" && name != "format" && name != "culture")
            {
                throw Unsupported($"Unknown binding option '{a.Name}' (supported: {SupportedBindOptions}).", a.Start, a.Name.Length);
            }

            if (a.Code is null || a.Code.Code.Trim().Length == 0)
            {
                var example = name switch
                {
                    "event" => "change",
                    "after" => "Save",
                    "debounce" => "300",
                    "format" => "N2",
                    _ => "Culture",
                };
                throw Parse($"'{a.Name}' needs a value, e.g. {a.Name}=\"{example}\".", a.Start, a.Name.Length);
            }

            foreach (var other in options)
            {
                if (other.Name == a.Name)
                {
                    throw Structure($"'{a.Name}' is given twice.", a.Start, a.Name.Length);
                }
            }

            options.Add(a);
        }

        var evt = options.Find(o => o.Name == "@bind:event");
        var debounce = options.Find(o => o.Name == "@bind:debounce");
        if (evt is not null && debounce is not null && evt.Code!.Code.Trim().EndsWith("change", System.StringComparison.Ordinal))
        {
            throw Structure("'@bind:debounce' waits for typing to stop, so it can't be combined with '@bind:event=\"change\"', which writes only when the value is committed.", debounce.Start, debounce.Name.Length);
        }

        return options;
    }

    private void EmitBindOptions(List<TAttribute> options)
    {
        if (options.Count == 0)
        {
            return;
        }

        sb.Append(", new global::NetWasm.UI.BindOptions { ");
        var first = true;
        foreach (var a in options)
        {
            if (!first)
            {
                sb.Append(", ");
            }

            first = false;
            var name = a.Name.Substring(6);
            if (name == "event")
            {
                // A DOM event name, written as text: "input" or "change" ("oninput" and "onchange" too, as in Razor).
                var evt = a.Code!.Code.Trim();
                if (evt.StartsWith("on", System.StringComparison.Ordinal))
                {
                    evt = evt.Substring(2);
                }

                if (evt != "input" && evt != "change")
                {
                    throw Unsupported($"'@bind:event' is \"input\" or \"change\", not \"{a.Code.Code.Trim()}\".", a.Start, a.Name.Length);
                }

                sb.Append("Event = ").Append(Literal(evt));
            }
            else if (name == "after")
            {
                // Through TemplateRuntime.After, whose overloads take a method that returns nothing or a Task, so
                // @bind:after="SaveAsync" works as @bind:after="Save" does.
                // Code to run (@bind:after="Save(item)") becomes a lambda. AfterCall is for a call: when it returns the
                // handler, the call runs now, as MakeAfter(item) did before code was accepted.
                var run = HandlerCode.Of(a.Code!.Code);
                sb.Append("After = ").Append(R).Append(run is { MayReturnHandler: true } ? "AfterCall(" : "After(").Append(run?.Prefix);
                User(a.Code);
                sb.Append(run?.Suffix).Append(')');
            }
            else
            {
                sb.Append("Debounce = ");
                User(a.Code!);
            }
        }

        sb.Append(" }");
    }

    private const string SupportedBindOptions = "@bind:event, @bind:after, @bind:debounce, @bind:format, @bind:culture";

    /// <summary>
    /// What to write instead of a Vue <c>v-model</c> modifier given as <c>@bind:x</c> or <c>@bind.x</c>: the binder already
    /// reads numbers, and the other two have their own forms here.
    /// </summary>
    private static string VueModifierMessage(string attribute, string modifier) => modifier switch
    {
        "number" => $"'{attribute}' isn't needed: '@bind' reads a number when the bound value is a number (an int, double, decimal …).",
        "trim" => $"'{attribute}' isn't an option: trim in the bound expression, e.g. @bind=\"Name.Modify(new ModelModifier<string>(v => v.Trim()))\".",
        "lazy" => $"'{attribute}' isn't an option: use @bind:event=\"change\" to write when the value is committed.",
        _ => $"Unknown binding modifier '{attribute}': binding options are written '@bind:name' ({SupportedBindOptions}).",
    };

    /// <summary>
    /// <c>BindFormatted</c>, for <c>@bind:format</c> or <c>@bind:culture</c> on a text input or a textarea. Number, date,
    /// time, choice and contenteditable elements report an error: the browser reads their values in one fixed form, so a
    /// format or culture would break them.
    /// </summary>
    private static string FormattedBinder(TElement el, string binder, TAttribute option)
    {
        var textLike = el.Tag == "textarea" || (el.Tag == "input" && binder == "Bind" && !HasFixedForm(el));
        if (!textLike)
        {
            throw Structure(
                $"'{option.Name}' applies to text inputs and textareas only. Number, date and time inputs, selects, checkboxes and radio buttons read their values in one fixed form, whatever the culture.",
                option.Start,
                option.Name.Length);
        }

        return "BindFormatted";
    }

    // Input types whose value the browser holds in a fixed form; Bind handles the ones not in InputBinders.
    private static bool HasFixedForm(TElement el)
    {
        foreach (var a in (el.Origin ?? el).Attributes)
        {
            if (a.Name == "type" && a.HasValue && IsLiteral(a))
            {
                foreach (var type in new[] { "number", "range", "datetime-local", "color", "file", "hidden" })
                {
                    if (IsType(a, type))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The value <c>@bind</c> or <c>@bind-Prop</c> binds. A signal, form field or model goes as it is. Any other
    /// expression (a property such as <c>form.Name</c>, <c>rows[i].Title</c>) becomes a model that reads and assigns
    /// it, as Blazor's <c>@bind</c> does; which one an expression is comes from its type, found by
    /// <see cref="TemplateCompiler"/> in a first pass that emits <c>__NwUiProbe(expr, start)</c> instead.
    /// </summary>
    private void EmitBindTarget(TAttribute a)
    {
        var code = a.Code!;
        if (binding.Probe)
        {
            sb.Append(ProbeMethod).Append('(');
            User(code);
            sb.Append(", ").Append(a.Start.ToString(CultureInfo.InvariantCulture)).Append(')');
        }
        else if (binding.BindsSignal(a.Start))
        {
            // A [Reactive] property: the signal the generators put next to it (see ReactiveBinds).
            User(new Directive(ReactiveBinds.WithSignal(code.Code), code.Start));
        }
        else if (binding.Assigns(a.Start))
        {
            // Assigning the expression is checked by the C# compiler, so a value that can't be assigned (a method call,
            // a read-only property) is a build error on the template line.
            var (target, mayBeNull) = ReactiveBinds.Target(code.Code);
            Directive Piece((int Start, int Length) at) => new(code.Code.Substring(at.Start, at.Length), code.Start + at.Start);
            sb.Append(R).Append("Assign(() => ");
            if (mayBeNull is { } item && binding.IsConditional(a.Start, out var withDefault))
            {
                // 'item?.Name': C# reads null while there is no item, and assigns nothing then. A pattern instead of
                // 'item?.Name = value', which needs C# 14.
                sb.Append('(');
                User(Piece(target));
                sb.Append(withDefault ? ").GetValueOrDefault()" : ")!");
                sb.Append(", __nwuiValue => { if (");
                User(Piece(item));
                sb.Append(" is { } __nwuiItem) __nwuiItem.").Append(ReactiveBinds.BoundName(SyntaxFactory.ParseExpression(code.Code))!.Identifier.Text)
                    .Append(" = __nwuiValue; })");
                return;
            }

            User(code);
            sb.Append(", __nwuiValue => ");
            User(target.Length == code.Code.Trim().Length ? code : Piece(target));
            sb.Append(" = __nwuiValue)");
        }
        else
        {
            // The compiler may emit an attribute twice, when a generic tag infers its types from it.
            if (binding.ProblemAt(a.Start) is { } problem && !warnings.Any(w => w.Id == "NWUI006" && w.Start == code.Start))
            {
                warnings.Add(new TemplateException("NWUI006", problem, code.Start, code.Code.Length));
            }

            User(code);
        }
    }

    /// <summary>
    /// <c>@bind:format</c>'s value, as text (<c>@bind:format="N2"</c>), as in Blazor. Directive values drop a leading
    /// <c>@</c>, so a format can't name a C# member; a format chosen at run time goes through <c>Binding.BindFormatted</c>.
    /// </summary>
    private void EmitFormat(TAttribute? format) =>
        sb.Append(format is null ? "null" : Literal(format.Code!.Code.Trim()));

    /// <summary>The namespaces every template can use without an <c>@using</c>.</summary>
    internal const string DefaultUsings =
        "using System.Collections.Generic;\nusing System.Threading.Tasks;\nusing NetWasm.UI;\nusing NetWasm.UI.Forms;\nusing NetWasm.UI.Reactive;\nusing NetWasm.UI.Routing;\nusing static NetWasm.UI.Html;\n";

    /// <summary>The method the first pass wraps bound expressions in; <see cref="TemplateCompiler"/> reads its argument's type.</summary>
    internal const string ProbeMethod = "__NwUiProbe";

    /// <summary>
    /// The method the first pass wraps literal component property values in; <see cref="TemplateCompiler"/> reads the
    /// type of the property each is assigned to.
    /// </summary>
    internal const string LiteralProbeMethod = "__NwUiLiteral";

    /// <summary>The prefix of the generated methods that infer a generic tag's type arguments (<c>__nwInfer0</c>).</summary>
    internal const string InferMethodPrefix = "__nwInfer";

    /// <summary>
    /// Whether the template has a component property with a literal value that could convert to the property's type
    /// (see <see cref="LiteralType.MayConvert"/>): such a template is compiled with the compilation, to find the types.
    /// </summary>
    internal static bool HasTypedLiterals(IEnumerable<TNode> nodes)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); // see EmitNode
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TElement el:
                    if (el.IsComponent)
                    {
                        foreach (var a in el.Attributes)
                        {
                            if (!a.IsDirective && a.HasValue && !IsHtmlAttribute(a.Name) && a.Segments.Count > 0
                                && a.Segments.TrueForAll(s => !s.IsCode)
                                && LiteralType.MayConvert(string.Concat(a.Segments.ConvertAll(s => s.Text))))
                            {
                                return true;
                            }
                        }
                    }

                    if (HasTypedLiterals(el.Children))
                    {
                        return true;
                    }

                    break;
                case TIf branches:
                    foreach (var branch in branches.Branches)
                    {
                        if (HasTypedLiterals(branch.Body))
                        {
                            return true;
                        }
                    }

                    break;
                case TSwitch cases:
                    foreach (var c in cases.Cases)
                    {
                        if (HasTypedLiterals(c.Body))
                        {
                            return true;
                        }
                    }

                    break;
                case TForeach loop:
                    if (HasTypedLiterals(loop.Body))
                    {
                        return true;
                    }

                    break;
                case TRender { Fallback: { } fallback }:
                    if (HasTypedLiterals(fallback))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    /// <summary>
    /// The <c>TemplateRuntime</c> binder for <c>@bind</c> on this element (radio buttons aside): <c>BindMultiple</c>
    /// on a <c>&lt;select multiple&gt;</c>, <c>BindSelect</c> on another <c>&lt;select&gt;</c>, <c>BindCheckbox</c>,
    /// <c>BindDate</c>, <c>BindTime</c>, <c>BindMonth</c>, <c>BindWeek</c> and <c>BindFile</c> on inputs with that literal <c>type</c>,
    /// <c>BindText</c> on a <c>contenteditable</c> element, else <c>Bind</c>. Each has overloads for the signal or model the expression gives, and a
    /// <c>Signal&lt;string&gt;</c> keeps binding the element's text as before.
    /// </summary>
    private static string BinderFor(TElement el)
    {
        var editable = false;
        foreach (var a in (el.Origin ?? el).Attributes)
        {
            if (el.Tag == "select" && a.Name == "multiple")
            {
                return "BindMultiple";
            }

            if (a.Name == "contenteditable")
            {
                editable = true;
            }

            if (el.Tag == "input" && a.Name == "type" && a.HasValue && IsLiteral(a))
            {
                foreach (var (type, binder) in InputBinders)
                {
                    if (IsType(a, type))
                    {
                        return binder;
                    }
                }
            }
        }

        return el.Tag == "select" ? "BindSelect"
            : editable && el.Tag != "input" && el.Tag != "textarea" ? "BindText"
            : "Bind";
    }

    // Input types whose value has a form of its own. Every other type (text, number, range, color, email, …) uses Bind.
    private static readonly (string Type, string Binder)[] InputBinders =
    {
        ("checkbox", "BindCheckbox"),
        ("date", "BindDate"),
        ("time", "BindTime"),
        ("month", "BindMonth"),
        ("week", "BindWeek"),
        ("file", "BindFile"),
    };

    /// <summary>The element's <c>value</c> attribute with a value, if any.</summary>
    private static TAttribute? ValueAttribute(TElement el)
    {
        foreach (var a in (el.Origin ?? el).Attributes)
        {
            if (a.Name == "value" && a.HasValue)
            {
                return a;
            }
        }

        return null;
    }

    /// <summary>Emits an attribute's value as a non-null <c>string</c> expression.</summary>
    private void EmitStringValue(TAttribute a)
    {
        if (IsLiteral(a))
        {
            var text = new StringBuilder();
            foreach (var seg in a.Segments)
            {
                text.Append(Decode(seg.Text, seg.Start));
            }

            sb.Append(Literal(text.ToString()));
            return;
        }

        sb.Append('(');
        EmitInterpolated(a.Segments, AttrFormat);
        sb.Append(" ?? \"\")");
    }

    // The attributes of native elements with an address from the app's root (src="~/logo.svg"), found by BuildTemplate. The app
    // resolves them as it runs: only then is it known where it is served and which version it is.
    private readonly HashSet<TAttribute> assetAttributes = new();

    private static bool HasAssetUrl(TElement el, TAttribute a)
    {
        if (a.IsDirective || !a.HasValue || a.Segments.Count == 0)
        {
            return false;
        }

        if (a.Name.Equals("srcset", System.StringComparison.OrdinalIgnoreCase))
        {
            // Which of its addresses start with it is looked at when it is resolved.
            return a.Segments.Exists(static s => !s.IsCode && s.Text.IndexOf("~/", System.StringComparison.Ordinal) >= 0);
        }

        var tag = el.Tag.ToLowerInvariant();
        return !a.Segments[0].IsCode && a.Segments[0].Text.StartsWith("~/", System.StringComparison.Ordinal)
            && a.Name.ToLowerInvariant() switch
            {
                "src" or "poster" => true,
                "data" => tag == "object",
                // Not on <a>: a link is a route of the app, or an address people keep, which a version's isn't.
                "href" => tag is "link" or "image" or "use" or "feimage",
                _ => false,
            };
    }

    /// <summary>The value of an attribute that isn't a literal, as a <c>string?</c> expression.</summary>
    private void EmitAttributeText(TAttribute a)
    {
        if (!assetAttributes.Contains(a))
        {
            EmitInterpolated(a.Segments, AttrFormat);
            return;
        }

        sb.Append(a.Name.Equals("srcset", System.StringComparison.OrdinalIgnoreCase) ? R + "AssetSet(" : H + "Asset(");
        if (IsLiteral(a))
        {
            sb.Append(Literal(LiteralValue(a)));
        }
        else
        {
            EmitInterpolated(a.Segments, AttrFormat);
        }

        sb.Append(')');
    }

    private void EmitAttribute(TAttribute a)
    {
        var name = a.Name;
        var isValue = name == "value";
        if (assetAttributes.Contains(a) && IsLiteral(a))
        {
            sb.Append(H).Append("Attr(").Append(Literal(name)).Append(", ");
            EmitAttributeText(a);
            sb.Append(')');
            return;
        }

        if (!a.HasValue)
        {
            sb.Append(H).Append("Attr(").Append(Literal(name)).Append(", \"\")");
            return;
        }

        var allLiteral = true;
        foreach (var seg in a.Segments)
        {
            allLiteral &= !seg.IsCode;
        }

        if (allLiteral)
        {
            var text = new StringBuilder();
            foreach (var seg in a.Segments)
            {
                text.Append(Decode(seg.Text, seg.Start));
            }

            sb.Append(H).Append(isValue ? "Value(" : "Attr(" + Literal(name) + ", ").Append(Literal(text.ToString())).Append(')');
            return;
        }

        if (a.Segments.Count == 1 && BooleanAttributes.Contains(name))
        {
            sb.Append(name == "checked" ? H + "Checked(() => " : "global::NetWasm.UI.Attr.Toggle(" + Literal(name) + ", () => ");
            User(a.Segments[0]);
            sb.Append(')');
            return;
        }

        sb.Append(H).Append(isValue ? "Value(() => " : "Attr(" + Literal(name) + ", () => ");
        EmitAttributeText(a);
        if (isValue)
        {
            sb.Append(" ?? \"\"");
        }

        sb.Append(')');
    }

    /// <summary>Emits a <c>string?</c> expression for literal text mixed with <c>@expr</c> pieces.</summary>
    /// <param name="format"><c>Str</c>, or <see cref="AttrFormat"/> for HTML attribute values (<c>bool</c> becomes <c>"true"</c>/<c>"false"</c>).</param>
    private void EmitInterpolated(List<Segment> segments, string format = "Str")
    {
        if (segments.Count == 1)
        {
            sb.Append(R).Append(format).Append('(');
            User(segments[0]);
            sb.Append(')');
            return;
        }

        sb.Append("string.Concat(new string?[] { ");
        for (var i = 0; i < segments.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            var seg = segments[i];
            if (seg.IsCode)
            {
                sb.Append(R).Append(format).Append('(');
                User(seg);
                sb.Append(')');
            }
            else
            {
                sb.Append(Literal(Decode(seg.Text, seg.Start)));
            }
        }

        sb.Append(" })");
    }

    private static string EventOf(TAttribute a)
    {
        var spec = a.Name.Substring(3);
        var colon = spec.IndexOf(':');
        return EventName(colon < 0 ? spec : spec.Substring(0, colon));
    }

    private void EmitHandlers(List<TAttribute> attrs)
    {
        foreach (var (evt, a, flags, keys, only) in ResolveHandlers(attrs))
        {
            Sep();
            sb.Append(H).Append("On(").Append(Literal(evt)).Append(", ");
            if (only is not null)
            {
                sb.Append(R).Append("OnKeys(").Append(Literal(only)).Append(", ");
            }

            EmitHandler(a);
            if (only is not null)
            {
                sb.Append(')');
            }

            sb.Append(", (global::NetWasm.UI.Dom.ListenerFlags)").Append(flags.ToString(CultureInfo.InvariantCulture));
            if (keys is not null)
            {
                sb.Append(", ").Append(Literal(keys));
            }

            sb.Append(')');
        }
    }

    // A DOM event's handler: the value as written, or a lambda that runs it (HandlerCode).
    private void EmitHandler(TAttribute a)
    {
        if (CodeToRun(a.Code!.Code) is not { } run)
        {
            User(a.Code);
            return;
        }

        if (run.MayReturnHandler)
        {
            BeginHandler(a, "Handler");
        }

        EmitCode(a.Code, run);
        if (run.MayReturnHandler)
        {
            sb.Append(')');
        }
    }

    // The lambda around code to run. One that takes the event starts on the code's line: C# reports there that the event
    // has no value, or more than one.
    private void EmitCode(Directive code, HandlerCode run)
    {
        if (run.TakesEvent)
        {
            User(code, run.Prefix, string.Empty, sb);
        }
        else
        {
            sb.Append(run.Prefix);
            User(code);
        }

        sb.Append(run.Suffix);
    }

    /// <summary>
    /// The value of an event as code to run, or null for a handler. Code that uses <c>e</c>, <c>OnKey(e, post)</c>, takes
    /// the event under that name, unless the template or its class has something called that: then it means what it did.
    /// </summary>
    private HandlerCode? CodeToRun(string code) =>
        HandlerCode.Of(code) is not { } run ? null
            : run.WithEvent(code) is { } withEvent && !HasOwnE() ? withEvent
            : run;

    private TemplateFile? file;
    private string className = string.Empty;
    private bool? hasOwnE;

    // Decided for the whole template, not per scope: an 'e' anywhere else in it leaves the name alone.
    private bool HasOwnE() => hasOwnE ??= file is not null && (
        componentEvents.Contains(TemplateCompiler.CallbackMark + className + "." + HandlerCode.EventVariable)
        || componentEvents.Contains(TemplateCompiler.EverywhereE)
        || file.Usings.Exists(u => TemplateCompiler.StaticUsing(u.Code) is { } type && componentEvents.Contains(TemplateCompiler.StaticEntry(type)))
        || file.Usings.Exists(static u => u.Code.IndexOf('=') is > 0 and var i && u.Code.Substring(0, i).Trim() == HandlerCode.EventVariable)
        || file.Props.Exists(static p => p.Name.Code == HandlerCode.EventVariable)
        || file.Injects.Exists(static i => i.Name.Code == HandlerCode.EventVariable)
        || file.TypeParams.Exists(static t => t.Name.Code == HandlerCode.EventVariable)
        || file.CodeBlocks.Exists(static b => HandlerCode.HasWord(b.Code) && TemplateCompiler.DeclaresE(b.Code))
        || file.Nodes.Exists(DeclaresE));

    // A loop variable, a slot's context, an @ref, a variable of an @if condition, or a pattern of an @switch, whose
    // variables its body can use.
    private static bool DeclaresE(TNode node) => node switch
    {
        TElement e => e.Attributes.Exists(static a =>
                (a.Name == "context" && a.Segments.Count == 1 && a.Segments[0].Text.Trim() == HandlerCode.EventVariable)
                || (a.Name == "@ref" && a.Code?.Code.Trim() == HandlerCode.EventVariable))
            || e.Children.Exists(DeclaresE),
        TForeach f => HandlerCode.HasWord(f.Variable) || (f.Parts is { } parts && HandlerCode.HasWord(parts.Code)) || f.Body.Exists(DeclaresE),
        TIf i => i.Branches.Exists(static b => (b.Condition is { } condition && VariablesOf(condition).Exists(static v => v.Code.TrimStart('@') == HandlerCode.EventVariable))
            || b.Body.Exists(DeclaresE)),
        TSwitch s => s.Cases.Exists(static c => c.Labels.Exists(static l => HandlerCode.HasWord(l.Code)) || c.Body.Exists(DeclaresE)),
        TRender r => r.Fallback is { } fallback && fallback.Exists(DeclaresE),
        _ => false,
    };

    // As EmitHandler, for the event property of a component. The second argument is null, and has the property's type:
    // it tells C# which delegate to make, and that the event's own arguments are ignored.
    private void EmitEventHandler(TAttribute a, Directive code, HandlerCode run, string component, string property)
    {
        if (run.TakesEvent && !run.MayReturnHandler)
        {
            EmitCode(code, run);
            return;
        }

        BeginHandler(a, run.MayReturnHandler ? "Handler" : "Run");
        EmitCode(code, run);
        sb.Append(", false ? ").Append(component);
        User(new Directive(property, a.Start), ".", string.Empty, sb);
        sb.Append(": null)");
    }

    // The call is mapped to the attribute, so an error about the kind of handler points there.
    private void BeginHandler(TAttribute a, string method)
    {
        User(new Directive(R + method, a.Start));
        sb.Append('(');
    }

    // Each event's handler and listener flags, in the order the events first appear. Keys: whose default action the
    // listener prevents. Only: the keys the handler runs for (:keys), or null for all.
    private List<(string Event, TAttribute Handler, int Flags, string? Keys, string? Only)> ResolveHandlers(List<TAttribute> attrs)
    {
        var events = new List<string>();
        var handler = new Dictionary<string, TAttribute>();
        var flags = new Dictionary<string, int>();
        Dictionary<string, string>? keys = null;
        Dictionary<string, string>? only = null;
        var first = new Dictionary<string, TAttribute>();
        foreach (var a in attrs)
        {
            var spec = a.Name.Substring(3);
            var colon = spec.IndexOf(':');
            var evt = EventName(colon < 0 ? spec : spec.Substring(0, colon));
            if (evt.Length == 0)
            {
                throw Parse($"Missing event name in '{a.Name}'.", a.Start, a.Name.Length);
            }

            if (!first.ContainsKey(evt))
            {
                first[evt] = a;
                events.Add(evt);
                flags[evt] = evt == "submit" ? 1 : 0;
            }

            if (colon < 0)
            {
                if (a.Code is null)
                {
                    throw Parse($"'{a.Name}' needs a handler, e.g. {a.Name}=\"() => ...\".", a.Start, a.Name.Length);
                }

                if (handler.ContainsKey(evt))
                {
                    throw Structure($"Duplicate handler for '{evt}'.", a.Start, a.Name.Length);
                }

                handler[evt] = a;
                continue;
            }

            var modifier = spec.Substring(colon + 1);
            if (modifier == "preventKeys")
            {
                // The keys whose default action the listener prevents (ListenerFlags.PreventDefaultKeys = 64).
                var list = KeyList(a);
                if (keys is not null && keys.ContainsKey(evt))
                {
                    throw Structure($"Duplicate '{a.Name}'.", a.Start, a.Name.Length);
                }

                (keys ??= new Dictionary<string, string>(System.StringComparer.Ordinal))[evt] = list;
                flags[evt] |= 64;
                continue;
            }

            if (modifier == "keys")
            {
                if (evt is not ("keydown" or "keyup" or "keypress"))
                {
                    throw Unsupported($"'{a.Name}': only keydown, keyup and keypress have a key.", a.Start, a.Name.Length);
                }

                var list = KeyList(a, named: true);
                if (only is not null && only.ContainsKey(evt))
                {
                    throw Structure($"Duplicate '{a.Name}'.", a.Start, a.Name.Length);
                }

                (only ??= new Dictionary<string, string>(System.StringComparer.Ordinal))[evt] = list;
                continue;
            }

            int bit;
            if (modifier == "preventDefault")
            {
                bit = 1;
            }
            else if (modifier == "stopPropagation")
            {
                bit = 2;
            }
            else if (modifier == "capture")
            {
                bit = 8;
            }
            else if (modifier == "passive")
            {
                bit = 16;
            }
            else
            {
                throw Unsupported($"Unknown event modifier ':{modifier}' (supported: :preventDefault, :preventKeys, :keys, :stopPropagation, :capture, :passive).", a.Start, a.Name.Length);
            }

            var on = true;
            if (a.Code is not null)
            {
                var v = a.Code.Code.Trim();
                if (v != "true" && v != "false")
                {
                    throw Unsupported($"'{a.Name}' must be \"true\" or \"false\".", a.Start, a.Name.Length);
                }

                on = v == "true";
            }

            flags[evt] = on ? flags[evt] | bit : flags[evt] & ~bit;
        }

        var resolved = new List<(string Event, TAttribute Handler, int Flags, string? Keys, string? Only)>();
        foreach (var evt in events)
        {
            if (!handler.TryGetValue(evt, out var a))
            {
                var f = first[evt];
                throw Structure($"Modifier '{f.Name}' without an '@on{evt}' handler.", f.Start, f.Name.Length);
            }

            if ((flags[evt] & 16) != 0 && (flags[evt] & (1 | 64)) != 0)
            {
                var f = first[evt];
                throw Structure($"'@on{evt}' cannot be both :passive and :{((flags[evt] & 1) != 0 ? "preventDefault" : "preventKeys")}.", f.Start, f.Name.Length);
            }

            var prevented = keys is not null && keys.TryGetValue(evt, out var k) ? k : null;
            var handled = only is not null && only.TryGetValue(evt, out var o) ? o : null;
            if (handled is not null && (flags[evt] & 1) != 0)
            {
                // With :keys, :preventDefault is about those keys: preventing every key would also stop Tab and typing.
                flags[evt] = flags[evt] & ~1 | 64;
                prevented = prevented is null ? handled : handled + " " + prevented;
            }

            resolved.Add((evt, a, flags[evt], prevented, handled));
        }

        return resolved;
    }

    /// <summary>
    /// The value of an <c>@on…:preventKeys</c> or <c>@on…:keys</c> modifier: <c>KeyboardEvent.key</c> values separated by spaces, each
    /// with optional <c>Ctrl+</c>, <c>Alt+</c>, <c>Shift+</c> and <c>Meta+</c> prefixes, as dom.mjs reads them.
    /// Checked here so a typo fails the build rather than the page. With <paramref name="named"/> (<c>:keys</c>), so does a
    /// name no key has: the handler would never run. In <c>:preventKeys</c> such a name has always been accepted.
    /// </summary>
    private static string KeyList(TAttribute a, bool named = false)
    {
        var separators = new[] { ' ', '\t', '\r', '\n' };
        var text = a.Code?.Code.Trim(separators) ?? "";
        if (text.Length == 0)
        {
            throw Parse($"'{a.Name}' needs a list of keys, e.g. {a.Name}=\"ArrowUp ArrowDown Home End\".", a.Start, a.Name.Length);
        }

        // The parser drops one '@', so a key '@' at the start of the list is written '@@'.
        if (named && a.HasAt && text[0] != '@')
        {
            throw Unsupported($"'{a.Name}' takes the names of keys, not C#: write {a.Name}=\"Enter Space\" (and @@ for the key '@').", a.Start, a.Name.Length);
        }

        // Only the separators Listener.CheckKeys and dom.mjs split on: other whitespace or control characters are read
        // differently by .NET and JS (U+0085, U+FEFF), so the host could prevent a key this check never saw.
        foreach (var c in text)
        {
            if (System.Array.IndexOf(separators, c) < 0 && (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\uFEFF'))
            {
                throw Unsupported($"'{a.Name}' separates keys with U+{(int)c:X4}; use spaces, tabs or line breaks.", a.Start, a.Name.Length);
            }
        }

        var parts = text.Split(separators, System.StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var key = parts[i];
            var at = key.Length > 1 ? key.LastIndexOf('+', key.Length - 2) : -1;
            if (named)
            {
                // 'Shift + K' is three keys, the first of which exists.
                if (key is "Ctrl" or "Alt" or "Shift" or "Meta" && i + 1 < parts.Length && parts[i + 1] == "+")
                {
                    throw Unsupported($"'{a.Name}' separates keys with spaces: write '{key}+{(i + 2 < parts.Length ? parts[i + 2] : "K")}' without them.", a.Start, a.Name.Length);
                }

                var name = at > 0 ? key.Substring(at + 1) : key;
                if (!KeyNames.IsKey(name))
                {
                    var known = KeyNames.Closest(name);
                    throw Unsupported($"'{a.Name}': no key is called '{name}'"
                        + (known is not null ? $"; did you mean '{known}'?" : name.IndexOf(',') >= 0 ? "; separate keys with spaces, not commas." : " (the names are those of KeyboardEvent.key, such as Enter, Escape or ArrowUp)."),
                        a.Start, a.Name.Length);
                }
            }

            if (at <= 0)
            {
                continue;
            }

            foreach (var mod in key.Substring(0, at).Split('+'))
            {
                if (mod is not ("Ctrl" or "Alt" or "Shift" or "Meta"))
                {
                    throw Unsupported($"Unknown modifier '{mod}' in the key '{key}' of '{a.Name}' (Ctrl, Alt, Shift or Meta).", a.Start, a.Name.Length);
                }
            }
        }

        return string.Join(" ", parts);
    }

    private void EmitComponent(TElement el, bool nodePosition, TAttribute? skip = null)
    {
        if (el.Tag is "Link" or "NavLink")
        {
            EmitLink(el, skip);
            return;
        }

        if (el.Tag == "ErrorBoundary")
        {
            if (nodePosition)
            {
                throw Structure("<ErrorBoundary> cannot be the only content of a template or block; wrap it in an element.", el.Start, el.Tag.Length + 1);
            }

            EmitErrorBoundary(el);
            return;
        }

        if (el.Tag == "Suspense")
        {
            if (nodePosition)
            {
                throw Structure("<Suspense> cannot be the only content of a template or block; wrap it in an element.", el.Start, el.Tag.Length + 1);
            }

            EmitSuspense(el);
            return;
        }

        if (el.Tag == "Lazy" && IsBuiltInLazy(el))
        {
            if (nodePosition)
            {
                throw Structure("<Lazy> cannot be the only content of a template or block; wrap it in an element.", el.Start, el.Tag.Length + 1);
            }

            EmitLazy(el);
            return;
        }

        // Without a lowercase 'key' it is a component of that name, which an app may have had before this tag.
        if (el.Tag == "KeepAlive" && el.Attributes.Exists(static a => a.Name == "key"))
        {
            if (nodePosition)
            {
                throw Structure("<KeepAlive> cannot be the only content of a template or block; wrap it in an element.", el.Start, el.Tag.Length + 1);
            }

            EmitKeepAlive(el);
            return;
        }

        if (el.Tag == "DynamicComponent")
        {
            if (nodePosition)
            {
                throw Structure("<DynamicComponent> cannot be the only content of a template or block; wrap it in an element.", el.Start, el.Tag.Length + 1);
            }

            EmitDynamic(el, skip);
            return;
        }

        var slots = SlotsOf(el);
        var typeArgAttrs = new List<TAttribute>();
        var typeArgs = TypeArgumentsOf(el, typeArgAttrs, out var generic);

        // No type arguments on a generic tag: infer them from the attributes (see BeginInferred).
        List<InferredArg>? inferred = null;
        List<InferredArg>? hints = null;
        if (typeArgs is null)
        {
            inferred = PlanInference(el, generic!, skip, slots, out hints);
            foreach (var a in el.Attributes)
            {
                if (a.Name == "@ref")
                {
                    throw Structure($"'@ref' on <{el.Tag}> needs its type arguments, to type the field: add {TypeArgumentHint(generic!)}.", a.Start, a.Name.Length);
                }
            }
        }

        var refName = inferred is null ? RefOf(el, el.Tag + typeArgs) : null;
        if (refName is not null)
        {
            sb.Append('(').Append(refName).Append(" = ");
        }

        var any = false;

        // The tag's other attributes and slots. An explicit tag sets them in its object initializer ("Title = …,"). An
        // inferred tag passes them to the generated method as well, as parameters typed like their properties
        // (GenericComponent.Settable), so that the method sets everything in one object initializer too and the tag
        // costs what an explicit one does. Only a property whose type can't be written in this file is set after
        // construction, in the body of the lambda that TemplateRuntime.With runs on the instance ("__nwC.Title = …;").
        var rest = inferred is null ? null : new List<(string Prop, string Type)>();
        var late = false;

        // The property an attribute sets other than through inference, or null for one that sets none.
        string? RestProp(TAttribute a)
        {
            if (a == skip || a.Name == "@ref" || typeArgAttrs.Contains(a) || (inferred is not null && inferred.Exists(i => i.Attribute == a)))
            {
                return null;
            }

            return a.Name.StartsWith("@bind-", System.StringComparison.Ordinal) ? BindProp(el, a)
                : a.IsDirective && a.Name.StartsWith("@on", System.StringComparison.Ordinal) && a.Name.Length > 3 && DeclaredEvent(el.Tag, EventOf(a)) is { } declared ? "On" + declared
                : a.IsDirective || IsHtmlAttribute(a.Name) ? "Attributes"
                : a.Name;
        }

        // Events given code to run. An inferred tag sets them late: the type of the property, which the handler is made
        // for, is known only once the component exists. One that can't be set late keeps its value as written.
        // So does one that the tag sets twice, which is an error for C# to report.
        Dictionary<string, HandlerCode>? runs = null;
        var set = new HashSet<string>(inferred?.Select(static i => i.Prop) ?? Enumerable.Empty<string>(), System.StringComparer.Ordinal);
        foreach (var a in el.Attributes)
        {
            if (RestProp(a) is not { } restProp || restProp == "Attributes")
            {
                continue;
            }

            if (!set.Add(restProp))
            {
                runs?.Remove(restProp);
                continue;
            }

            if (a.Code is not null && a.IsDirective && a.Name.StartsWith("@on", System.StringComparison.Ordinal) && a.Name.Length > 3
                && DeclaredEvent(el.Tag, EventOf(a)) is { } evt && !IsWriteOnlyEvent(el.Tag, evt)
                && (inferred is null || !generic!.InitOnly.Contains("On" + evt))
                && CodeToRun(a.Code.Code) is { } run)
            {
                (runs ??= new(System.StringComparer.Ordinal))["On" + evt] = run;
            }
            else if (CallbackCode(el.Tag, a, inferred is null ? null : generic) is { } callback)
            {
                // OnPick="@Add(item)": the property form takes code as @onpick does.
                (runs ??= new(System.StringComparer.Ordinal))[a.Name] = callback;
            }
        }

        bool SetLate(string prop) => !generic!.Settable.ContainsKey(prop) || (runs is not null && runs.ContainsKey(prop));

        // Whether this pass emits the property: an explicit tag has one pass; an inferred tag passes the properties
        // with a known type to the method first, then sets the others late.
        bool InPass(string prop) => inferred is null || SetLate(prop) == late;

        void Assign(Directive name)
        {
            if (inferred is null)
            {
                sb.Append(any ? "," : string.Empty);
                User(name);
                sb.Append(" = ");
            }
            else if (!late)
            {
                rest!.Add((name.Code, generic!.Settable[name.Code]));
                sb.Append(", ");
            }
            else
            {
                sb.Append(" __nwC.");
                User(name);
                sb.Append(" = ");
            }

            any = true;
        }

        void EndAssign()
        {
            if (late)
            {
                sb.Append(';');
            }
        }

        void EmitRest()
        {
            var html = new List<TAttribute>();
            foreach (var a in el.Attributes)
            {
                if (RestProp(a) is not { } restProp || !InPass(restProp))
                {
                    continue;
                }

                if (a.Name.StartsWith("@bind-", System.StringComparison.Ordinal))
                {
                    // @bind-Value="x" hands the component x itself (a signal, field or model), so it can read and write it;
                    // with model binding, any other assignable value goes as a Model<T> over it (EmitBindTarget).
                    var prop = BindProp(el, a);
                    if (prop.Length == 0 || !CSharpScanner.IsIdentStart(prop[0]) || CSharpScanner.ScanIdent(prop, 0) != prop.Length || a.Code is null)
                    {
                        throw Parse("'@bind-' on a component needs a property name and a value, e.g. @bind-Value=\"name\".", a.Start, a.Name.Length);
                    }

                    Assign(new Directive(prop, a.Start + 6));
                    EmitBindTarget(a);
                    EndAssign();
                    continue;
                }

                if (a.IsDirective)
                {
                    var isHandler = a.Name.StartsWith("@on", System.StringComparison.Ordinal) && a.Name.Length > 3;
                    if (a.Name != "@attributes" && !isHandler)
                    {
                        throw Unsupported($"'{a.Name}' is not supported on components (supported: @attributes, @bind-<Prop>, @ref, @on<event>).", a.Start, a.Name.Length);
                    }

                    if (isHandler && DeclaredEvent(el.Tag, EventOf(a)) is { } declared)
                    {
                        // '@onchoose="Pick"' on a component that declares the event Choose sets its OnChoose property.
                        if (a.Name.IndexOf(':') >= 0)
                        {
                            throw Unsupported($"'{a.Name}': event modifiers apply to DOM events, and '{EventOf(a)}' is an event of <{el.Tag}>.", a.Start, a.Name.Length);
                        }

                        if (a.Code is null)
                        {
                            throw Parse($"'{a.Name}' needs a handler, e.g. {a.Name}=\"Pick\".", a.Start, a.Name.Length);
                        }

                        Assign(new Directive("On" + declared, a.Start));
                        if (runs is not null && runs.TryGetValue("On" + declared, out var run))
                        {
                            EmitEventHandler(a, a.Code, run, late ? "__nwC" : "default(" + el.Tag + typeArgs + ")!", "On" + declared);
                        }
                        else
                        {
                            User(a.Code);
                        }

                        EndAssign();
                        continue;
                    }

                    if (isHandler && a.Name.IndexOf(':') < 0)
                    {
                        WarnIfUndeclared(el, a);
                    }

                    html.Add(a);
                    continue;
                }

                if (IsHtmlAttribute(a.Name))
                {
                    html.Add(a);
                    continue;
                }

                Assign(new Directive(a.Name, a.Start));
                if (runs is not null && runs.TryGetValue(a.Name, out var code))
                {
                    EmitEventHandler(a, new Directive(a.Segments[0].Text, a.Segments[0].Start), code, late ? "__nwC" : "default(" + el.Tag + typeArgs + ")!", a.Name);
                }
                else if (IsReactiveProp(el.Tag, a.Name) || (generic is not null && generic.Props.TryGetValue(a.Name, out var info) && info.Reactive))
                {
                    EmitReactivePropValue(a);
                }
                else if (IsLibraryReactiveProp(el.Tag, a.Name) && !IsPropAsWritten(a))
                {
                    EmitReactivePropValue(a);
                }
                else
                {
                    EmitPropValue(a, typed: true);
                }

                EndAssign();
            }

            if (html.Count > 0)
            {
                if (inferred is null)
                {
                    sb.Append(any ? ", Attributes = new global::NetWasm.UI.Content[] { " : " Attributes = new global::NetWasm.UI.Content[] { ");
                }
                else if (!late)
                {
                    rest!.Add(("Attributes", generic!.Settable["Attributes"]));
                    sb.Append(", new global::NetWasm.UI.Content[] { ");
                }
                else
                {
                    sb.Append(" __nwC.Attributes = new global::NetWasm.UI.Content[] { ");
                }

                any = true;
                noSep = true;
                var handlers = new List<TAttribute>();
                foreach (var a in html)
                {
                    if (a.Name == "@attributes")
                    {
                        Sep();
                        EmitSplatExpression(a);
                    }
                    else if (a.IsDirective)
                    {
                        handlers.Add(a);
                    }
                    else
                    {
                        Sep();
                        EmitAttribute(a);
                    }
                }

                EmitHandlers(handlers);
                noSep = false;
                sb.Append(late ? " };" : " }");
            }

            foreach (var (name, start, context, body) in slots)
            {
                if (!InPass(name))
                {
                    continue;
                }

                Assign(new Directive(name, start));
                // Slot and Slot<T> each have a Content[] and a Content constructor. A plain lambda would be bound
                // against both, and since slots nest (a slot's content holds the next component's slot), the
                // compiler would bind the innermost one 2^depth times: about 2x compile time per nesting level.
                // So the lambda's delegate type is always pinned to the Content[] form.
                if (context is null && body.Count == 1 && body[0] is TText text && IsTextSlot(el.Tag, name))
                {
                    // Only text, for a slot whose component reads Slot.Text ([SlotText]; a select shows the chosen
                    // option's text with it): the Slot(string) form, and no lambda. Other slots keep the lambda, so
                    // templates that don't use such components compile as before.
                    sb.Append("new global::NetWasm.UI.Slot(").Append(Literal(Decode(text.Raw, text.Start))).Append(')');
                    EndAssign();
                    continue;
                }

                if (context is null)
                {
                    // A cast picks the constructor at any language version.
                    sb.Append("new global::NetWasm.UI.Slot((global::System.Func<global::NetWasm.UI.Content[]>)(() => new global::NetWasm.UI.Content[] {");
                }
                else
                {
                    // Target-typed: the property's Slot<T> gives the lambda parameter its type, which the
                    // emitter doesn't know, so it can't cast. An explicit return type (C# 10, like the
                    // file-scoped namespace above) rules out the Content constructor without binding the body.
                    sb.Append("new(global::NetWasm.UI.Content[] (");
                    User(context);
                    sb.Append(") => new global::NetWasm.UI.Content[] {");
                }

                for (var i = 0; i < body.Count; i++)
                {
                    sb.Append(i == 0 ? " " : ", ");
                    EmitNode(body[i], nodePosition: false);
                }

                // Closes the array and the lambda; the plain form also closes the cast's parentheses.
                sb.Append(context is null ? " }))" : " })");
                EndAssign();
            }
        }

        if (inferred is null)
        {
            // The type name maps to the tag, so a C# error about it (no such component) points at the template rather than
            // at the generated file. A span #line maps column 5 of the next line, after "new ", to the tag name.
            var (tagLine, tagColumn) = lines.Position((el.Origin ?? el).TagStart);
            sb.Append("\n#line (").Append((tagLine + 1).ToString(CultureInfo.InvariantCulture)).Append(',').Append((tagColumn + 1).ToString(CultureInfo.InvariantCulture))
                .Append(")-(").Append((tagLine + 1).ToString(CultureInfo.InvariantCulture)).Append(',').Append((tagColumn + el.Tag.Length).ToString(CultureInfo.InvariantCulture))
                .Append(") 5 \"").Append(path).Append("\"\n");
            lineHidden = false;
            sb.Append("new ").Append(el.Tag).Append(typeArgs);
            var dot = el.Tag.LastIndexOf('.');
            if (injectedConstructors is not null && injectedConstructors.TryGetValue(dot < 0 ? el.Tag : el.Tag.Substring(dot + 1), out var parameters))
            {
                sb.Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    sb.Append(i == 0 ? string.Empty : ", ").Append("global::NetWasm.UI.Html.Inject<").Append(parameters[i]).Append(">()");
                }

                sb.Append(')');
            }

            sb.Append(" {");
            Hidden();
            EmitRest();
            sb.Append(any ? " }" : "}");
        }
        else
        {
            // Anything set late (a property whose type the method can't name) needs the With lambda.
            var hasLate = slots.Exists(slot => !generic!.Settable.ContainsKey(slot.Name));
            foreach (var a in el.Attributes)
            {
                hasLate |= RestProp(a) is { } p && SetLate(p);
            }

            if (hasLate)
            {
                sb.Append(R).Append("With(");
            }

            var factory = BeginInferred(el, generic!, inferred, hints?.Count ?? 0);
            EmitRest();
            EndInferred(el, generic!, inferred, factory, rest!, hints);
            if (hasLate)
            {
                sb.Append(", __nwC => {");
                late = true;
                EmitRest();
                sb.Append(" })");
            }
        }

        if (refName is not null)
        {
            sb.Append(')');
        }

        if (nodePosition)
        {
            sb.Append(".Render()");
        }
    }

    // ---- generic type inference ----

    /// <summary>An attribute of an inferred tag that is passed to the generated generic method.</summary>
    private sealed class InferredArg
    {
        public InferredArg(TAttribute attribute, string prop, InferableProp info, bool bind)
        {
            Attribute = attribute;
            Prop = prop;
            Info = info;
            Bind = bind;
        }

        public TAttribute Attribute { get; }
        public string Prop { get; }
        public InferableProp Info { get; }
        public bool Bind { get; }

        /// <summary>
        /// A <c>Prop&lt;X&gt;</c> given an <c>@expr</c> or <c>@bind-</c>: passed as a getter, so the method takes
        /// <c>Func&lt;X&gt;</c>. (A literal or a bare attribute is a plain value.)
        /// </summary>
        public bool Getter => Info.Reactive && (Bind || (Attribute.HasValue && !IsLiteral(Attribute)));

        /// <summary>
        /// A <c>Prop&lt;X&gt;</c> given <c>@bind-</c> with an expression that has a type: passed as
        /// <c>TemplateRuntime.BoundSignal.Of(expr)</c>, which reads the signal or <c>Prop</c> it is given, rather than
        /// <c>Of(() =&gt; expr)</c>. Not for a <c>Prop</c> of a signal or a <c>Prop</c>, where the explicit tag keeps the value as it is.
        /// </summary>
        public bool BoundProp => Bind && Info.Reactive && Kind == InferenceKind.Typed && !IsSignalOrPropType(Info.Type);

        /// <summary>The attribute's C# expression, or null for a literal, a bare attribute or text mixed with code.</summary>
        public string? Code => Bind ? Attribute.Code?.Code
            : Attribute.HasValue && Attribute.Segments.Count == 1 && Attribute.Segments[0].IsCode ? Attribute.Segments[0].Text : null;

        /// <summary>What C# can learn from the argument: see <see cref="InferenceKindOf"/>.</summary>
        public InferenceKind Kind => Code is { } code ? InferenceKindOf(code) : InferenceKind.Typed;
    }

    /// <summary>What C# method type inference can learn from an argument expression.</summary>
    private enum InferenceKind
    {
        /// <summary>An expression with a type (a variable, a call, a literal): every position of the parameter type.</summary>
        Typed,

        /// <summary>An implicitly typed lambda: only a <c>Func</c>'s return type; its parameters take their types from it.</summary>
        Lambda,

        /// <summary><c>null</c>, <c>default</c> or a target-typed <c>new(…)</c>: nothing.</summary>
        Nothing,
    }

    /// <summary>
    /// Classifies an attribute expression for <see cref="PlanInference"/>. Text-based (the generator has no semantic
    /// model): a lambda is <c>x =&gt;</c>, <c>(x, y) =&gt;</c>, <c>async</c>/<c>static</c> forms or <c>delegate</c>, after
    /// outer parentheses are removed. A lambda with explicit parameter types would infer more; it's counted as a
    /// lambda, which only errs on the side of asking for the type arguments.
    /// </summary>
    private static InferenceKind InferenceKindOf(string code)
    {
        var c = StripOuterParens(code);
        if (c is "null" or "default" || Regex.IsMatch(c, @"^new\s*\("))
        {
            return InferenceKind.Nothing;
        }

        return Regex.IsMatch(c, @"^(?:(?:async|static)\s+)*(?:[A-Za-z_]\w*|\([^()]*\))\s*=>") || Regex.IsMatch(c, @"^(?:(?:async|static)\s+)*delegate\b")
            ? InferenceKind.Lambda
            : InferenceKind.Typed;
    }

    /// <summary>
    /// The expression without the parentheses around all of it, and trimmed: <c>((x =&gt; x))</c> → <c>x =&gt; x</c>,
    /// while <c>(a) + (b)</c> and <c>(x) =&gt; x</c> stay as they are. One pass pairs the parentheses first, so that
    /// deep nesting (<c>((((…))))</c> in a long attribute) costs linear time rather than a rescan per level.
    /// </summary>
    internal static string StripOuterParens(string code)
    {
        var c = code.Trim();
        var match = new int[c.Length];
        var open = new Stack<int>();
        for (var i = 0; i < c.Length; i++)
        {
            match[i] = -1;
            if (c[i] == '(')
            {
                open.Push(i);
            }
            else if (c[i] == ')' && open.Count > 0)
            {
                match[open.Pop()] = i;
            }
        }

        var lo = 0;
        var hi = c.Length - 1;
        while (lo < hi && c[lo] == '(' && match[lo] == hi)
        {
            lo++;
            hi--;
            while (lo <= hi && char.IsWhiteSpace(c[lo]))
            {
                lo++;
            }

            while (hi >= lo && char.IsWhiteSpace(c[hi]))
            {
                hi--;
            }
        }

        return c.Substring(lo, hi - lo + 1);
    }

    /// <summary>An <see cref="InferableProp.Type"/> that is a <c>Model&lt;X&gt;</c>: passed through <c>TemplateRuntime.ModelOf</c>.</summary>
    private static bool IsModelType(string type) =>
        type.StartsWith("global::NetWasm.UI.Model<", System.StringComparison.Ordinal);

    /// <summary>
    /// A <c>Prop&lt;X&gt;</c>'s <c>X</c> that is itself a signal or a <c>Prop</c> (<c>Prop&lt;IReadOnlySignal&lt;T&gt;&gt;</c>).
    /// Text-based, so a user's own <c>IReadOnlySignal</c> type isn't recognised (its tag gets CS0411 at the tag and
    /// needs its type arguments).
    /// </summary>
    private static bool IsSignalOrPropType(string type) =>
        Regex.IsMatch(type, @"^global::NetWasm\.UI\.(?:Reactive\.(?:Signal|IReadOnlySignal|Computed)|Prop)<");

    /// <summary>
    /// The part of an inferring argument's parameter type that C# can fix type parameters from: all of it for a typed
    /// expression, a <c>Func</c>'s return type for a lambda, and none for <c>null</c> or <c>new(…)</c>. A getter
    /// (<c>Func&lt;X&gt;</c> wrapping the expression) learns all of <c>X</c> only when the expression has a type.
    /// </summary>
    private static string? InferablePart(InferredArg arg)
    {
        switch (arg.Kind)
        {
            case InferenceKind.Typed:
                return arg.Info.Type;
            case InferenceKind.Lambda when !arg.Getter:
                const string Func = "global::System.Func<";
                // A nullable Func (Func<TItem, string>? Format) infers the same: the annotation doesn't take part.
                var type = arg.Info.Type.EndsWith("?", System.StringComparison.Ordinal) ? arg.Info.Type.Substring(0, arg.Info.Type.Length - 1) : arg.Info.Type;
                if (!type.StartsWith(Func, System.StringComparison.Ordinal) || !type.EndsWith(">", System.StringComparison.Ordinal))
                {
                    return null;
                }

                // The last top-level type argument: Func<TItem, string> → string.
                var args = type.Substring(Func.Length, type.Length - Func.Length - 1);
                var depth = 0;
                var last = 0;
                for (var i = 0; i < args.Length; i++)
                {
                    switch (args[i])
                    {
                        case '<' or '(' or '[':
                            depth++;
                            break;
                        case '>' or ')' or ']':
                            depth--;
                            break;
                        case ',' when depth == 0:
                            last = i + 1;
                            break;
                    }
                }

                return args.Substring(last);
            default:
                return null;
        }
    }

    /// <summary>
    /// The attributes a generic tag without type arguments infers them from: those whose property type mentions a
    /// type parameter. Throws when they don't cover every type parameter (counting only the positions C# can infer
    /// from: see <see cref="InferablePart"/>), when a required property isn't set when the component is created, or
    /// when an <c>init</c>-only one is set after it: an inferred tag sets an attribute or slot after construction only
    /// when the generated method can't name its property's type (<see cref="GenericComponent.Settable"/>).
    /// <paramref name="hints"/> are the calls given to <c>On…</c> properties that can return a handler, whose type then
    /// takes part in the inference (<see cref="EndInferred"/>).
    /// </summary>
    private List<InferredArg> PlanInference(TElement el, GenericComponent generic, TAttribute? skip, List<(string Name, int Start, Directive? Context, List<TNode> Body)> slots, out List<InferredArg>? hints)
    {
        hints = null;
        var plan = new List<InferredArg>();
        var covered = new HashSet<string>(System.StringComparer.Ordinal);
        List<InferredArg>? callbacks = null;
        var coveredByCallbacks = new HashSet<string>(System.StringComparer.Ordinal);
        string? reason = null;
        if (!generic.CanInfer)
        {
            reason = "a constraint of its type parameters names a type this template can't see";
        }
        else
        {
            foreach (var a in el.Attributes)
            {
                if (a == skip)
                {
                    continue;
                }

                var bind = a.Name.StartsWith("@bind-", System.StringComparison.Ordinal);
                var prop = bind ? BindProp(el, a) : !a.IsDirective && !IsHtmlAttribute(a.Name) ? a.Name : null;
                if (prop is null || !generic.Props.TryGetValue(prop, out var info) || (bind && a.Code is null))
                {
                    continue;
                }

                var arg = new InferredArg(a, prop, info, bind);
                plan.Add(arg);
                var callback = CallbackCode(el.Tag, a, generic);
                var isCallback = callback is not null;
                if (isCallback)
                {
                    (callbacks ??= new()).Add(arg);
                    if (callback is { MayReturnHandler: true, TakesEvent: false } && (hints?.Count ?? 0) < MaxHints)
                    {
                        (hints ??= new()).Add(arg);
                    }
                }

                // Only positions C# can fix a type parameter from count: KeyOf="@(f => f.Name)" doesn't fix TItem
                // in Func<TItem, string>, and Value="@null" fixes nothing. Such an argument still goes to the method
                // and takes its type once another argument has fixed the type parameter.
                if (InferablePart(arg) is { } part)
                {
                    foreach (var t in generic.TypeParams)
                    {
                        if (Regex.IsMatch(part, @"\b" + Regex.Escape(t) + @"\b"))
                        {
                            (isCallback ? coveredByCallbacks : covered).Add(t);
                        }
                    }
                }
            }

            // OnPick="@Add(item)" is code to run and says nothing about the types: it is set once the others have fixed them.
            // When they don't, it can only be a call that returns the handler, whose type does.
            if (callbacks is not null)
            {
                if (System.Array.TrueForAll(generic.TypeParams, covered.Contains))
                {
                    plan.RemoveAll(callbacks.Contains);
                }
                else
                {
                    covered.UnionWith(coveredByCallbacks);
                    hints = null;
                }
            }

            foreach (var t in generic.TypeParams)
            {
                if (!covered.Contains(t))
                {
                    reason = generic.Props.Count == 0
                        ? "none of its properties is known to use them"
                        : $"no attribute here sets a property that uses '{t}' ({string.Join(", ", new SortedSet<string>(generic.Props.Keys, System.StringComparer.Ordinal))})";
                    break;
                }
            }

            // What the tag sets in the method's object initializer: the inferring attributes, and the other attributes and
            // slots whose property type the method can name. The rest is set after construction (TemplateRuntime.With),
            // which neither a required nor an init-only property allows (CS9035 or CS8852 in generated code).
            var atCreation = new HashSet<string>(System.StringComparer.Ordinal);
            var later = new List<string>();
            foreach (var p in plan)
            {
                atCreation.Add(p.Prop);
            }

            foreach (var a in el.Attributes)
            {
                var name = a.Name.StartsWith("@bind-", System.StringComparison.Ordinal) ? BindProp(el, a)
                    : !a.IsDirective && !IsHtmlAttribute(a.Name) ? a.Name : null;
                if (a != skip && name is not null && !plan.Exists(p => p.Attribute == a))
                {
                    (generic.Settable.ContainsKey(name) ? (ICollection<string>)atCreation : later).Add(name);
                }
            }

            foreach (var slot in slots)
            {
                (generic.Settable.ContainsKey(slot.Name) ? (ICollection<string>)atCreation : later).Add(slot.Name);
            }

            if (reason is null)
            {
                foreach (var r in new SortedSet<string>(generic.Required, System.StringComparer.Ordinal))
                {
                    if (!atCreation.Contains(r))
                    {
                        reason = $"its required property '{r}' must be set when it's created";
                        break;
                    }
                }
            }

            if (reason is null)
            {
                foreach (var name in later)
                {
                    if (generic.InitOnly.Contains(name))
                    {
                        reason = $"its property '{name}' is init-only, and its type can't be written here, so an inferred tag sets it after it's created";
                        break;
                    }
                }
            }
        }

        if (reason is not null)
        {
            throw Structure($"<{el.Tag}> is generic; give its type arguments: {TypeArgumentHint(generic)}. They can't be inferred here: {reason}.", el.Start, el.Tag.Length + 1);
        }

        return plan;
    }

    private static string TypeArgumentHint(GenericComponent generic) =>
        string.Join(", ", System.Array.ConvertAll(generic.TypeParams, n => n + "=\"…\""));

    /// <summary>
    /// Emits <c>__nwInferN(args</c> for the inferring attributes and reserves the generic method it calls (see
    /// <see cref="EndInferred"/>, which adds it once the tag's other attributes and slots have been passed too):
    /// <code>
    /// private static DataList&lt;__nwTItem&gt; __nwInfer0&lt;__nwTItem&gt;(Signal&lt;IReadOnlyList&lt;__nwTItem&gt;&gt; __nwA0, string __nwR0) where __nwTItem : notnull
    ///     =&gt; new DataList&lt;__nwTItem&gt; { Items = __nwA0, Label = __nwR0 };
    /// </code>
    /// C# infers the method's type arguments from the arguments, which <c>new DataList&lt;?&gt;</c> can't. The type
    /// parameters are renamed so that they can't clash with a generic parent's own. A <c>Prop&lt;X&gt;</c> given an
    /// <c>@expr</c> is passed as <c>TemplateRuntime.SignalGetter.Of(() =&gt; expr)</c>, a <c>Func</c> of the
    /// expression's type or, for a signal, of its value's type; the method wraps it in <c>new Prop&lt;X&gt;(…)</c>. A
    /// <c>Prop&lt;X&gt;</c> given <c>@bind-</c> is passed as <c>TemplateRuntime.BoundSignal.Of(expr)</c>, a getter of the
    /// signal's (or <c>Prop</c>'s) value, without a lambda around the expression. The method name is mapped to the tag with <c>#line</c>, so a C#
    /// error on the call points at the template. Returns the method's index.
    /// </summary>
    private int BeginInferred(TElement el, GenericComponent generic, List<InferredArg> plan, int hintCount)
    {
        // Reserved now: a slot passed to this method may hold inferred tags of its own, which add theirs meanwhile.
        var index = factories.Count;
        factories.Add(string.Empty);
        var name = InferMethodPrefix + index.ToString(CultureInfo.InvariantCulture);

        // Mapped to the tag, so that a CS0411 the checks above didn't foresee points at the template, not the .g.cs.
        User(new Directive(name, el.Start + 1), hintCount == 0 ? string.Empty : HintClass(index, hintCount) + ".", string.Empty, sb);
        sb.Append('(');
        for (var i = 0; i < plan.Count; i++)
        {
            sb.Append(i == 0 ? string.Empty : ", ");
            var a = plan[i].Attribute;
            if (plan[i].BoundProp)
            {
                // @bind-Value="count": BoundSignal.Of(count) reads the signal (or Prop) itself, as the explicit tag's
                // conversion does, rather than through a lambda that re-reads the expression. ".Of" is mapped to the
                // attribute: an expression that is neither gets its error there.
                sb.Append(R).Append("BoundSignal");
                User(new Directive("Of", a.Start), ".", string.Empty, sb);
                sb.Append('(');
                User(a.Code!);
                sb.Append(')');
            }
            else if (plan[i].Getter && plan[i].Kind == InferenceKind.Typed && !IsSignalOrPropType(plan[i].Info.Type))
            {
                // SignalGetter.Of: a getter of a signal or a Prop gives Func<value type>, like new Prop<X>(() => signal)
                // does on an explicit tag; anything else stays Func<expression type> (see TemplateRuntime.Getter).
                // Not for a Prop<Signal<T>> (or Prop<Prop<T>>): there the explicit tag keeps the signal itself, as
                // the plain getter below does.
                // ".Of" is mapped to the attribute: an expression with no type (a method group) gets CS0411 on Of,
                // which would otherwise land under #line hidden, at no useful place.
                sb.Append(R).Append("SignalGetter");
                User(new Directive("Of", a.Start), ".", string.Empty, sb);
                sb.Append("(() => ");
                if (plan[i].Bind)
                {
                    User(a.Code!);
                }
                else
                {
                    EmitPropValue(a);
                }

                sb.Append(')');
            }
            else if (plan[i].Getter)
            {
                // A lambda or null: no type of its own, so nothing to look through; it takes Func<X> once X is fixed.
                // Or a Prop whose value type is itself a signal or a Prop: Func<X> matches the expression's own type.
                sb.Append("() => ");
                if (plan[i].Bind)
                {
                    User(a.Code!);
                }
                else
                {
                    EmitPropValue(a);
                }
            }
            else if (plan[i].Bind && (binding.ModelBinding || IsModelType(plan[i].Info.Type)))
            {
                // As on an explicit tag (EmitRest): with model binding, an assignable value goes as a Model<T> over it,
                // so a Model<T> property infers T from it. A signal, field or model given to one goes through ModelOf,
                // with model binding or without, since C# infers nothing through their conversions to Model<T>;
                // ".ModelOf" is mapped to the attribute.
                if (!binding.Probe && !binding.Assigns(a.Start) && IsModelType(plan[i].Info.Type))
                {
                    sb.Append("global::NetWasm.UI.TemplateRuntime");
                    User(new Directive("ModelOf", a.Start), ".", string.Empty, sb);
                    sb.Append('(');
                    EmitBindTarget(a);
                    sb.Append(')');
                }
                else
                {
                    EmitBindTarget(a);
                }
            }
            else if (plan[i].Bind)
            {
                EmitBindTarget(a);
            }
            else
            {
                EmitPropValue(a);
            }
        }

        return index;
    }

    /// <summary>
    /// Closes the call <see cref="BeginInferred"/> opened, after the tag's other attributes and slots were passed as
    /// <paramref name="rest"/>, and adds the method: the inferring parameters, then one per other property.
    /// </summary>
    /// <remarks>
    /// A call given to an <c>On…</c> property is set later, as code to run (<c>TemplateRuntime.With</c>). When it returns
    /// a handler instead, the handler's type counts for the inference like any argument's: <c>OnPick="@MakeLong()"</c>
    /// makes <c>T</c> a <c>long</c> although <c>Value</c> is an <c>int</c>. Only the call's type tells the two apart, so the
    /// method gets an overload for each, and the call as a lambda (<paramref name="hints"/>) that nothing runs. The overload
    /// for a handler is in a derived class: C# uses it when it fits, where between two of one class it finds the other
    /// better for <c>Value</c> and reports an ambiguity (as with <c>TemplateRuntime.SignalGetter</c>).
    /// </remarks>
    private void EndInferred(TElement el, GenericComponent generic, List<InferredArg> plan, int index, List<(string Prop, string Type)> rest, List<InferredArg>? hints)
    {
        string Rename(string text)
        {
            foreach (var t in generic.TypeParams)
            {
                text = Regex.Replace(text, @"\b" + Regex.Escape(t) + @"\b", "__nw" + t);
            }

            return text;
        }

        var name = InferMethodPrefix + index.ToString(CultureInfo.InvariantCulture);
        var typeArgs = "<" + string.Join(", ", System.Array.ConvertAll(generic.TypeParams, t => "__nw" + t)) + ">";
        var f = new StringBuilder();
        f.Append("\n    // Infers the type arguments of <").Append(el.Tag).Append("> at line ")
            .Append((lines.Position(el.Start).Line + 1).ToString(CultureInfo.InvariantCulture)).Append(".\n");
        var start = f.Length;
        f.Append("    private static ").Append(el.Tag).Append(typeArgs).Append(' ').Append(name).Append(typeArgs).Append('(');
        for (var i = 0; i < plan.Count; i++)
        {
            var type = Rename(plan[i].Info.Type);
            f.Append(i == 0 ? string.Empty : ", ")
                .Append(plan[i].Getter ? "global::System.Func<" + type + ">" : type)
                .Append(" __nwA").Append(i.ToString(CultureInfo.InvariantCulture));
        }

        for (var i = 0; i < rest.Count; i++)
        {
            f.Append(", ").Append(Rename(rest[i].Type)).Append(" __nwR").Append(i.ToString(CultureInfo.InvariantCulture));
        }

        var hintsAt = f.Length;
        f.Append(')').Append(Rename(generic.Constraints)).Append("\n        => new ").Append(el.Tag).Append(typeArgs).Append(" {");
        for (var i = 0; i < plan.Count; i++)
        {
            var arg = "__nwA" + i.ToString(CultureInfo.InvariantCulture);
            f.Append(i == 0 ? " " : ", ").Append(plan[i].Prop).Append(" = ")
                .Append(plan[i].Getter ? "new global::NetWasm.UI.Prop<" + Rename(plan[i].Info.Type) + ">(" + arg + ")" : arg);
        }

        for (var i = 0; i < rest.Count; i++)
        {
            f.Append(", ").Append(rest[i].Prop).Append(" = __nwR").Append(i.ToString(CultureInfo.InvariantCulture));
        }

        f.Append(" };\n");
        if (hints is null)
        {
            factories[index] = f.ToString();
            sb.Append(')');
            return;
        }

        // One overload per combination: bit h of 'which' set, call h returns a handler. Each class has those with one more
        // handler than its base, so if two of one class fit, so does one further down.
        var method = f.ToString(start, f.Length - start).Replace("    private static ", "    internal static ");
        hintsAt += "internal".Length - "private".Length - start;
        f.Length = start;
        for (var handlers = 0; handlers <= hints.Count; handlers++)
        {
            f.Append("    private class ").Append(HintClass(index, handlers)).Append(handlers == 0 ? string.Empty : " : " + HintClass(index, handlers - 1)).Append("\n    {\n");
            for (var which = 0; which < 1 << hints.Count; which++)
            {
                if ((which & 1) + (which >> 1 & 1) + (which >> 2) != handlers)
                {
                    continue;
                }

                f.Append(method, 0, hintsAt);
                for (var h = 0; h < hints.Count; h++)
                {
                    var type = Rename(hints[h].Info.Type);
                    f.Append(", ").Append((which >> h & 1) == 0 ? "global::System.Action" : "global::System.Func<" + type + (type.EndsWith("?", System.StringComparison.Ordinal) ? ">" : "?>"))
                        .Append(" __nwH").Append(h.ToString(CultureInfo.InvariantCulture));
                }

                f.Append(method, hintsAt, method.Length - hintsAt);
            }

            f.Append("    }\n");
        }

        factories[index] = f.ToString();
        foreach (var hint in hints)
        {
            sb.Append(", () => ");
            User(hint.Attribute.Segments[0]);
        }

        sb.Append(')');
    }

    // Each doubles the overloads of the generated method. A tag with more such calls takes its types from the first ones.
    private const int MaxHints = 3;

    private static string HintClass(int index, int handlers) =>
        InferMethodPrefix + index.ToString(CultureInfo.InvariantCulture) + "H" + handlers.ToString(CultureInfo.InvariantCulture);

    // ---- component events ----

    // Component simple name → the properties a parent can set on it; built on first use.
    private Dictionary<string, HashSet<string>>? propsByComponent;

    /// <summary>
    /// The property <c>@bind-name</c> sets on <paramref name="el"/>'s component, compared without case as HTML attribute
    /// names are (<c>@bind-open</c> sets <c>Open</c>): the name as written when the component has a property of that
    /// name, isn't known, or has two that match; else the one that matches.
    /// </summary>
    private string BindProp(TElement el, TAttribute a)
    {
        var written = a.Name.Substring(6);
        if (propsByComponent is null)
        {
            propsByComponent = new Dictionary<string, HashSet<string>>(System.StringComparer.Ordinal);
            foreach (var entry in componentProps)
            {
                var dot = entry.LastIndexOf('.');
                if (dot <= 0)
                {
                    continue;
                }

                var component = entry.Substring(0, dot);
                if (!propsByComponent.TryGetValue(component, out var set))
                {
                    propsByComponent[component] = set = new HashSet<string>(System.StringComparer.Ordinal);
                }

                set.Add(entry.Substring(dot + 1));
            }
        }

        var tagDot = el.Tag.LastIndexOf('.');
        if (!propsByComponent.TryGetValue(tagDot < 0 ? el.Tag : el.Tag.Substring(tagDot + 1), out var props) || props.Contains(written))
        {
            return written;
        }

        string? match = null;
        foreach (var p in props)
        {
            if (string.Equals(p, written, System.StringComparison.OrdinalIgnoreCase))
            {
                if (match is not null)
                {
                    return written;
                }

                match = p;
            }
        }

        return match ?? written;
    }

    // Component simple name → the events it declares (names without "On"); built on first use.
    private Dictionary<string, List<string>>? eventsByComponent;

    /// <summary>Ends the name of an event in <c>componentEvents</c> whose property a parent can set but not read.</summary>
    internal const string WriteOnlyEvent = "!";

    /// <summary>
    /// The code to run that <paramref name="a"/> gives an <c>On…</c> delegate property, as in <c>OnSelect="@Go(item)"</c>;
    /// null for a handler, for another property, and for one of an inferred tag (one with <paramref name="generic"/>) that
    /// can't be set late.
    /// </summary>
    private HandlerCode? CallbackCode(string tag, TAttribute a, GenericComponent? generic)
    {
        if (a.IsDirective || !a.Name.StartsWith("On", System.StringComparison.Ordinal) || !a.HasValue || a.Segments.Count != 1 || !a.Segments[0].IsCode
            || (generic is not null && (generic.InitOnly.Contains(a.Name) || generic.Required.Contains(a.Name))))
        {
            return null;
        }

        // A project's events are listed by name; the other callbacks by property, marked. A full name says which component
        // it is; a shorter one (Parts.Bar) is looked up by the class name alone.
        var name = aliases.TryGetValue(tag, out var target) ? target : tag;
        var component = name.Substring(name.LastIndexOf('.') + 1);
        return Marked(TemplateCompiler.PlainCallbackMark, name) ? null
            : Marked(TemplateCompiler.CallbackMark, name)
                || (!Marked(TemplateCompiler.PlainCallbackMark, component)
                    && (Marked(TemplateCompiler.CallbackMark, component) || componentEvents.Contains(component + "." + a.Name.Substring(2))))
            ? CodeToRun(a.Segments[0].Text)
            : null;

        bool Marked(string mark, string of) => componentEvents.Contains(mark + of + "." + a.Name);
    }

    // Filled with eventsByComponent.
    private readonly HashSet<string> writeOnlyEvents = new(System.StringComparer.Ordinal);

    // Code to run needs the property's type, which only an expression that reads the property gives.
    private bool IsWriteOnlyEvent(string tag, string evt)
    {
        EventsByComponent();
        return writeOnlyEvents.Contains(tag.Substring(tag.LastIndexOf('.') + 1) + "." + evt);
    }

    private Dictionary<string, List<string>> EventsByComponent()
    {
        if (eventsByComponent is null)
        {
            eventsByComponent = new Dictionary<string, List<string>>(System.StringComparer.Ordinal);
            foreach (var entry in componentEvents)
            {
                var dot = entry.IndexOf('.');
                if (dot <= 0 || entry[0] == TemplateCompiler.CallbackMark[0] || entry[0] == TemplateCompiler.PlainCallbackMark[0])
                {
                    continue;
                }

                var component = entry.Substring(0, dot);
                if (!eventsByComponent.TryGetValue(component, out var list))
                {
                    eventsByComponent[component] = list = new List<string>();
                }

                if (dot + 1 < entry.Length)
                {
                    var name = entry.Substring(dot + 1);
                    if (name.EndsWith(WriteOnlyEvent, System.StringComparison.Ordinal))
                    {
                        name = name.Substring(0, name.Length - WriteOnlyEvent.Length);
                        writeOnlyEvents.Add(component + "." + name);
                    }

                    list.Add(name);
                }
            }
        }

        return eventsByComponent;
    }

    /// <summary>
    /// The event <paramref name="tag"/> declares under the name <paramref name="evt"/> (compared without case, as
    /// <c>@onchoose</c> is written in lower case), or null.
    /// </summary>
    private string? DeclaredEvent(string tag, string evt)
    {
        var dot = tag.LastIndexOf('.');
        if (EventsByComponent().TryGetValue(dot < 0 ? tag : tag.Substring(dot + 1), out var declared))
        {
            foreach (var d in declared)
            {
                if (string.Equals(d, evt, System.StringComparison.OrdinalIgnoreCase))
                {
                    return d;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// <c>NWUI004</c> for <c>@onfoo</c> on a component of this project that declares no event <c>foo</c>, when
    /// <c>foo</c> isn't a DOM event either: the handler would listen for a DOM event that never fires, which usually
    /// means the component was meant to declare it. Components from other assemblies aren't known, so they're not checked.
    /// A name that isn't a C# identifier (<c>@onsl-change</c>) can't be a component event, so it's taken as a custom DOM
    /// event dispatched on purpose (a web component's, say) and not warned about either.
    /// </summary>
    private void WarnIfUndeclared(TElement el, TAttribute a)
    {
        var evt = EventOf(a);
        var dot = el.Tag.LastIndexOf('.');
        var simple = dot < 0 ? el.Tag : el.Tag.Substring(dot + 1);
        if (!EventsByComponent().ContainsKey(simple) || DomEvents.Contains(evt)
            || !CSharpScanner.IsIdentStart(evt[0]) || CSharpScanner.ScanIdent(evt, 0) != evt.Length)
        {
            return;
        }

        var pascal = char.ToUpperInvariant(evt[0]) + evt.Substring(1);
        warnings.Add(new TemplateException(
            "NWUI004",
            $"<{el.Tag}> declares no event '{evt}', and '{evt}' is not a DOM event, so '{a.Name}' listens for a DOM event that won't fire. " +
            $"Declare it in {simple} with '@event Action {pascal};' (or a public settable 'On{pascal}' Action property), or set a property with On{pascal}=\"@…\".",
            a.Start,
            a.Name.Length));
    }

    /// <summary>
    /// <c>&lt;Name&lt;Type&gt;&gt;</c> for a generic component: its type parameters come from attributes with their names
    /// (<c>&lt;DataTable TItem="Person"&gt;</c>), which are added to <paramref name="used"/>. Empty for other components,
    /// and null for a generic one whose tag gives none of them, so that they are inferred.
    /// </summary>
    private string? TypeArgumentsOf(TElement el, List<TAttribute> used, out GenericComponent? generic)
    {
        var dot = el.Tag.LastIndexOf('.');
        generic = null;
        if (genericComponents is null || !genericComponents.TryGetValue(dot < 0 ? el.Tag : el.Tag.Substring(dot + 1), out generic))
        {
            return string.Empty;
        }

        var names = generic.TypeParams;
        if ((generic.SharesName || aliases.ContainsKey(el.Tag)) && !HasAnyTypeArgument(el, names))
        {
            generic = null;
            return string.Empty;
        }

        var result = new StringBuilder("<");
        for (var i = 0; i < names.Length; i++)
        {
            TAttribute? found = null;
            foreach (var a in el.Attributes)
            {
                if (a.Name == names[i])
                {
                    found = a;
                }
            }

            if (found is null)
            {
                if (used.Count == 0 && i == 0 && !HasAnyTypeArgument(el, names))
                {
                    return null;
                }

                throw Structure($"<{el.Tag}> is generic; give all of its type arguments ({TypeArgumentHint(generic)}), or none to infer them.", el.Start, el.Tag.Length + 1);
            }

            if (!found.HasValue || found.Segments.Count != 1 || found.Segments[0].IsCode || found.Segments[0].Text.Trim().Length == 0)
            {
                throw Parse($"'{names[i]}' must name a type, e.g. {names[i]}=\"Person\".", found.Start, found.Name.Length);
            }

            used.Add(found);
            result.Append(i == 0 ? string.Empty : ", ").Append(found.Segments[0].Text.Trim());
        }

        return result.Append('>').ToString();
    }

    private static bool HasAnyTypeArgument(TElement el, string[] names)
    {
        foreach (var a in el.Attributes)
        {
            if (System.Array.IndexOf(names, a.Name) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A component's child content: <c>&lt;template slot="Name"&gt;…&lt;/template&gt;</c> children fill the
    /// <c>Name</c> slot; everything else goes to <c>ChildContent</c>. With <c>context="row"</c> the slot is a
    /// <c>Slot&lt;T&gt;</c> and its body can use <c>row</c>.
    /// </summary>
    private static List<(string Name, int Start, Directive? Context, List<TNode> Body)> SlotsOf(TElement el)
    {
        var slots = new List<(string Name, int Start, Directive? Context, List<TNode> Body)>();
        var loose = new List<TNode>();
        foreach (var child in Trim(el.Children))
        {
            if (child is not TElement { Tag: "template" } t)
            {
                loose.Add(child);
                continue;
            }

            TAttribute? slot = null;
            Directive? context = null;
            foreach (var a in t.Attributes)
            {
                if (a.Name == "context")
                {
                    var ctx = a.HasValue && a.Segments.Count == 1 && !a.Segments[0].IsCode ? a.Segments[0].Text.Trim() : string.Empty;
                    if (ctx.Length == 0 || !CSharpScanner.IsIdentStart(ctx[0]) || CSharpScanner.ScanIdent(ctx, 0) != ctx.Length)
                    {
                        throw Parse("'context' must name the slot's argument, e.g. context=\"row\".", a.Start, a.Name.Length);
                    }

                    context = new Directive(ctx, a.Segments[0].Start);
                    continue;
                }

                if (a.Name != "slot")
                {
                    throw Unsupported($"'{a.Name}' is not supported on a slot <template>; only 'slot' and 'context' are.", a.Start, a.Name.Length);
                }

                slot = a;
            }

            if (slot is null || !slot.HasValue || slot.Segments.Count != 1 || slot.Segments[0].IsCode)
            {
                throw Structure("A <template> inside a component needs slot=\"Name\".", t.Start, t.Tag.Length + 1);
            }

            var name = slot.Segments[0].Text.Trim();
            if (name.Length == 0 || !CSharpScanner.IsIdentStart(name[0]) || CSharpScanner.ScanIdent(name, 0) != name.Length)
            {
                throw Parse($"'{name}' is not a valid slot name; use a property name like slot=\"Header\".", slot.Segments[0].Start, System.Math.Max(1, slot.Segments[0].Text.Length));
            }

            Add(name, slot.Segments[0].Start, context, Trim(t.Children));
        }

        if (loose.Count > 0)
        {
            Add("ChildContent", loose[0].Start, null, loose);
        }

        return slots;

        void Add(string name, int start, Directive? context, List<TNode> body)
        {
            foreach (var s in slots)
            {
                if (s.Name == name)
                {
                    var hint = name == "ChildContent" ? " (loose child content fills 'ChildContent')" : string.Empty;
                    throw Structure($"Slot '{name}' is given more than once{hint}.", start, 1);
                }
            }

            slots.Add((name, start, context, body));
        }
    }

    private bool IsTextSlot(string tag, string slot)
    {
        if (textSlots.Count == 0)
        {
            return false;
        }

        var dot = tag.LastIndexOf('.');
        return textSlots.Contains((dot < 0 ? tag : tag.Substring(dot + 1)) + "." + slot);
    }

    // The project's components are looked up by the class name alone, unless the tag means another one: a library's by its
    // full name, or what an @using alias of this file names.
    private bool IsReactiveProp(string tag, string prop)
    {
        var name = tag.Substring(tag.LastIndexOf('.') + 1);
        return reactiveProps.Contains(name + "." + prop)
            && !IsPlainLibraryProp(tag, prop)
            && (!aliases.TryGetValue(tag, out var target) || target.Substring(target.LastIndexOf('.') + 1) == name);
    }

    private bool IsPlainLibraryProp(string tag, string prop) =>
        reactiveProps.Contains(TemplateCompiler.PlainPropMark + (aliases.TryGetValue(tag, out var target) ? target : tag) + "." + prop);

    // The same for a library's component, or a property the project's own inherits. An @using alias of this file may name it.
    private bool IsLibraryReactiveProp(string tag, string prop)
    {
        if (IsPlainLibraryProp(tag, prop))
        {
            return false;
        }

        // A full name says which component it is; a shorter one (Parts.Bar) is looked up by the class name alone.
        var name = aliases.TryGetValue(tag, out var target) ? target : tag;
        var shortName = name.Substring(name.LastIndexOf('.') + 1);
        return (target is null && reactiveProps.Contains(TemplateCompiler.GlobalAliasMark + tag + "." + prop))
            || reactiveProps.Contains(TemplateCompiler.LibraryPropMark + name + "." + prop)
            || reactiveProps.Contains(TemplateCompiler.LibraryPropMark + shortName + "." + prop)
            // An alias of one of the project's own.
            || (target is not null && reactiveProps.Contains(shortName + "." + prop));
    }

    /// <summary>
    /// Whether a library's or an inherited <c>Prop&lt;T&gt;</c> takes the expression itself: a literal (<c>Disabled="@true"</c>) never
    /// changes, so it needs no getter, and <c>Value="@(new(() =&gt; …))"</c> already makes the <c>Prop</c>.
    /// </summary>
    private static bool IsPropAsWritten(TAttribute a)
    {
        if (!a.HasValue || a.Segments.Count != 1 || !a.Segments[0].IsCode)
        {
            return false;
        }

        var value = SyntaxFactory.ParseExpression(a.Segments[0].Text);
        while (value is ParenthesizedExpressionSyntax p)
        {
            value = p.Expression;
        }

        return value is ImplicitObjectCreationExpressionSyntax
            || (value is LiteralExpressionSyntax && value.Kind() is not (SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression));
    }

    /// <summary>
    /// For a <c>Prop&lt;T&gt;</c> prop, <c>Prop="@expr"</c> becomes <c>new(() => expr)</c> so the child re-reads it
    /// (and tracks what it reads). Literals and bare props still convert implicitly from the value.
    /// </summary>
    private void EmitReactivePropValue(TAttribute a)
    {
        var hasCode = false;
        foreach (var seg in a.Segments)
        {
            hasCode |= seg.IsCode;
        }

        if (!a.HasValue || !hasCode)
        {
            EmitPropValue(a, typed: true);
            return;
        }

        // "@null" or "@default" is a fixed value, not something to re-read. As a getter, "() => null" fits both
        // Prop(Func<T>) and Prop(Func<IReadOnlySignal<T>>) (CS0121), and a plain "null" fits both of Prop's implicit
        // conversions. The named argument picks Prop(T value), so C# still checks the value against T: "@null" for a
        // Prop<int> is a C# error at the attribute.
        if (a.Segments.Count == 1 && a.Segments[0].IsCode && IsNullOrDefault(a.Segments[0].Text))
        {
            sb.Append("new(value: ");
            EmitPropValue(a);
            sb.Append(')');
            return;
        }

        sb.Append("new(() => ");
        EmitPropValue(a);
        sb.Append(')');
    }

    /// <summary><c>null</c> or <c>default</c>, with any spaces and outer parentheses around it.</summary>
    private static bool IsNullOrDefault(string code)
    {
        var s = code.Trim();
        while (s.Length >= 2 && s[0] == '(' && s[s.Length - 1] == ')')
        {
            s = s.Substring(1, s.Length - 2).Trim();
        }

        return s is "null" or "default";
    }

    /// <summary>A bool attribute: bare (true), <c>"true"</c>/<c>"false"</c>, or one C# expression.</summary>
    private void EmitBoolValue(TAttribute a, string tag)
    {
        if (!a.HasValue || (a.Segments.Count == 1 && a.Segments[0].IsCode))
        {
            EmitPropValue(a);
            return;
        }

        var text = new StringBuilder();
        foreach (var seg in a.Segments)
        {
            if (seg.IsCode)
            {
                text = null;
                break;
            }

            text.Append(seg.Text);
        }

        if (text?.ToString() is "true" or "false")
        {
            sb.Append(text.ToString());
            return;
        }

        throw Structure($"<{tag}> '{a.Name}' must be true, false or a C# expression.", a.Start, a.Name.Length);
    }

    /// <summary>
    /// Literal props are strings, or with <paramref name="typed"/> (a component property) the property's type when it
    /// has a literal form (<c>MaxFiles="2"</c>, <c>Placement="Bottom"</c>; see <see cref="LiteralType"/>);
    /// <c>Prop="@expr"</c> passes the expression as-is; a bare <c>Prop</c> is <c>true</c>.
    /// </summary>
    private void EmitPropValue(TAttribute a, bool typed = false)
    {
        if (!a.HasValue)
        {
            sb.Append("true");
            return;
        }

        if (a.Segments.Count == 1 && a.Segments[0].IsCode)
        {
            User(a.Segments[0]);
            return;
        }

        var allLiteral = true;
        foreach (var seg in a.Segments)
        {
            allLiteral &= !seg.IsCode;
        }

        if (allLiteral)
        {
            var text = new StringBuilder();
            foreach (var seg in a.Segments)
            {
                text.Append(Decode(seg.Text, seg.Start));
            }

            var value = text.ToString();
            if (typed && binding is { ModelBinding: true, Probe: true } && LiteralType.MayConvert(value))
            {
                // First pass: TemplateCompiler reads the type of the property this is assigned to.
                sb.Append(LiteralProbeMethod).Append('(').Append(Literal(value)).Append(", ")
                    .Append(a.Start.ToString(CultureInfo.InvariantCulture)).Append(')');
                return;
            }

            if (typed && binding.LiteralAt(a.Start) is { } type)
            {
                sb.Append(type.Emit(value, a.Name, a.Start, a.Name.Length));
                return;
            }

            sb.Append(Literal(value));
            return;
        }

        sb.Append('(');
        EmitInterpolated(a.Segments);
        sb.Append(" ?? \"\")");
    }

    /// <summary>
    /// <c>&lt;ErrorBoundary&gt;content&lt;template slot="Fallback" context="error"&gt;…&lt;/template&gt;&lt;/ErrorBoundary&gt;</c>
    /// becomes <c>Html.ErrorBoundary(() =&gt; content, (BoundaryError error) =&gt; fallback)</c>.
    /// </summary>
    private void EmitErrorBoundary(TElement el)
    {
        if (el.Attributes.Count > 0)
        {
            var a = el.Attributes[0];
            throw Unsupported($"'{a.Name}' is not supported on <ErrorBoundary>.", a.Start, a.Name.Length);
        }

        TElement? fallback = null;
        var context = "error";
        var content = new List<TNode>();
        foreach (var child in Trim(el.Children))
        {
            if (child is not TElement { Tag: "template" } t)
            {
                content.Add(child);
                continue;
            }

            TAttribute? slot = null;
            foreach (var a in t.Attributes)
            {
                if (a.Name == "slot")
                {
                    slot = a;
                }
                else if (a.Name == "context" && a.HasValue && a.Segments.Count == 1 && !a.Segments[0].IsCode)
                {
                    context = a.Segments[0].Text.Trim();
                    if (context.Length == 0 || !CSharpScanner.IsIdentStart(context[0]) || CSharpScanner.ScanIdent(context, 0) != context.Length)
                    {
                        throw Parse($"'{context}' is not a valid name; use e.g. context=\"error\".", a.Segments[0].Start, System.Math.Max(1, a.Segments[0].Text.Length));
                    }
                }
                else
                {
                    throw Unsupported($"'{a.Name}' is not supported here; use <template slot=\"Fallback\" context=\"error\">.", a.Start, a.Name.Length);
                }
            }

            if (slot is null || !slot.HasValue || slot.Segments.Count != 1 || slot.Segments[0].IsCode || slot.Segments[0].Text.Trim() != "Fallback")
            {
                throw Structure("<ErrorBoundary> only takes a <template slot=\"Fallback\">.", t.Start, t.Tag.Length + 1);
            }

            if (fallback is not null)
            {
                throw Structure("Slot 'Fallback' is given more than once.", t.Start, t.Tag.Length + 1);
            }

            fallback = t;
        }

        if (fallback is null)
        {
            throw Structure("<ErrorBoundary> needs a <template slot=\"Fallback\" context=\"error\"> to show when something fails.", el.Start, el.Tag.Length + 1);
        }

        var body = SingleRoot(content, "<ErrorBoundary> content", el.Start)
            ?? throw Structure("<ErrorBoundary> must contain exactly one root node besides the Fallback template.", el.Start, el.Tag.Length + 1);
        var fallbackBody = SingleRoot(fallback.Children, "The Fallback template", fallback.Start)
            ?? throw Structure("The Fallback template must contain exactly one root node.", fallback.Start, fallback.Tag.Length + 1);

        sb.Append(H).Append("ErrorBoundary(() => ");
        EmitNode(body, nodePosition: true);
        sb.Append(", (global::NetWasm.UI.BoundaryError ").Append(context).Append(") => ");
        EmitNode(fallbackBody, nodePosition: true);
        sb.Append(')');
    }

    /// <summary>
    /// <c>&lt;Suspense&gt;content&lt;template slot="Fallback"&gt;…&lt;/template&gt;&lt;/Suspense&gt;</c>
    /// becomes <c>Html.Suspense(() =&gt; content, () =&gt; fallback)</c>.
    /// </summary>
    private void EmitSuspense(TElement el)
    {
        if (el.Attributes.Count > 0)
        {
            var a = el.Attributes[0];
            throw Unsupported($"'{a.Name}' is not supported on <Suspense>.", a.Start, a.Name.Length);
        }

        TElement? fallback = null;
        var content = new List<TNode>();
        foreach (var child in Trim(el.Children))
        {
            if (child is not TElement { Tag: "template" } t)
            {
                content.Add(child);
                continue;
            }

            var slot = t.Attributes.Count == 1 ? t.Attributes[0] : null;
            if (slot is null || slot.Name != "slot" || !slot.HasValue || slot.Segments.Count != 1 || slot.Segments[0].IsCode || slot.Segments[0].Text.Trim() != "Fallback")
            {
                throw Structure("<Suspense> only takes a <template slot=\"Fallback\">.", t.Start, t.Tag.Length + 1);
            }

            if (fallback is not null)
            {
                throw Structure("Slot 'Fallback' is given more than once.", t.Start, t.Tag.Length + 1);
            }

            fallback = t;
        }

        if (fallback is null)
        {
            throw Structure("<Suspense> needs a <template slot=\"Fallback\"> to show while loading.", el.Start, el.Tag.Length + 1);
        }

        var body = SingleRoot(content, "<Suspense> content", el.Start)
            ?? throw Structure("<Suspense> must contain exactly one root node besides the Fallback template.", el.Start, el.Tag.Length + 1);
        var fallbackBody = SingleRoot(fallback.Children, "The Fallback template", fallback.Start)
            ?? throw Structure("The Fallback template must contain exactly one root node.", fallback.Start, fallback.Tag.Length + 1);

        sb.Append(H).Append("Suspense(() => ");
        EmitNode(body, nodePosition: true);
        sb.Append(", () => ");
        EmitNode(fallbackBody, nodePosition: true);
        sb.Append(')');
    }

    /// <summary>
    /// <c>&lt;Lazy piece="name"&gt;…&lt;template slot="Fallback"&gt;…&lt;/template&gt;&lt;/Lazy&gt;</c>: content whose code
    /// a build with code splitting moves into a piece. The call must name the piece with a constant and take the body as a
    /// lambda written at the call. The body is made in <c>Lazy.TemplateScope</c> and captures its parameter, so C#
    /// never caches its delegate in an outer scope's closure (a shape the build cannot cut).
    /// </summary>
    private void EmitLazy(TElement el)
    {
        TAttribute? piece = null;
        foreach (var a in el.Attributes)
        {
            if (a.Name != "piece")
            {
                throw Unsupported($"'{a.Name}' is not supported on <Lazy>; it takes only piece.", a.Start, a.Name.Length);
            }

            piece = a;
        }

        // <Lazy> without piece never gets here: it is a component of that name.
        if (!piece!.HasValue || piece.Segments.Count != 1 || piece.Segments[0].IsCode || !IsPieceName(piece.Segments[0].Text))
        {
            throw Structure("<Lazy piece=\"…\"> must be a constant of 1 to 64 lowercase letters, digits and hyphens, starting with a letter or digit.", piece.Start, piece.Name.Length);
        }

        TElement? fallback = null;
        var content = new List<TNode>();
        foreach (var child in Trim(el.Children))
        {
            if (child is not TElement { Tag: "template" } t)
            {
                content.Add(child);
                continue;
            }

            var slot = t.Attributes.Count == 1 ? t.Attributes[0] : null;
            if (slot is null || slot.Name != "slot" || !slot.HasValue || slot.Segments.Count != 1 || slot.Segments[0].IsCode || slot.Segments[0].Text.Trim() != "Fallback")
            {
                throw Structure("<Lazy> only takes a <template slot=\"Fallback\">.", t.Start, t.Tag.Length + 1);
            }

            if (fallback is not null)
            {
                throw Structure("Slot 'Fallback' is given more than once.", t.Start, t.Tag.Length + 1);
            }

            fallback = t;
        }

        var body = SingleRoot(content, "<Lazy> content", el.Start)
            ?? throw Structure("<Lazy> must contain exactly one root node besides the Fallback template.", el.Start, el.Tag.Length + 1);
        TNode? fallbackBody = null;
        if (fallback is not null)
        {
            fallbackBody = SingleRoot(fallback.Children, "The Fallback template", fallback.Start)
                ?? throw Structure("The Fallback template must contain exactly one root node.", fallback.Start, fallback.Tag.Length + 1);
        }

        var scope = "__lazy" + lazyCount++;
        sb.Append("global::NetWasm.UI.Lazy.TemplateScope(").Append(scope).Append(" => ").Append(H).Append("Lazy(\"").Append(piece.Segments[0].Text)
            .Append("\", () => { _ = ").Append(scope).Append("; return ");
        EmitNode(body, nodePosition: true);
        sb.Append("; })");
        if (fallbackBody is not null)
        {
            sb.Append(".Fallback(() => ");
            EmitNode(fallbackBody, nodePosition: true);
            sb.Append(')');
        }

        sb.Append(')');
    }

    /// <summary>
    /// <c>&lt;KeepAlive key="@tab" context="name" max="5"&gt;…&lt;/KeepAlive&gt;</c> becomes
    /// <c>Html.KeepAlive(() =&gt; tab, name =&gt; content, 5)</c>; <c>context</c> and <c>max</c> are optional.
    /// </summary>
    private void EmitKeepAlive(TElement el)
    {
        Segment? key = null;
        Segment? max = null;
        Directive? context = null;
        foreach (var a in el.Attributes)
        {
            if (a.Name is not ("key" or "max" or "context"))
            {
                throw Unsupported($"'{a.Name}' is not supported on <KeepAlive>; it takes only key, context and max.", a.Start, a.Name.Length);
            }

            var value = a.HasValue && a.Segments.Count == 1 ? a.Segments[0] : null;
            if (a.Name == "key")
            {
                key = value is { IsCode: true } ? value : throw Structure("<KeepAlive> needs key=\"@expression\": the value that chooses the content.", a.Start, a.Name.Length);
            }
            else if (a.Name == "max")
            {
                max = value is not null && (value.IsCode || int.TryParse(value.Text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    ? value
                    : throw Structure("'max' on <KeepAlive> must be a whole number or an @expression.", a.Start, a.Name.Length);
            }
            else
            {
                var name = value is { IsCode: false } ? value.Text.Trim() : string.Empty;
                if (name.Length == 0 || !CSharpScanner.IsIdentStart(name[0]) || CSharpScanner.ScanIdent(name, 0) != name.Length)
                {
                    throw Parse("'context' must name the key for the content, e.g. context=\"tab\".", a.Start, a.Name.Length);
                }

                context = new Directive(name, value!.Start);
            }
        }

        var body = SingleRoot(el.Children, "<KeepAlive> content", el.Start)
            ?? throw Structure("<KeepAlive> must contain exactly one root node.", el.Start, el.Tag.Length + 1);

        sb.Append(H).Append("KeepAlive(() => ");
        User(key!);
        sb.Append(", ");
        if (context is null)
        {
            sb.Append("__key");
        }
        else
        {
            User(context);
        }

        sb.Append(" => ");
        EmitNode(body, nodePosition: true);
        if (max is not null)
        {
            sb.Append(", ");
            if (max.IsCode)
            {
                User(max);
            }
            else
            {
                sb.Append(max.Text);
            }
        }

        sb.Append(')');
    }

    // Whether the plain name Lazy means a component in this template. Found at the first <Lazy piece="…"> tag, once.
    private System.Lazy<bool> lazyIsComponent = null!;

    /// <summary>
    /// Whether a <c>&lt;Lazy&gt;</c> tag is the built-in one: it has a <c>piece</c> attribute, and the plain name
    /// <c>Lazy</c>, which a component tag is written with, isn't a component here (see <see cref="LazyName"/>).
    /// </summary>
    private bool IsBuiltInLazy(TElement el) => el.Attributes.Exists(static a => a.Name == "piece") && !lazyIsComponent.Value;

    // The rule code splitting has for a piece's name, which names its file.
    private static bool IsPieceName(string name)
    {
        if (name.Length is 0 or > 64 || name[0] == '-')
        {
            return false;
        }

        foreach (var c in name)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private void EmitLink(TElement el, TAttribute? skip)
    {
        TAttribute? href = null;
        TAttribute? active = null;
        TAttribute? reload = null;
        foreach (var a in el.Attributes)
        {
            if (a.Name == "href")
            {
                href = a;
            }
            else if (a.Name == "reload")
            {
                reload = a;
            }
            else if (a.Name == "activeClass" && el.Tag == "NavLink")
            {
                active = a;
            }
        }

        if (href is null || !href.HasValue)
        {
            throw Structure($"<{el.Tag}> needs an 'href'.", el.Start, el.Tag.Length + 1);
        }

        var refName = RefOf(el, "global::NetWasm.UI.Element");
        if (refName is not null)
        {
            sb.Append('(').Append(refName).Append(" = ");
        }

        sb.Append(H).Append(el.Tag).Append('(');
        EmitPropValue(href);
        if (el.Tag == "NavLink")
        {
            sb.Append(", ");
            if (active is null)
            {
                sb.Append("\"active\"");
            }
            else
            {
                EmitPropValue(active);
            }
        }

        if (reload is not null)
        {
            // <Link reload> or reload="@expr": rebuild the page when the link points at it (Router.Reload).
            sb.Append(", ");
            EmitBoolValue(reload, el.Tag);
        }

        CheckElementAttributes(el, skip, notRendered: active);
        var rest = new TElement(el.Tag);
        foreach (var a in elementAttributes)
        {
            // The <a> is built in code, not cloned from a template, so the attribute is set like a literal one.
            var attribute = new TAttribute(a.Name, el.Start) { HasValue = a.Value is not null };
            if (a.Value is not null)
            {
                attribute.Segments.Add(new Segment(false, a.Value, el.Start));
            }

            rest.Attributes.Add(attribute);
        }

        foreach (var a in el.Attributes)
        {
            if (a != href && a != active && a != reload && a != skip)
            {
                rest.Attributes.Add(a);
            }
        }

        EmitAttributes(rest, null);
        EmitChildren(el.Children);
        sb.Append(')');
        if (refName is not null)
        {
            sb.Append(')');
        }
    }

    private void EmitIf(TIf node)
    {
        var bodies = new List<TNode>();
        var hasElse = false;
        foreach (var b in node.Branches)
        {
            // An empty block ('@if (busy) { } else { … }') renders nothing: an empty text node stands in for it.
            bodies.Add(SingleRoot(b.Body, b.Condition is null ? "An 'else' block" : "An '@if' block", b.Start)
                ?? new TText(string.Empty) { Start = b.Start });
            hasElse |= b.Condition is null;
        }

        if (MatchedVariables(node) is { } matched)
        {
            EmitMatch(node, bodies, matched);
            return;
        }

        if (node.Branches.Count == 1 || (node.Branches.Count == 2 && hasElse))
        {
            sb.Append(H).Append("When(() => ");
            User(node.Branches[0].Condition!);
            sb.Append(", () => ");
            EmitNode(bodies[0], nodePosition: true);
            if (hasElse)
            {
                sb.Append(", () => ");
                EmitNode(bodies[1], nodePosition: true);
            }

            sb.Append(node.AnimateExit ? ").AnimateExit()" : ")");
            return;
        }

        // else-if chain: one selector (each condition evaluated once per change), one Show per branch.
        sb.Append(R).Append(node.AnimateExit ? "AnimatedChain(() => " : "Chain(() => ");
        for (var i = 0; i < node.Branches.Count; i++)
        {
            var c = node.Branches[i].Condition;
            if (c is null)
            {
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                break;
            }

            sb.Append('(');
            User(c);
            sb.Append(") ? ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" : ");
            if (i == node.Branches.Count - 1)
            {
                sb.Append("-1");
            }
        }

        for (var i = 0; i < bodies.Count; i++)
        {
            sb.Append(", () => ");
            EmitNode(bodies[i], nodePosition: true);
        }

        sb.Append(')');
    }

    /// <summary>
    /// The variables that conditions declare (<c>Selected is { } item</c>, <c>TryGetValue(key, out var found)</c>) and
    /// blocks use: for each block, those it uses, by the index of the condition. Null when no block uses one, as nearly always.
    /// </summary>
    private static List<Dictionary<int, List<Directive>>>? MatchedVariables(TIf node)
    {
        List<List<Directive>>? declared = null;
        for (var i = 0; i < node.Branches.Count; i++)
        {
            if (node.Branches[i].Condition is { } condition && VariablesOf(condition) is { Count: > 0 } found)
            {
                declared ??= node.Branches.ConvertAll(static _ => new List<Directive>());
                declared[i] = found;
            }
        }

        if (declared is null)
        {
            return null;
        }

        // C# has the variables of a condition in scope in its block and in every 'else' after it.
        var any = false;
        var all = new List<Dictionary<int, List<Directive>>>();
        for (var i = 0; i < node.Branches.Count; i++)
        {
            var used = new Dictionary<int, List<Directive>>();
            var again = new List<string>();
            for (var j = i; j >= 0; j--)
            {
                if (declared[j].FindAll(v => IsUsed(node.Branches[i].Body, again, v.Code.TrimStart('@'))) is { Count: > 0 } names)
                {
                    used[j] = names;
                    any = true;

                    // The condition is written again for the block, with the variables it uses itself.
                    again.Add(node.Branches[j].Condition!.Code);
                }
            }

            all.Add(used);
        }

        return any ? all : null;
    }

    private static bool IsUsed(List<TNode> body, List<string> conditions, string name) =>
        NameUses.In(body, name) || conditions.Exists(c => NameUses.In(c, name));

    // Not those of a lambda or of an arm of a switch expression: they end with it.
    internal static List<Directive> VariablesOf(Directive condition)
    {
        var result = new List<Directive>();
        if (condition.Code.IndexOf("is", System.StringComparison.Ordinal) < 0 && condition.Code.IndexOf("out", System.StringComparison.Ordinal) < 0)
        {
            return result;   // most conditions, without a parse
        }

        foreach (var variable in SyntaxFactory.ParseExpression(condition.Code)
            .DescendantNodesAndSelf(static n => n is not (AnonymousFunctionExpressionSyntax or SwitchExpressionArmSyntax))
            .OfType<SingleVariableDesignationSyntax>())
        {
            result.Add(new Directive(variable.Identifier.Text, condition.Start + variable.Identifier.SpanStart));
        }

        return result;
    }

    // One selector returns which block to show and the values of the variables it uses, and the block is built again when
    // either changes. The block is a lambda of its own, so the conditions are matched again there to have the variables.
    private void EmitMatch(TIf node, List<TNode> bodies, List<Dictionary<int, List<Directive>>> matched)
    {
        sb.Append(R).Append(node.AnimateExit ? "AnimatedMatch(() => " : "Match(() => ");
        for (var i = 0; i < node.Branches.Count; i++)
        {
            if (node.Branches[i].Condition is { } condition)
            {
                sb.Append('(');
                User(condition);
                sb.Append(") ? ");
            }

            sb.Append("new object?[] { ").Append(i.ToString(CultureInfo.InvariantCulture));
            foreach (var variable in matched[i].OrderBy(static m => m.Key).SelectMany(static m => m.Value))
            {
                sb.Append(", ");
                User(variable);
            }

            sb.Append(" }");
            if (node.Branches[i].Condition is not null)
            {
                sb.Append(i == node.Branches.Count - 1 ? " : null" : " : ");
            }
        }

        for (var i = 0; i < bodies.Count; i++)
        {
            sb.Append(", () => ");
            var again = matched[i].Keys.OrderBy(static k => k).ToList();
            foreach (var j in again)
            {
                sb.Append(j == again[0] ? string.Empty : " && ").Append(j == i ? "(" : "!(");
                User(node.Branches[j].Condition!);
                sb.Append(')');
            }

            sb.Append(again.Count > 0 ? " ? " : string.Empty);
            EmitNode(bodies[i], nodePosition: true);
            sb.Append(again.Count > 0 ? " : throw new global::System.InvalidOperationException(\"The condition of '@if' changed while its block was being built.\")" : string.Empty);
        }

        sb.Append(')');
    }

    /// <summary>
    /// <c>@switch</c> becomes the same selector chain as <c>@if … else if</c>: a C# <c>switch</c> statement returns the
    /// index of the case to show (-1 for none), evaluated once per change in one memoized selector, and each case is
    /// a branch built while it is selected. A statement rather than a switch expression, so that the case labels are
    /// C#'s own (patterns, <c>when</c> clauses, several labels per body) and an exhaustive switch needs no special
    /// handling of <c>default</c>.
    /// </summary>
    private void EmitSwitch(TSwitch node)
    {
        var bodies = new List<TNode>();
        foreach (var c in node.Cases)
        {
            // An empty case ('case 1: break;', or a label right before the '}') renders nothing, as an empty '@if' block
            // does: an empty text node stands in for it. Labels in a row still share the next body (the parser stacks them).
            bodies.Add(SingleRoot(c.Body, "A 'case' of '@switch'", c.Start) ?? new TText(string.Empty) { Start = c.Start });
        }

        sb.Append(R).Append(node.AnimateExit ? "AnimatedChain(() => { switch (" : "Chain(() => { switch (");
        User(node.Value);
        sb.Append(") {");
        var hasDefault = false;
        for (var i = 0; i < node.Cases.Count; i++)
        {
            var c = node.Cases[i];
            foreach (var label in c.Labels)
            {
                // A pattern that ends in a line comment ('case 1 // one' with the ':' on the next line) would comment
                // out the ':', so the colon goes on a line of its own then.
                User(label, "case ", label.Code.Contains("//") ? "\n:" : ":", sb);
            }

            if (c.IsDefault)
            {
                sb.Append(" default:");
                hasDefault = true;
            }

            sb.Append(" return ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(';');
        }

        if (!hasDefault)
        {
            sb.Append(" default: return -1;");
        }

        sb.Append(" } }");
        for (var i = 0; i < bodies.Count; i++)
        {
            sb.Append(", () => ");
            var c = node.Cases[i];
            if (!c.IsDefault && c.Labels.Count == 1 && DeclaresVariables(c.Labels[0]) is { } match)
            {
                // 'case Circle c:': the body is its own lambda, so match again there to bring 'c' into scope. The
                // branch is built when the case is selected, so the value still matches.
                sb.Append('(');
                User(node.Value);
                sb.Append(") is");
                User(match.Pattern);
                if (match.When is not null)
                {
                    sb.Append(" && (");
                    User(match.When);
                    sb.Append(')');
                }

                sb.Append(" ? ");
                EmitNode(bodies[i], nodePosition: true);
                sb.Append(" : throw new global::System.InvalidOperationException(\"The value of '@switch' changed while its case was being built.\")");
            }
            else
            {
                EmitNode(bodies[i], nodePosition: true);
            }
        }

        sb.Append(')');
    }

    /// <summary>
    /// For a <c>case</c> label whose pattern declares variables (<c>Circle c</c>, <c>{ Name: var n }</c>): the pattern
    /// and the <c>when</c> condition as separate pieces of user code; null when it declares none.
    /// </summary>
    private static (Directive Pattern, Directive? When)? DeclaresVariables(Directive label)
    {
        const string Prefix = "switch (x) { case ";
        if (SyntaxFactory.ParseStatement(Prefix + label.Code + "\n: break; }") is not SwitchStatementSyntax { Sections.Count: 1 } statement
            || statement.Sections[0].Labels.Count != 1
            || statement.Sections[0].Labels[0] is not CasePatternSwitchLabelSyntax l
            || !l.Pattern.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any())
        {
            return null;
        }

        Directive Piece(Microsoft.CodeAnalysis.SyntaxNode n) => new(n.ToString(), label.Start + n.SpanStart - Prefix.Length);
        return (Piece(l.Pattern), l.WhenClause is null ? null : Piece(l.WhenClause.Condition));
    }

    private void EmitForeach(TForeach node)
    {
        // Each row would give its field the same written id, so inside a @foreach (rows, @if and component content
        // in them, nested loops) a field keeps the id it generates.
        foreachDepth++;
        try
        {
            EmitForeachBody(node);
        }
        finally
        {
            foreachDepth--;
        }
    }

    private void EmitForeachBody(TForeach node)
    {
        // An empty body ('@foreach (var x in xs) { }') renders nothing per item, as an empty '@if' block does. Before
        // spaces inside braces stopped being content, '{ }' compiled to a space per item; it must keep compiling.
        var body = SingleRoot(node.Body, "An '@foreach' block", node.Start) ?? new TText(string.Empty) { Start = node.Start };

        TAttribute? key = null;
        if (body is TElement el)
        {
            foreach (var a in el.Attributes)
            {
                if (a.Name == "@key")
                {
                    key = a;
                }
            }
        }

        if (body is TElement { IsComponent: false } rows)
        {
            EmitRows(node, rows, key);
            return;
        }

        var param = node.Type is null ? node.Variable : "(" + node.Type + " " + node.Variable + ")";
        sb.Append(R).Append("Each(() => ");
        User(node.Collection);
        if (key is not null)
        {
            sb.Append(", ").Append(param).Append(" => ");
            WithParts(node, value: true, () => User(key.Code ?? throw Parse("'@key' needs a value.", key.Start, 4)));
        }

        sb.Append(", ").Append(param).Append(" => ");
        WithParts(node, value: true, () =>
        {
            if (body is TElement component)
            {
                EmitComponent(component, nodePosition: true, skip: key);
            }
            else
            {
                EmitNode(body, nodePosition: true);
            }
        });

        sb.Append(')');
    }

    // ---- <DynamicComponent> ----

    /// <summary>
    /// <c>&lt;DynamicComponent Component="@factory" class="…" @onclick="…" /&gt;</c> becomes
    /// <c>Html.DynamicComponent(() =&gt; factory, attributes…)</c>. The component's own properties are set in the factory;
    /// the tag takes only HTML attributes and handlers, which go to the component's <c>Attributes</c>.
    /// </summary>
    private void EmitDynamic(TElement el, TAttribute? skip)
    {
        TAttribute? component = null;
        var rest = new TElement(el.Tag) { Origin = el };
        foreach (var a in el.Attributes)
        {
            if (a == skip)
            {
                continue;
            }

            if (a.Name == "Component")
            {
                component = a;
                continue;
            }

            if (a.Name is "@ref" or "@bind" or "@key" || a.Name.StartsWith("@bind-", System.StringComparison.Ordinal))
            {
                throw Unsupported($"'{a.Name}' is not supported on <DynamicComponent>.", a.Start, a.Name.Length);
            }

            if (!a.IsDirective && !IsHtmlAttribute(a.Name))
            {
                throw Unsupported(
                    $"'{a.Name}' is not an attribute of <DynamicComponent>: set the component's properties in its factory, e.g. Component=\"@(() => new Card {{ {a.Name} = … }})\".",
                    a.Start,
                    a.Name.Length);
            }

            rest.Attributes.Add(a);
        }

        if (component is null || !component.HasValue || component.Segments.Count != 1 || !component.Segments[0].IsCode)
        {
            throw Structure(
                "<DynamicComponent> needs Component=\"@factory\": a Func<Component> (a method group or a lambda), or null to show nothing.",
                component?.Start ?? el.Start,
                component?.Name.Length ?? el.Tag.Length + 1);
        }

        if (Trim(el.Children).Count > 0)
        {
            throw Structure("<DynamicComponent> takes no child content; give the component its slots in the factory.", el.Start, el.Tag.Length + 1);
        }

        sb.Append(H).Append("DynamicComponent(() => ");
        User(component.Segments[0]);
        EmitAttributes(rest, null);
        sb.Append(')');
    }


    // ---- helpers ----

    private string? RefOf(TElement el, string type)
    {
        foreach (var a in el.Attributes)
        {
            if (a.Name != "@ref")
            {
                continue;
            }

            var name = a.Code?.Code.Trim() ?? string.Empty;
            if (name.Length == 0 || !CSharpScanner.IsIdentStart(name[0]) || CSharpScanner.ScanIdent(name, 0) != name.Length)
            {
                throw Parse("'@ref' must name a field, e.g. @ref=\"input\".", a.Start, a.Name.Length);
            }

            foreach (var (_, existing) in refs)
            {
                if (existing == name)
                {
                    return name;
                }
            }

            refs.Add((type, name));
            return name;
        }

        return null;
    }

    /// <summary>The single meaningful node of a body, or null if there are zero or several.</summary>
    private static TNode? SingleRoot(List<TNode> nodes, string what, int start)
    {
        var trimmed = Trim(nodes);
        if (trimmed.Count > 1)
        {
            throw Structure(what + " must have exactly one root node; wrap the content in an element.", trimmed[1].Start, 1);
        }

        return trimmed.Count == 1 ? trimmed[0] : null;
    }

    /// <summary>Drops text nodes that are empty after JSX-style whitespace collapsing.</summary>
    private static List<TNode> Trim(List<TNode> nodes)
    {
        var result = new List<TNode>();
        foreach (var n in nodes)
        {
            if (n is TText t)
            {
                var collapsed = Collapse(t.Raw);
                if (collapsed.Length == 0)
                {
                    continue;
                }
            }

            result.Add(n);
        }

        return result;
    }

    /// <summary>
    /// JSX whitespace: text on a single line is kept verbatim; otherwise each line is trimmed (except the
    /// leading whitespace of the first and trailing whitespace of the last), blank lines dropped, and the rest joined by a space.
    /// </summary>
    internal static string Collapse(string raw)
    {
        var parts = raw.Replace("\r", string.Empty).Split('\n');
        if (parts.Length == 1)
        {
            return raw;
        }

        var kept = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            var line = parts[i];
            if (i > 0)
            {
                line = line.TrimStart();
            }

            if (i < parts.Length - 1)
            {
                line = line.TrimEnd();
            }

            if (line.Trim().Length > 0)
            {
                kept.Add(line);
            }
        }

        return string.Join(" ", kept);
    }

    private static string Decode(string raw, int start)
    {
        Entities.Decode(raw, start); // reports unknown entities at their exact position in the template
        return Entities.Decode(Collapse(raw), start);
    }

    internal static string Literal(string value)
    {
        var b = new StringBuilder(value.Length + 2);
        b.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\n': b.Append("\\n"); break;
                case '\r': b.Append("\\r"); break;
                case '\t': b.Append("\\t"); break;
                case '\0': b.Append("\\0"); break;
                default:
                    if (char.IsControl(c) || c == '\u2028' || c == '\u2029')
                    {
                        b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        b.Append(c);
                    }

                    break;
            }
        }

        b.Append('"');
        return b.ToString();
    }

    private void User(Segment seg) => User(new Directive(seg.Text, seg.Start));

    private void User(Directive d) => User(d, string.Empty, string.Empty, sb);

    /// <summary>
    /// Emits user C# on its own lines under <c>#line N</c>, padded so that its columns match the template;
    /// compiler errors then point straight into the .nwui file.
    /// </summary>
    private void User(Directive d, string prefix, string suffix, StringBuilder target)
    {
        var (line, col) = lines.Position(d.Start);
        target.Append('\n');
        target.Append("#line ").Append((line + 1).ToString(CultureInfo.InvariantCulture)).Append(" \"").Append(path).Append("\"\n");
        var pad = col - prefix.Length;
        if (pad > 0)
        {
            target.Append(' ', pad);
        }

        target.Append(prefix).Append(d.Code).Append(suffix).Append('\n');
        lineHidden = false;
        if (ReferenceEquals(target, sb))
        {
            Hidden();
        }
    }

    private void Hidden() => HiddenIn(sb);

    private void HiddenIn(StringBuilder target)
    {
        if (!lineHidden)
        {
            if (target.Length > 0 && target[target.Length - 1] != '\n')
            {
                target.Append('\n');
            }

            target.Append("#line hidden\n");
            lineHidden = true;
        }
    }

    private static TemplateException Parse(string message, int start, int length) => new("NWUI001", message, start, length);

    private static TemplateException Structure(string message, int start, int length) => new("NWUI002", message, start, length);

    private static TemplateException Unsupported(string message, int start, int length) => new("NWUI003", message, start, length);
}

/// <summary>Offset → (line, column), both 0-based.</summary>
internal sealed class LineMap
{
    private readonly List<int> starts = new() { 0 };

    public LineMap(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
    }

    public (int Line, int Column) Position(int offset)
    {
        int lo = 0, hi = starts.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (starts[mid] <= offset)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return (lo, offset - starts[lo]);
    }
}

internal static class Entities
{
    private static readonly Dictionary<string, string> Named = new()
    {
        ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"", ["apos"] = "'", ["nbsp"] = "\u00a0",
        ["times"] = "\u00d7", ["middot"] = "\u00b7", ["copy"] = "\u00a9", ["hellip"] = "\u2026",
        ["mdash"] = "\u2014", ["ndash"] = "\u2013", ["larr"] = "\u2190", ["rarr"] = "\u2192",
        ["uarr"] = "\u2191", ["darr"] = "\u2193", ["minus"] = "\u2212", ["plusmn"] = "\u00b1",
        ["divide"] = "\u00f7", ["le"] = "\u2264", ["ge"] = "\u2265", ["ne"] = "\u2260",
        ["deg"] = "\u00b0", ["euro"] = "\u20ac", ["pound"] = "\u00a3", ["reg"] = "\u00ae",
        ["trade"] = "\u2122", ["sect"] = "\u00a7", ["para"] = "\u00b6", ["bull"] = "\u2022",
        ["laquo"] = "\u00ab", ["raquo"] = "\u00bb", ["lsquo"] = "\u2018", ["rsquo"] = "\u2019",
        ["ldquo"] = "\u201c", ["rdquo"] = "\u201d", ["check"] = "\u2713", ["shy"] = "\u00ad",
        ["zwj"] = "\u200d", ["zwnj"] = "\u200c", ["ensp"] = "\u2002", ["emsp"] = "\u2003", ["thinsp"] = "\u2009",
    };

    /// <summary>
    /// What <c>&amp;#128;</c> to <c>&amp;#159;</c> stand for: old pages write Windows-1252 bytes this way, and the HTML
    /// spec has browsers show those characters. The five bytes without one stay the control character.
    /// </summary>
    private const string Windows1252 =
        "\u20ac\u0081\u201a\u0192\u201e\u2026\u2020\u2021\u02c6\u2030\u0160\u2039\u0152\u008d\u017d\u008f" +
        "\u0090\u2018\u2019\u201c\u201d\u2022\u2013\u2014\u02dc\u2122\u0161\u203a\u0153\u009d\u017e\u0178";

    public static string Decode(string text, int start)
    {
        if (text.IndexOf('&') < 0)
        {
            return text;
        }

        var b = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '&' && ReadNumeric(text, i, out var code) is var end && end > 0)
            {
                Check(code, text, i, end, start);
                b.Append(code is >= 0x80 and <= 0x9F ? Windows1252[code - 0x80].ToString() : char.ConvertFromUtf32(code));
                i = end;
                continue;
            }

            var semi = c == '&' ? text.IndexOf(';', i + 1) : -1;
            if (semi < 0 || semi - i > 10)
            {
                b.Append(c);
                continue;
            }

            var name = text.Substring(i + 1, semi - i - 1);
            if (Named.TryGetValue(name, out var value))
            {
                b.Append(value);
                i = semi;
                continue;
            }
            else if (IsEntityName(name))
            {
                throw new TemplateException(
                    "NWUI001",
                    $"Unknown entity '&{name};'. Use a numeric reference (e.g. '&#8722;') or the character itself.",
                    start + i,
                    semi - i + 1);
            }

            b.Append(c);
        }

        return b.ToString();
    }

    /// <summary>
    /// Reads the numeric reference at <paramref name="at"/>: <c>&amp;#</c>, an optional <c>x</c>, one or more digits and
    /// a <c>;</c>. Returns the index of the <c>;</c>, or -1 for anything else, which is kept as written.
    /// </summary>
    private static int ReadNumeric(string text, int at, out int code)
    {
        code = 0;
        var i = at + 1;
        if (i >= text.Length || text[i] != '#')
        {
            return -1;
        }

        i++;
        var hex = i < text.Length && text[i] is 'x' or 'X';
        if (hex)
        {
            i++;
        }

        var first = i;
        for (; i < text.Length; i++)
        {
            var digit = text[i] switch
            {
                >= '0' and <= '9' and var d => d - '0',
                >= 'a' and <= 'f' and var d when hex => d - 'a' + 10,
                >= 'A' and <= 'F' and var d when hex => d - 'A' + 10,
                _ => -1,
            };
            if (digit < 0)
            {
                break;
            }

            // Once past the last code point it stays there: any number of digits is read, and code can't overflow.
            if (code <= 0x10FFFF)
            {
                code = code * (hex ? 16 : 10) + digit;
            }
        }

        return i > first && i < text.Length && text[i] == ';' ? i : -1;
    }

    /// <summary>
    /// Reports a numeric reference that names no character. Browsers show U+FFFD for these; here it is an error, because
    /// it is a typo, and the page would show a wrong character without any message.
    /// </summary>
    private static void Check(int code, string text, int at, int end, int start)
    {
        // A surrogate is half of a UTF-16 pair, not a character, so ConvertFromUtf32 throws on it and the
        // generator would crash. Usually it is one half of a pair copied from a "\uD83D\uDE00" escape.
        var problem = code switch
        {
            0 => "is the NUL character, which HTML doesn't allow. Remove it, or use the code point of the character you meant",
            >= 0xD800 and <= 0xDFFF => "is a UTF-16 surrogate, not a character. Use the character's own code point (e.g. '&#x1F600;', not '&#xD83D;&#xDE00;') or the character itself",
            > 0x10FFFF => "is past the last Unicode code point, U+10FFFF. Use the character's own code point (e.g. '&#x1F600;') or the character itself",
            _ => null,
        };
        if (problem is not null)
        {
            var length = end - at + 1;
            throw new TemplateException("NWUI001", $"'{text.Substring(at, length)}' {problem}.", start + at, length);
        }
    }

    private static bool IsEntityName(string name)
    {
        if (name.Length == 0 || !char.IsLetter(name[0]))
        {
            return false;
        }

        foreach (var ch in name)
        {
            if (!char.IsLetterOrDigit(ch))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// How <c>@bind</c> and <c>@bind-Prop</c> are emitted. <see cref="ModelBinding"/> follows the
/// <c>NetWasmUIModelBinding</c> MSBuild property. With it on, the template is emitted twice: once with
/// <see cref="Probe"/> set, to find the type of each bound expression, then with <see cref="Assigned"/> listing the
/// expressions to wrap in a <c>Model&lt;T&gt;</c>.
/// </summary>
/// <summary>
/// How <c>@bind</c> compiles: off (as before model binding), or on, in one of the generator's two passes. The first
/// pass (<see cref="Probe"/>) only marks the bound expressions so their types can be read; the second knows from
/// <see cref="Assigned"/> which of them are plain values to read and assign through a <c>Model&lt;T&gt;</c>. Off, the two
/// passes run only for a template that may bind a <c>[Reactive]</c> property (see <see cref="ReactiveBinds"/>). Compared by
/// value, so a template whose types didn't change isn't emitted again.
/// </summary>
internal sealed class BindSettings : System.IEquatable<BindSettings>
{
    /// <summary>Model binding off: <c>@bind</c> emits what it did before model binding.</summary>
    public static readonly BindSettings Off = new(false, false, null);

    public BindSettings(bool modelBinding, bool probe, ICollection<int>? assigned, IReadOnlyDictionary<int, LiteralType>? literals = null, ICollection<int>? signals = null, IReadOnlyDictionary<int, bool>? conditional = null, IReadOnlyDictionary<int, string>? problems = null)
    {
        this.conditional = conditional;
        this.problems = problems;
        Signals = signals;
        ModelBinding = modelBinding;
        Probe = probe;
        Assigned = assigned;
        Literals = literals;
    }

    /// <summary>The <c>NetWasmUIModelBinding</c> property is on: typed binders, <c>@bind:</c> options and assignable values.</summary>
    public bool ModelBinding { get; }

    /// <summary>The first pass: each bound expression is wrapped in <see cref="TemplateEmitter.ProbeMethod"/>.</summary>
    public bool Probe { get; }

    /// <summary>The start offsets of the <c>@bind</c> attributes whose value is assigned through a model.</summary>
    public ICollection<int>? Assigned { get; }

    /// <summary>
    /// The start offsets of the <c>@bind</c> attributes that name a <c>[Reactive]</c> property and bind the signal behind
    /// it (see <see cref="ReactiveBinds"/>).
    /// </summary>
    public ICollection<int>? Signals { get; }

    /// <summary>
    /// The second pass: the literal component property values (by attribute start) whose property has a literal type,
    /// found in the first pass (only with model binding on).
    /// </summary>
    public IReadOnlyDictionary<int, LiteralType>? Literals { get; }

    /// <summary>The type the literal value of the component property starting at <paramref name="start"/> converts to, if any.</summary>
    public LiteralType? LiteralAt(int start) => Literals is not null && Literals.TryGetValue(start, out var type) ? type : null;

    // By the start of the @bind attribute: the assigned 'item?.Name' whose 'item' may be null, with whether its type is a value
    // type (see IsConditional), and why a property can't be bound.
    private readonly IReadOnlyDictionary<int, bool>? conditional;
    private readonly IReadOnlyDictionary<int, string>? problems;

    /// <summary>
    /// True when the <c>@bind</c> attribute starting at <paramref name="start"/> assigns <c>item?.Name</c>, with nothing to
    /// read or assign while <c>item</c> is null. With <paramref name="withDefault"/>, <c>Name</c> has a value type, and
    /// its default is read then.
    /// </summary>
    public bool IsConditional(int start, out bool withDefault)
    {
        withDefault = false;
        return conditional is not null && conditional.TryGetValue(start, out withDefault);
    }

    /// <summary>Why the <c>@bind</c> attribute starting at <paramref name="start"/> can't bind its property, if so.</summary>
    public string? ProblemAt(int start) => problems is not null && problems.TryGetValue(start, out var problem) ? problem : null;

    /// <summary>True when the <c>@bind</c> attribute starting at <paramref name="start"/> binds the signal behind a property.</summary>
    public bool BindsSignal(int start) => Signals is not null && Signals.Contains(start);

    /// <summary>True when the <c>@bind</c> attribute starting at <paramref name="start"/> binds a plain assignable value.</summary>
    public bool Assigns(int start) => Assigned is not null && Assigned.Contains(start);

    public bool Equals(BindSettings? other) =>
        other is not null && ModelBinding == other.ModelBinding && Probe == other.Probe
        && Same(Assigned, other.Assigned) && Same(Signals, other.Signals) && Same(Literals, other.Literals)
        && Same(conditional, other.conditional) && Same(problems, other.problems);

    public override bool Equals(object? obj) => Equals(obj as BindSettings);

    public override int GetHashCode() => ((Assigned?.Count ?? 0) * 397) ^ (Signals?.Count ?? 0);

    private static bool Same(ICollection<int>? a, ICollection<int>? b) =>
        (a?.Count ?? 0) == (b?.Count ?? 0) && (a is null || a.All(start => b!.Contains(start)));

    private static bool Same<T>(IReadOnlyDictionary<int, T>? a, IReadOnlyDictionary<int, T>? b)
        where T : notnull =>
        (a?.Count ?? 0) == (b?.Count ?? 0) && (a is null || a.All(entry => b!.TryGetValue(entry.Key, out var other) && entry.Value.Equals(other)));
}
