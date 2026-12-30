using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace NetWasm.UI.Generator;

/// <summary>Result of compiling one template (equatable so the incremental pipeline can cache it).</summary>
internal sealed class CompiledTemplate : System.IEquatable<CompiledTemplate>
{
    public CompiledTemplate(string path, string hintName, string? source, TemplateDiagnostic? diagnostic, IReadOnlyList<TemplateDiagnostic>? warnings = null)
    {
        Path = path;
        HintName = hintName;
        Source = source;
        Diagnostic = diagnostic;
        Warnings = warnings ?? System.Array.Empty<TemplateDiagnostic>();
    }

    public string Path { get; }
    public string HintName { get; }
    public string? Source { get; }
    public TemplateDiagnostic? Diagnostic { get; }

    /// <summary>Warnings found while emitting the template (reported besides the source).</summary>
    public IReadOnlyList<TemplateDiagnostic> Warnings { get; }

    public bool Equals(CompiledTemplate? other) =>
        other is not null && Path == other.Path && HintName == other.HintName && Source == other.Source && Equals(Diagnostic, other.Diagnostic)
        && Warnings.SequenceEqual(other.Warnings);

    public override bool Equals(object? obj) => Equals(obj as CompiledTemplate);

    public override int GetHashCode() => (Path.GetHashCode() * 397) ^ (Source?.GetHashCode() ?? 0);
}

internal sealed class TemplateDiagnostic : System.IEquatable<TemplateDiagnostic>
{
    public TemplateDiagnostic(string id, string message, TextSpan span, LinePositionSpan lines)
    {
        Id = id;
        Message = message;
        Span = span;
        Lines = lines;
    }

    public string Id { get; }
    public string Message { get; }
    public TextSpan Span { get; }
    public LinePositionSpan Lines { get; }

    public bool Equals(TemplateDiagnostic? other) =>
        other is not null && Id == other.Id && Message == other.Message && Span == other.Span;

    public override bool Equals(object? obj) => Equals(obj as TemplateDiagnostic);

    public override int GetHashCode() => Id.GetHashCode() ^ Span.GetHashCode();
}

internal static class TemplateCompiler
{
    public static readonly DiagnosticDescriptor ParseError = new(
        "NWUI001", "Template syntax error", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor StructureError = new(
        "NWUI002", "Template structure error", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedError = new(
        "NWUI003", "Unsupported template feature", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <summary>An <c>@on…</c> handler on a component tag that names neither a declared event nor a known DOM event.</summary>
    public static readonly DiagnosticDescriptor UndeclaredEventWarning = new(
        "NWUI004", "Component event not declared", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    /// <summary>
    /// Compiles one template in one pass. <paramref name="binding"/> says how <c>@bind</c> compiles (off when null);
    /// <see cref="CompileWithTypes"/> runs the two passes model binding needs.
    /// </summary>
    /// <param name="componentEvents">
    /// <c>Class.Event</c> entries separated by <c>|</c>: the events each component in the project declares (with
    /// <c>@event</c>, or as an <c>On…</c> delegate property of a C# component). <c>Class.</c> alone marks a component
    /// that declares none, so a tag of it can be checked too.
    /// </param>
    /// <param name="componentProps">
    /// <c>Class.Prop</c> entries separated by <c>|</c>: the properties a parent can set on each component of the project
    /// and of referenced libraries, so that <c>@bind-open</c> sets <c>Open</c> (see <see cref="PropertiesOf(string, string, string)"/>).
    /// </param>
    /// <param name="templateBlocks"><c>NetWasmUITemplateBlocks</c>: the top-level block tags packages own (see <see cref="TemplateParser.Parse(string, string)"/>).</param>
    /// <param name="elementAttributes"><c>NwUiElementAttributes</c> metadata of the file: attributes for every element (see <see cref="ElementAttribute.ParseList"/>).</param>
    /// <param name="textSlots">
    /// <c>Class.Prop</c> entries separated by <c>|</c>: the slot properties marked <c>[SlotText]</c>, of this project's
    /// components and of referenced libraries' (see <see cref="LibraryTextSlotsOf"/> and <see cref="ClassTextSlotsOf"/>).
    /// </param>
    /// <param name="lazyTypes">What the name <c>Lazy</c> can mean in the project (see <see cref="LazyName"/>).</param>
    public static CompiledTemplate Compile(string path, string text, string? rootNamespace, string? projectDir, string? reactiveProps = null, string? injectedConstructors = null, string? genericComponents = null, string? componentEvents = null, BindSettings? binding = null, string? componentProps = null, string? templateBlocks = null, string? elementAttributes = null, string? textSlots = null, string? lazyTypes = null, string? ownEffects = null, string? symbols = null)
    {
        var className = SafeIdentifier(FileStem(path));
        var relativeDir = RelativeDirectory(path, projectDir);
        var hint = Sanitize(relativeDir.Length == 0 ? className : relativeDir.Replace('\\', '.').Replace('/', '.') + "." + className) + ".nwui.g.cs";
        try
        {
            var attributes = ElementAttribute.ParseList(elementAttributes);
            var file = TemplateParser.Parse(text, templateBlocks);
            var ns = file.Namespace?.Code ?? NamespaceOf(relativeDir, rootNamespace);

            var reactive = new HashSet<string>(
                (reactiveProps ?? string.Empty).Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries),
                System.StringComparer.Ordinal);
            foreach (var p in PropsOf(file, className))
            {
                reactive.Add(p);
            }

            var generics = GenericComponent.ParseAll(genericComponents);
            if (file.TypeParams.Count > 0)
            {
                generics[className] = GenericComponent.FromTemplate(file, className);
            }

            var events = new HashSet<string>(
                (componentEvents ?? string.Empty).Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries),
                System.StringComparer.Ordinal);
            foreach (var e in EventsOf(file, className))
            {
                events.Add(e);
            }

            var props = new HashSet<string>(
                (componentProps ?? string.Empty).Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries),
                System.StringComparer.Ordinal);
            props.UnionWith(PropertiesOf(file, className));

            var slots = string.IsNullOrEmpty(textSlots)
                ? null
                : new HashSet<string>(textSlots!.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries), System.StringComparer.Ordinal);

            if (binding is null && ReactiveBinds.MayBind(text) && ReactiveBinds.InFile(file) is { } signals)
            {
                // Compiled from the text alone. CompileWithTypes gives the binds its types found, and with model binding
                // the property is assigned through a Model<T>.
                binding = new BindSettings(false, false, null, null, signals);
            }

            var warnings = new List<TemplateException>();
            var source = TemplateEmitter.Emit(file, text, path, ns, className, reactive, ParseConstructors(injectedConstructors), generics, events, warnings, binding, props, attributes, slots, lazyTypes, ownEffects, symbols);
            List<TemplateDiagnostic>? found = null;
            if (warnings.Count > 0)
            {
                var sourceText = SourceText.From(text);
                found = new List<TemplateDiagnostic>();
                foreach (var w in warnings)
                {
                    found.Add(ToTemplateDiagnostic(w, text, sourceText));
                }
            }

            return new CompiledTemplate(path, hint, source, null, found);
        }
        catch (TemplateException ex)
        {
            return new CompiledTemplate(path, hint, null, ToTemplateDiagnostic(ex, text, SourceText.From(text)));
        }
        catch (System.InsufficientExecutionStackException)
        {
            // The parser and emitter check the stack as they recurse (see TemplateParser.MaxDepth), so a
            // template nested deeper than this host's generator thread can take is an error, not a crash.
            var ex = new TemplateException(
                "NWUI002",
                "Markup is nested too deeply to compile on this build host; split it into components.",
                0,
                1);
            return new CompiledTemplate(path, hint, null, ToTemplateDiagnostic(ex, text, SourceText.From(text)));
        }
    }

    /// <summary>The namespace of a template that may have <c>[Effect]</c> or <c>[Watch]</c> methods (<see cref="EffectNames.OwnOf"/>); null for any other.</summary>
    public static string? EffectScopeOf(string path, string text, string? rootNamespace, string? projectDir, string? templateBlocks)
    {
        if (!EffectNames.MayBeIn(text))
        {
            return null;
        }

        try
        {
            var file = TemplateParser.Parse(text, templateBlocks);
            return EffectNames.MayBeIn(file)
                ? file.Namespace?.Code.Trim() ?? NamespaceOf(RelativeDirectory(path, projectDir), rootNamespace) ?? string.Empty
                : null;
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return null;
        }
    }

    private static TemplateDiagnostic ToTemplateDiagnostic(TemplateException ex, string text, SourceText source)
    {
        var start = System.Math.Max(0, System.Math.Min(ex.Start, text.Length));
        var length = System.Math.Max(0, System.Math.Min(ex.Length, text.Length - start));
        var span = new TextSpan(start, length);
        return new TemplateDiagnostic(ex.Id, ex.Message, span, source.Lines.GetLinePositionSpan(span));
    }

    /// <summary>
    /// <c>Class.Event</c> for each <c>@event</c> of a template, plus <c>Class.</c> so that a component declaring
    /// none is still known (its tags can then be warned about undeclared events).
    /// </summary>
    public static IEnumerable<string> EventsOf(string path, string text, string? templateBlocks = null)
    {
        try
        {
            return EventsOf(TemplateParser.Parse(text, templateBlocks), SafeIdentifier(FileStem(path)));
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return System.Array.Empty<string>();
        }
    }

    private static List<string> EventsOf(TemplateFile file, string className)
    {
        var result = new List<string> { className + "." };
        foreach (var e in file.Events)
        {
            result.Add(className + "." + e.Name.Code);
        }

        // On… delegate properties written in '@code' blocks count too, like those of a C# component: the generator's
        // C# scan doesn't see them, since '@code' is only part of the template's text.
        foreach (var block in file.CodeBlocks)
        {
            var members = SyntaxFactory.ParseCompilationUnit("class __NwCode {" + block.Code + "\n}");
            foreach (var property in members.DescendantNodes().OfType<PropertyDeclarationSyntax>())
            {
                if (property.Parent is ClassDeclarationSyntax { Identifier.ValueText: "__NwCode" } && EventEntry(property, className) is { } entry)
                {
                    result.Add(entry);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// For a property of a C# class that looks like a component event, <c>Class.Event</c> (see <see cref="EventName"/>).
    /// Null otherwise. Decided from syntax alone, like <see cref="IsPropType"/>.
    /// </summary>
    public static string? EventOf(PropertyDeclarationSyntax property) =>
        property.Parent is ClassDeclarationSyntax cls && EventName(property) is { } name
            ? cls.Identifier.ValueText + "." + name
            : null;

    /// <summary>
    /// Before a <c>Class.OnName</c> entry among the events: a delegate property that takes code to run when a tag sets it
    /// as a property (<c>OnSelect="@Go(item)"</c>), but that <c>@on…</c> doesn't set. Either its name is a DOM event's,
    /// or its component comes from a library.
    /// </summary>
    public const string CallbackMark = "=";

    /// <summary>
    /// Before an entry for an <c>On…</c> property that takes a value, though another component with the same short name
    /// takes code to run there: with the component's full name, or with the short name when two components of the project
    /// disagree, so that the short name alone tells nothing.
    /// </summary>
    public const string PlainCallbackMark = "-";

    /// <summary>
    /// <c>=Class.e</c> for a component's class with a member called <c>e</c>, its own or inherited: in its template's code to
    /// run the name is that member, not the event. Null for any other class.
    /// </summary>
    public static string? MemberEOf(INamedTypeSymbol? type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            // A primary constructor's parameter is no member, but its class's code can use it.
            if (!t.GetMembers(HandlerCode.EventVariable).IsEmpty
                || (SymbolEqualityComparer.Default.Equals(t, type) && t.InstanceConstructors.Any(static c =>
                    c.Parameters.Any(static p => p.Name == HandlerCode.EventVariable) && c.DeclaringSyntaxReferences.Any(static r => r.GetSyntax() is TypeDeclarationSyntax))))
            {
                return CallbackMark + type!.Name + "." + HandlerCode.EventVariable;
            }
        }

        return null;
    }

    /// <summary>The entry that says every template of the project has an <c>e</c> of its own (<see cref="IsEverywhereE"/>).</summary>
    public const string EverywhereE = CallbackMark + "*." + HandlerCode.EventVariable;

    /// <summary>What can give all of the project's files a name <c>e</c>: a global using, or a type of that name.</summary>
    public static bool MayBeEverywhereE(SyntaxNode node) => node switch
    {
        UsingDirectiveSyntax { GlobalKeyword.RawKind: (int)SyntaxKind.GlobalKeyword } u =>
            u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) || u.Alias?.Name.Identifier.ValueText == HandlerCode.EventVariable,
        BaseTypeDeclarationSyntax t => t.Identifier.ValueText == HandlerCode.EventVariable && t.Parent is not TypeDeclarationSyntax,
        _ => false,
    };

    /// <summary>Whether a node <see cref="MayBeEverywhereE"/> accepts does: a <c>global using static</c> only when its type has an <c>e</c>.</summary>
    public static bool IsEverywhereE(SyntaxNode node, SemanticModel model, System.Threading.CancellationToken ct) =>
        node is not UsingDirectiveSyntax { Alias: null } u || HasStaticE(model.GetSymbolInfo(u.NamespaceOrType, ct).Symbol as INamedTypeSymbol);

    // What 'using static' brings into scope: static members, constants and nested types.
    private static bool HasStaticE(INamedTypeSymbol? type) =>
        type is not null && type.GetMembers(HandlerCode.EventVariable).Any(static m => m.IsStatic || m is INamedTypeSymbol);

    /// <summary>The type of an <c>@using static</c>, from the text after <c>@using</c>; null for another kind of using.</summary>
    public static string? StaticUsing(string code)
    {
        const string keyword = "static";
        code = code.Trim();
        return code.Length > keyword.Length && code.StartsWith(keyword, System.StringComparison.Ordinal) && char.IsWhiteSpace(code[keyword.Length])
            ? code.Substring(keyword.Length).Trim()
            : null;
    }

    /// <summary>The entry for a type of an <c>@using static</c> that has an <c>e</c>.</summary>
    public static string StaticEntry(string type) => CallbackMark + "static " + type + "." + HandlerCode.EventVariable;

    /// <summary>The types of a template's <c>@using static</c> lines; none, without parsing it, for most templates.</summary>
    public static IEnumerable<string> StaticUsingsOf(string text, string? templateBlocks)
    {
        if (!text.Contains("@using") || !text.Contains("static") || !HandlerCode.HasWord(text))
        {
            return System.Array.Empty<string>();
        }

        try
        {
            return TemplateParser.Parse(text, templateBlocks).Usings.Select(static u => StaticUsing(u.Code)).Where(static t => t is not null).Select(static t => t!).ToArray();
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return System.Array.Empty<string>();
        }
    }

    /// <summary>The entries (<see cref="StaticEntry"/>) for those of <paramref name="types"/>, separated by <c>|</c>, that have an <c>e</c>.</summary>
    public static string StaticEntriesOf(string types, Compilation compilation) =>
        types.Length == 0 ? types : string.Join("|", types.Split('|').Where(t => HasStaticE(TypeNamed(t, compilation))).Select(StaticEntry));

    // The type a using names from the top: usings come before the template's namespace, so no shorter name finds it.
    private static INamedTypeSymbol? TypeNamed(string name, Compilation compilation)
    {
        var parts = new List<string>();
        for (var syntax = (NameSyntax?)(SyntaxFactory.ParseTypeName(name) as NameSyntax); syntax is not null; syntax = (syntax as QualifiedNameSyntax)?.Left)
        {
            var simple = syntax switch { QualifiedNameSyntax q => q.Right, AliasQualifiedNameSyntax a => a.Name, _ => syntax as SimpleNameSyntax };
            if (simple is null)
            {
                return null;
            }

            parts.Insert(0, simple is GenericNameSyntax g ? g.Identifier.ValueText + "`" + g.TypeArgumentList.Arguments.Count : simple.Identifier.ValueText);
        }

        // A.B.C is C in the namespace A.B, or nested in B of the namespace A, or in B nested in A.
        for (var types = 1; types <= parts.Count; types++)
        {
            var outer = string.Join(".", parts.Take(parts.Count - types + 1));
            if (compilation.GetTypeByMetadataName(string.Join("+", parts.Skip(parts.Count - types + 1).Prepend(outer))) is { } type)
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>Whether an <c>@code</c> block has a member called <c>e</c>.</summary>
    public static bool DeclaresE(string code) =>
        SyntaxFactory.ParseCompilationUnit("class __NwCode {" + code + "\n}").Members.OfType<ClassDeclarationSyntax>().SelectMany(static c => c.Members).Any(static m => m switch
        {
            BaseFieldDeclarationSyntax f => f.Declaration.Variables.Any(static v => v.Identifier.ValueText == HandlerCode.EventVariable),
            PropertyDeclarationSyntax p => p.Identifier.ValueText == HandlerCode.EventVariable,
            MethodDeclarationSyntax p => p.Identifier.ValueText == HandlerCode.EventVariable,
            EventDeclarationSyntax p => p.Identifier.ValueText == HandlerCode.EventVariable,
            BaseTypeDeclarationSyntax p => p.Identifier.ValueText == HandlerCode.EventVariable,
            DelegateDeclarationSyntax p => p.Identifier.ValueText == HandlerCode.EventVariable,
            _ => false,
        });

    /// <summary>
    /// The entry for a property of a C# class: <see cref="EventOf"/>'s, or one marked with <see cref="CallbackMark"/> when
    /// only its name, a DOM event's, keeps it from being an event. Null otherwise.
    /// </summary>
    public static string? EventEntryOf(PropertyDeclarationSyntax property) =>
        property.Parent is ClassDeclarationSyntax cls ? EventEntry(property, cls.Identifier.ValueText) : null;

    private static string? EventEntry(PropertyDeclarationSyntax property, string className)
    {
        if (EventName(property) is { } name)
        {
            return className + "." + name;
        }

        // One that can't be read has no type to make the handler for, so its value stays as written.
        return DelegateName(property) is { } callback && !callback.EndsWith(TemplateEmitter.WriteOnlyEvent, System.StringComparison.Ordinal)
            ? CallbackMark + className + ".On" + callback
            : null;
    }

    /// <summary>
    /// The event name (without <c>On</c>) of a property that a parent's <c>@on…</c> can set: public, not static,
    /// named <c>On</c> + an upper-case letter, of type <c>Action</c>, <c>Action&lt;…&gt;</c> or <c>Func&lt;…&gt;</c>
    /// (optionally nullable or qualified), with a <c>set</c> or <c>init</c> the parent can use. Null otherwise.
    /// Ends in <see cref="TemplateEmitter.WriteOnlyEvent"/> when the parent can't read the property.
    /// </summary>
    /// <remarks>
    /// A name that is a DOM event in any case (<c>OnClick</c>) is not an event: <c>@onclick</c> on a component tag
    /// stays a DOM listener, with its modifiers, its <c>DomEvent</c> argument and handlers that add up.
    /// </remarks>
    private static string? EventName(PropertyDeclarationSyntax property) =>
        TemplateEmitter.IsDomEvent(property.Identifier.ValueText.Length < 3 ? string.Empty : property.Identifier.ValueText.Substring(2))
            ? null
            : DelegateName(property);

    // As EventName, whatever the name.
    private static string? DelegateName(PropertyDeclarationSyntax property)
    {
        var name = property.Identifier.ValueText;
        if (name.Length < 3 || !name.StartsWith("On", System.StringComparison.Ordinal) || !char.IsUpper(name[2])
            || !property.Modifiers.Any(static m => m.IsKind(SyntaxKind.PublicKeyword))
            || property.Modifiers.Any(static m => m.IsKind(SyntaxKind.StaticKeyword))
            || !HasPublicSetter(property))
        {
            return null;
        }

        var type = property.Type is NullableTypeSyntax n ? n.ElementType : property.Type;
        var simple = type switch
        {
            QualifiedNameSyntax q => q.Right,
            AliasQualifiedNameSyntax a => a.Name,
            _ => type,
        };
        var delegateName = simple switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            GenericNameSyntax g => g.Identifier.ValueText,
            _ => null,
        };
        return delegateName is "Action" || (delegateName is "Func" && simple is GenericNameSyntax)
            ? name.Substring(2) + (HasReadableGetter(property) ? string.Empty : TemplateEmitter.WriteOnlyEvent)
            : null;
    }

    // A 'get' accessor that a parent in this project can use; the counterpart of HasPublicSetter.
    private static bool HasReadableGetter(PropertyDeclarationSyntax property)
    {
        foreach (var accessor in property.AccessorList!.Accessors)
        {
            if (accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
            {
                var isProtected = accessor.Modifiers.Any(static m => m.IsKind(SyntaxKind.ProtectedKeyword));
                var isInternal = accessor.Modifiers.Any(static m => m.IsKind(SyntaxKind.InternalKeyword));
                return !accessor.Modifiers.Any(static m => m.IsKind(SyntaxKind.PrivateKeyword)) && (!isProtected || isInternal);
            }
        }

        return false;
    }

    // A 'set' or 'init' accessor that a parent in this project can use: public (no modifier), 'internal' or
    // 'protected internal'; not 'private', 'protected' or 'private protected'. The parent's object initializer
    // assigns the property. Get-only and expression-bodied properties have none.
    private static bool HasPublicSetter(PropertyDeclarationSyntax property)
    {
        if (property.AccessorList is null)
        {
            return false;
        }

        foreach (var accessor in property.AccessorList.Accessors)
        {
            if (!accessor.IsKind(SyntaxKind.SetAccessorDeclaration) && !accessor.IsKind(SyntaxKind.InitAccessorDeclaration))
            {
                continue;
            }

            var isPrivate = accessor.Modifiers.Any(static m => m.IsKind(SyntaxKind.PrivateKeyword));
            var isProtected = accessor.Modifiers.Any(static m => m.IsKind(SyntaxKind.ProtectedKeyword));
            var isInternal = accessor.Modifiers.Any(static m => m.IsKind(SyntaxKind.InternalKeyword));
            if (!isPrivate && (!isProtected || isInternal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <c>Class.Event</c> for the <c>On…</c> event properties a component class inherits from base classes declared in
    /// this project (the rule of <see cref="EventOf"/>, applied to each base class's declarations). Its own properties
    /// are found from their syntax. Those of a base class from another assembly are marked with <see cref="CallbackMark"/>,
    /// like the properties of that assembly's own components.
    /// </summary>
    public static IEnumerable<string> InheritedEventsOf(INamedTypeSymbol? type, System.Threading.CancellationToken ct)
    {
        var result = new List<string>();
        for (var b = type?.BaseType; b is not null; b = b.BaseType)
        {
            if (b.DeclaringSyntaxReferences.IsEmpty)
            {
                if (IsComponent(b))
                {
                    result.AddRange(b.GetMembers().OfType<IPropertySymbol>().Where(IsCallback).Select(p => CallbackMark + type!.Name + "." + p.Name));
                }

                continue;
            }

            foreach (var reference in b.OriginalDefinition.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(ct) is not ClassDeclarationSyntax cls)
                {
                    continue;
                }

                foreach (var property in cls.Members.OfType<PropertyDeclarationSyntax>())
                {
                    if (EventEntry(property, type!.Name) is { } entry)
                    {
                        result.Add(entry);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Compiles a template with model binding on. <c>@bind="expr"</c> binds a signal, form field or model as it is, and
    /// any other assignable expression through a <c>Model&lt;T&gt;</c> that reads and assigns it. Telling the two apart
    /// needs the expression's type, which depends on the component's members, <c>@code</c>, and the template's own
    /// locals (an <c>@foreach</c> variable). So the template is emitted once with each bound expression wrapped in
    /// <see cref="TemplateEmitter.ProbeMethod"/>, that source is added to the compilation to read each argument's type,
    /// and the template is emitted again knowing which expressions to wrap.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Members another source generator adds (a <c>[Reactive]</c> property's <c>NameSignal</c>, for instance) aren't in
    /// the compilation the generator sees. An expression whose type can't be found is passed as it is, as before model
    /// binding, which is right for those signals.
    /// </para>
    /// <para>
    /// The same first pass finds the types of component properties given a literal value (<c>MaxFiles="2"</c>), so the
    /// second pass writes the value as the property's type (see <see cref="LiteralType"/>). The compilation doesn't hold
    /// the generator's own output, so the properties of components written as <c>.nwui</c> templates come from
    /// <paramref name="components"/>: a declaration of each other template's class with its <c>@prop</c>s and
    /// <c>@code</c> properties. A property it can't find (an unknown name, or one another generator adds) keeps the
    /// text.
    /// </para>
    /// </remarks>
    public static CompiledTemplate CompileWithTypes(string path, string text, string? rootNamespace, string? projectDir, string? reactiveProps, string? injectedConstructors, string? genericComponents, string? componentEvents, Compilation compilation, System.Threading.CancellationToken ct, bool modelBinding = true, TemplateComponents? components = null, string? componentProps = null, string? templateBlocks = null, string? elementAttributes = null, string? textSlots = null, string? lazyTypes = null, string? ownEffects = null, string? symbols = null)
    {
        var probe = new TypeProbe(new TemplateInput(
            path, text, rootNamespace, projectDir, modelBinding, reactiveProps ?? string.Empty, injectedConstructors ?? string.Empty, genericComponents ?? string.Empty,
            componentEvents ?? string.Empty, componentProps ?? string.Empty, templateBlocks, elementAttributes, textSlots, lazyTypes, ownEffects: ownEffects, symbols: symbols));
        return EmitWithTypes(ReadTypes(System.Collections.Immutable.ImmutableArray.Create(probe), compilation, components, null, ct)[0]);
    }

    /// <summary>The second pass of <see cref="CompileWithTypes"/>, for a template with what <see cref="ReadTypes"/> found.</summary>
    public static CompiledTemplate EmitWithTypes((TypeProbe Probe, BindSettings? Types) read) =>
        read.Types is null ? read.Probe.Compiled : CompileInput(read.Probe.Input, read.Types);

    public static CompiledTemplate CompileInput(TemplateInput t, BindSettings? binding) => Compile(
        t.Path, t.Text, t.Namespace, t.ProjectDir, t.ReactiveProps, t.Constructors, t.Generics, t.Events, binding, t.Props, t.Blocks, t.ElementAttributes, t.TextSlots, t.LazyTypes, t.OwnEffects, t.Symbols);

    /// <summary>
    /// Reads the types the first pass of each template asked for; null for a template whose first pass found an error,
    /// which is reported as the final pass would. One compilation serves all the templates: C# binds the project's
    /// declarations again for each new one, which costs far more than reading a template's few types. What was read is kept
    /// in <paramref name="visible"/>, so that editing one template reads the types of that one only, and editing C# that no
    /// template can see reads none.
    /// </summary>
    public static List<(TypeProbe Probe, BindSettings? Types)> ReadTypes(System.Collections.Immutable.ImmutableArray<TypeProbe> probes, Compilation compilation, TemplateComponents? components, VisibleCSharp? visible, System.Threading.CancellationToken ct)
    {
        var result = new List<(TypeProbe Probe, BindSettings? Types)>(probes.Length);
        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;

        // Types depend on the C#, on what the templates declare, and on the template itself: with the first two unchanged,
        // those of an unchanged template are the ones read before.
        var known = visible?.TypesRead is { } before && Equals(before.Item1, components) ? before.Item2 : null;
        BindSettings? Known(TypeProbe probe) =>
            known is not null && known.TryGetValue(probe.Input.Path, out var read) && read.Probe.Equals(probe) ? read.Types : null;

        // A template's first pass declares its class in full, so the declaration for the other templates is left out.
        var paths = new HashSet<string>(System.StringComparer.Ordinal);
        var trees = new List<SyntaxTree>();
        foreach (var probe in probes)
        {
            if (Known(probe) is null && probe.Tree(options, ct) is { } tree)
            {
                paths.Add(probe.Input.Path);
                trees.Add(tree);
            }
        }

        if (trees.Count > 0)
        {
            compilation = compilation.AddSyntaxTrees(components is null ? trees : components.TreesExcept(paths, options, ct).Concat(trees));
        }

        var all = new Dictionary<string, (TypeProbe Probe, BindSettings Types)>(System.StringComparer.Ordinal);
        foreach (var probe in probes)
        {
            var types = Known(probe) ?? (probe.Tree(options, ct) is { } tree ? TypesIn(tree, compilation, probe.Input.ModelBinding, ct) : null);
            result.Add((probe, types));
            if (types is not null)
            {
                all[probe.Input.Path] = (probe, types);
            }
        }

        // Replaced as a whole: two runs may be here at once, and either result is right.
        if (visible is not null)
        {
            visible.TypesRead = System.Tuple.Create(components, all);
        }

        return result;
    }

    private static BindSettings TypesIn(SyntaxTree tree, Compilation compilation, bool modelBinding, System.Threading.CancellationToken ct)
    {
        var model = compilation.GetSemanticModel(tree);
        var assigned = new HashSet<int>();
        var literals = new Dictionary<int, LiteralType>();
        var signals = new HashSet<int>();
        var conditional = new Dictionary<int, bool>();
        var problems = new Dictionary<int, string>();
        foreach (var call in tree.GetRoot(ct).DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            // A literal component property value: the type of the property it is assigned to, in the object initializer,
            // or of the parameter it is passed to, when a generic tag's type arguments are inferred (__nwInfer).
            if (call.Expression is IdentifierNameSyntax { Identifier.ValueText: TemplateEmitter.LiteralProbeMethod }
                && call.ArgumentList.Arguments.Count == 2
                && call.ArgumentList.Arguments[1].Expression is LiteralExpressionSyntax { Token.Value: int at })
            {
                if (LiteralTargetType(call, model, ct) is { } target && LiteralType.Of(target) is { } literal)
                {
                    literals[at] = literal;
                }

                continue;
            }

            if (call.Expression is not IdentifierNameSyntax { Identifier.ValueText: TemplateEmitter.ProbeMethod }
                || call.ArgumentList.Arguments.Count != 2
                || call.ArgumentList.Arguments[1].Expression is not LiteralExpressionSyntax { Token.Value: int start })
            {
                continue;
            }

            var bound = call.ArgumentList.Arguments[0].Expression;
            var type = model.GetTypeInfo(bound, ct).Type;
            if (type is null || type.TypeKind == TypeKind.Error)
            {
                // Possibly a property another generator adds (see MirroredPropertyType); still unknown is passed as is.
                type = MirroredPropertyType(bound, model, ct);
            }

            // A [Reactive] property of a type that isn't known yet (another generator declares it) has a signal all the same.
            var assignable = IsAssigned(type);
            if (!assignable && type is not (null or { TypeKind: TypeKind.Error }))
            {
                continue;
            }

            // What takes the bound expression: an element's binder, or a component's property.
            var element = call.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax } };
            var taker = element ? null : TargetType(call, model, ct);
            var mayBeNull = ReactiveBinds.Unwrapped(bound) is ConditionalAccessExpressionSyntax;
            if ((taker == SignalType || (!modelBinding && (element || taker == ModelType)))
                && ReactiveBinds.SignalProperty(bound, model, out var limited, ct) is { } property)
            {
                if (limited is null && (!mayBeNull || taker == SignalType))
                {
                    signals.Add(start);
                    continue;
                }

                if (taker == SignalType || (property.SetMethod is { } set && !model.IsAccessible(call.SpanStart, set))
                    || (property.GetMethod is { } get && !model.IsAccessible(call.SpanStart, get)))
                {
                    problems[start] = $"'@bind' can't set '{property.Name}' here: it has a '{limited}'." + (taker == SignalType
                        ? $" Its signal is read-only, and the component's property takes a signal. Remove '{limited!.Split(' ')[0]}' to bind it."
                        : $" Remove '{limited!.Split(' ')[0]}' to bind it, or bind it in its own class.");
                    continue;
                }
            }
            else if (!modelBinding || !assignable)
            {
                continue;
            }

            // Read and assigned through a Model<T>. That is also how an element binds a [Reactive] property without model
            // binding when it can't take the signal once and for all: 'item' may be null now and set later, or be another
            // item then, and the signal of a property with a 'private set' is read-only.
            assigned.Add(start);
            if (mayBeNull && ReactiveBinds.BoundName(bound) is { } name && model.GetSymbolInfo(name, ct).Symbol is { ContainingType.IsReferenceType: true } member)
            {
                // 'item?.Done' is a bool?, and the input shows a bool: false while there is no item.
                var own = (member as IPropertySymbol)?.Type ?? (member as IFieldSymbol)?.Type;
                conditional[start] = own is { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T };
            }
        }

        return new BindSettings(modelBinding, false, assigned, literals, signals, conditional, problems);
    }

    /// <summary>
    /// The type of a bound member chain the compilation can't type, <c>edit.Customer.Name</c>, when it starts at a class
    /// carrying an attribute whose class is marked <c>[MirrorsProperties]</c> (<c>[EditModel(typeof(OrderDto))]</c>): a
    /// generator gives that class a settable property for each public property of the attribute's type, which this
    /// compilation doesn't hold. Each further name is looked up on the type of the property before it, so a nested type
    /// mirrored by a class of its own resolves too. Null when the chain doesn't start at such a class or a name isn't a
    /// property there (a generated <c>TitleSignal</c>): the expression is then passed as it is.
    /// </summary>
    private static ITypeSymbol? MirroredPropertyType(ExpressionSyntax bound, SemanticModel model, System.Threading.CancellationToken ct)
    {
        // Down the chain to the first expression with a known type, collecting the names after it (innermost last).
        var names = new List<string>();
        ITypeSymbol? current;
        var e = bound;
        while (true)
        {
            var known = model.GetTypeInfo(e, ct).Type;
            if (known is not null && known.TypeKind != TypeKind.Error)
            {
                // Never the bound itself, whose type is unknown (that is why this runs): a name was collected.
                current = MirroredSource(known, model.Compilation.GetTypeByMetadataName("NetWasm.UI.MirrorsPropertiesAttribute"));
                break;
            }

            // edit.Customer!.Name: a nested edit model can be null, so a chain through one often has a '!'.
            if (e is PostfixUnaryExpressionSyntax notNull && notNull.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                e = notNull.Operand;
                continue;
            }

            if (e is not MemberAccessExpressionSyntax member || !member.IsKind(SyntaxKind.SimpleMemberAccessExpression))
            {
                return null;
            }

            names.Add(member.Name.Identifier.ValueText);
            e = member.Expression;
        }

        for (var i = names.Count - 1; i >= 0 && current is not null; i--)
        {
            current = PublicProperty(current, names[i])?.Type;
        }

        return current;
    }

    /// <summary>The type named by the first <c>[MirrorsProperties]</c>-marked attribute on <paramref name="type"/>.</summary>
    private static ITypeSymbol? MirroredSource(ITypeSymbol type, INamedTypeSymbol? mirrors)
    {
        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.ConstructorArguments.Length == 0 || attribute.ConstructorArguments[0].Kind != TypedConstantKind.Type)
            {
                continue;
            }

            // An attribute Roslyn can't bind still has a class (an error type), and a typeof argument a type.
            foreach (var marker in attribute.AttributeClass!.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(marker.AttributeClass, mirrors))
                {
                    return (ITypeSymbol)attribute.ConstructorArguments[0].Value!;
                }
            }
        }

        return null;
    }

    private static IPropertySymbol? PublicProperty(ITypeSymbol type, string name)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var m in t.GetMembers(name))
            {
                if (m is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public } p)
                {
                    return p;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a bound expression of this type is assigned through a model: yes for a plain value (a string, a number,
    /// a record …), no for a signal, form field or model, which binders take as they are, and no when the type is
    /// unknown.
    /// </summary>
    private static bool IsAssigned(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        for (var t = type as INamedTypeSymbol; t is not null; t = t.BaseType)
        {
            var name = t.OriginalDefinition.ToDisplayString();
            if (name is "NetWasm.UI.Reactive.Signal<T>" or "NetWasm.UI.Forms.Field<T>" or "NetWasm.UI.Model<T>")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// For a component class whose only accessible constructor takes parameters: its simple name, then the
    /// fully qualified parameter types, separated by tabs. The parent fills the parameters with <c>Inject&lt;T&gt;()</c>.
    /// Null when the class has a parameterless constructor, several candidates, or is not a component.
    /// </summary>
    public static string? InjectedConstructorOf(INamedTypeSymbol? type)
    {
        if (type is null || type.IsAbstract || type.IsStatic || type.TypeParameters.Length > 0 || !MayBeComponent(type))
        {
            return null;
        }

        IMethodSymbol? only = null;
        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                continue;
            }

            if (ctor.Parameters.Length == 0 || only is not null)
            {
                return null;
            }

            only = ctor;
        }

        if (only is null)
        {
            return null;
        }

        var b = new StringBuilder(type.Name);
        foreach (var p in only.Parameters)
        {
            if (p.RefKind != RefKind.None || p.IsParams)
            {
                return null;
            }

            b.Append('\t').Append(p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }

        return b.ToString();
    }

    /// <summary>
    /// For a generic component class: its simple name and type parameter names, separated by tabs, followed by what
    /// a tag needs to infer them (see <see cref="GenericComponent"/>).
    /// </summary>
    public static string? GenericComponentOf(INamedTypeSymbol? type)
    {
        if (type is null || type.IsAbstract || type.IsStatic || type.TypeParameters.Length == 0 || !MayBeComponent(type))
        {
            return null;
        }

        return GenericComponent.FromSymbol(type).Serialize();
    }

    /// <summary>The same for a template with <c>@typeparam</c>; null when it has none or doesn't parse.</summary>
    public static string? GenericComponentOf(string path, string text, string? templateBlocks = null)
    {
        try
        {
            var file = TemplateParser.Parse(text, templateBlocks);
            return file.TypeParams.Count == 0 ? null : GenericComponent.FromTemplate(file, SafeIdentifier(FileStem(path))).Serialize();
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return null;
        }
    }

    /// <summary>
    /// A <c>Component</c> subclass, or a partial class whose base may come from a generated <c>.nwui</c> part
    /// (generated sources are not visible to the semantic model in the same run).
    /// </summary>
    private static bool MayBeComponent(INamedTypeSymbol type)
    {
        for (var b = type.BaseType; b is not null; b = b.BaseType)
        {
            if (b.Name == "Component" && b.ContainingNamespace?.ToDisplayString() == "NetWasm.UI")
            {
                return true;
            }
        }

        if (type.BaseType is { SpecialType: not SpecialType.System_Object })
        {
            return false;
        }

        foreach (var r in type.DeclaringSyntaxReferences)
        {
            if (r.GetSyntax() is ClassDeclarationSyntax cls && cls.Modifiers.Any(static m => m.IsKind(SyntaxKind.PartialKeyword)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Parses <c>Name\tA\tB</c> lines; names given twice with different values are dropped.</summary>
    private static Dictionary<string, string[]>? ParseConstructors(string? all)
    {
        if (string.IsNullOrEmpty(all))
        {
            return null;
        }

        var result = new Dictionary<string, string[]>(System.StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var entry in all!.Split('\n'))
        {
            var parts = entry.Split('\t');
            var types = new string[parts.Length - 1];
            System.Array.Copy(parts, 1, types, 0, types.Length);
            if (result.TryGetValue(parts[0], out var existing) && string.Join("\t", existing) != string.Join("\t", types))
            {
                ambiguous.Add(parts[0]);
            }

            result[parts[0]] = types;
        }

        // Two components with the same simple name and different constructors: leave both to the C# compiler.
        foreach (var name in ambiguous)
        {
            result.Remove(name);
        }

        return result;
    }

    private const string SignalType = "NetWasm.UI.Reactive.Signal<T>", ModelType = "NetWasm.UI.Model<T>";

    // The type of the component's property a bound expression goes to, as its definition. A [Reactive] property gives a
    // Signal<T> the signal behind it, and without model binding a Model<T> or an element's binder too; with model binding
    // those two assign the property instead. Any other type (a string, a Prop<T>) gets the property's value, as it always did.
    private static string? TargetType(InvocationExpressionSyntax probe, SemanticModel model, System.Threading.CancellationToken ct)
    {
        var type = LiteralTargetType(probe, model, ct);
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } optional)
        {
            // Model<T> is a struct, so an optional one is a Nullable<Model<T>>, which takes the signal as well.
            type = optional.TypeArguments[0];
        }

        return type?.OriginalDefinition.ToDisplayString();
    }

    // The type a literal probe's value goes to: the property it is assigned to, or the parameter of the generated method
    // it is passed to when a generic tag's type arguments are inferred. The probe gives a string, so that call doesn't
    // bind in this pass: the method is looked up by name instead. Its literal parameters are written-out types, never
    // a type parameter.
    private static ITypeSymbol? LiteralTargetType(InvocationExpressionSyntax probe, SemanticModel model, System.Threading.CancellationToken ct)
    {
        if (probe.Parent is AssignmentExpressionSyntax assignment)
        {
            return (model.GetSymbolInfo(assignment.Left, ct).Symbol as IPropertySymbol)?.Type;
        }

        return probe.Parent is ArgumentSyntax { NameColon: null } argument
            && argument.Parent is ArgumentListSyntax list
            && list.Parent is InvocationExpressionSyntax { Expression: IdentifierNameSyntax name }
            && name.Identifier.ValueText.StartsWith(TemplateEmitter.InferMethodPrefix, System.StringComparison.Ordinal)
            && model.LookupSymbols(name.SpanStart, name: name.Identifier.ValueText).OfType<IMethodSymbol>().FirstOrDefault() is { } method
                ? method.Parameters.ElementAtOrDefault(list.Arguments.IndexOf(argument))?.Type
                : null;
    }

    /// <summary>
    /// Whether a template gives a component property a literal value that may convert to the property's type
    /// (<c>MaxFiles="2"</c>), so it needs the compilation. False for a template that doesn't parse, or that is nested too
    /// deeply for the stack: its error is reported without it.
    /// </summary>
    public static bool HasTypedLiterals(string text, string? templateBlocks = null)
    {
        try
        {
            return TemplateEmitter.HasTypedLiterals(TemplateParser.Parse(text, templateBlocks).Nodes);
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            return false;
        }
    }

    // The namespace of a template without @namespace: the root namespace and the folders under the project.
    private static string? NamespaceOf(string relativeDir, string? rootNamespace)
    {
        var ns = rootNamespace;
        foreach (var part in relativeDir.Split(new[] { '/', '\\' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            ns = string.IsNullOrEmpty(ns) ? SafeIdentifier(part) : ns + "." + SafeIdentifier(part);
        }

        return ns;
    }

    /// <summary>The <see cref="LazyName"/> entry of a template named <c>Lazy.nwui</c>; null for any other, or one that doesn't parse.</summary>
    public static string? LazyComponentOf(string path, string text, string? rootNamespace, string? projectDir, string? templateBlocks = null)
    {
        if (FileStem(path) != "Lazy")
        {
            return null;
        }

        try
        {
            var file = TemplateParser.Parse(text, templateBlocks);
            return LazyName.Entry(true, file.Namespace?.Code ?? NamespaceOf(RelativeDirectory(path, projectDir), rootNamespace), file.TypeParams.Count);
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return null;
        }
    }

    /// <summary>
    /// A C# declaration of a template's class with its public properties (each <c>@prop</c>, and the public
    /// properties and enums of its <c>@code</c>), for <see cref="CompileWithTypes"/> to find the type of a property
    /// another template gives a literal value. Null for a template that doesn't parse, or that is nested too deeply for
    /// the stack: <see cref="Compile"/> reports its error.
    /// </summary>
    public static string? ComponentStubOf(string path, string text, string? rootNamespace, string? projectDir, string? templateBlocks = null)
    {
        TemplateFile file;
        try
        {
            file = TemplateParser.Parse(text, templateBlocks);
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            return null;
        }

        var className = SafeIdentifier(FileStem(path));
        var ns = file.Namespace?.Code ?? NamespaceOf(RelativeDirectory(path, projectDir), rootNamespace);
        // The usings of the generated class: without them, a property's Signal<T> or Model<T> is an unknown type here.
        var sb = new StringBuilder(TemplateEmitter.DefaultUsings);
        foreach (var u in file.Usings)
        {
            sb.Append("using ").Append(u.Code).Append(";\n");
        }

        if (!string.IsNullOrEmpty(ns))
        {
            sb.Append("namespace ").Append(ns).Append(";\n");
        }

        sb.Append("public partial class ").Append(className);
        if (file.TypeParams.Count > 0)
        {
            sb.Append('<').Append(string.Join(", ", file.TypeParams.Select(t => t.Name.Code))).Append('>');
        }

        sb.Append(" : global::NetWasm.UI.Component\n{\n");
        foreach (var p in file.Props)
        {
            sb.Append("    public global::NetWasm.UI.Prop<").Append(p.Type.Code).Append("> ").Append(p.Name.Code).Append(" { get; set; }\n");
        }

        foreach (var block in file.CodeBlocks)
        {
            var tree = CSharpSyntaxTree.ParseText("class __C {" + block.Code + "\n}");
            foreach (var member in tree.GetRoot().DescendantNodes())
            {
                if (member.Parent is not ClassDeclarationSyntax { Identifier.ValueText: "__C" })
                {
                    continue;
                }

                if (member is PropertyDeclarationSyntax prop && prop.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword)))
                {
                    sb.Append("    public ").Append(prop.Type.ToString()).Append(' ').Append(prop.Identifier.ValueText).Append(" { get; set; }\n");
                }
                else if (member is EnumDeclarationSyntax e)
                {
                    sb.Append("    ").Append(e.WithoutTrivia().ToString()).Append('\n');
                }
            }
        }

        sb.Append("}\n");
        return sb.ToString();
    }

    /// <summary>
    /// <c>Class.Prop</c> for every property a parent can set on a template: each <c>@prop</c>, and each public instance
    /// property with a public <c>set</c> or <c>init</c> in <c>@code</c>. A parent's <c>@bind-</c> finds its property
    /// among them without case (<c>@bind-open</c> sets <c>Open</c>). Private helpers aren't listed, so editing one
    /// changes nothing other templates compile from.
    /// </summary>
    public static IEnumerable<string> PropertiesOf(string path, string text, string? templateBlocks = null)
    {
        try
        {
            return PropertiesOf(TemplateParser.Parse(text, templateBlocks), SafeIdentifier(FileStem(path)));
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return System.Array.Empty<string>();
        }
    }

    private static List<string> PropertiesOf(TemplateFile file, string className)
    {
        var result = new List<string>();
        foreach (var p in file.Props)
        {
            result.Add(className + "." + p.Name.Code);
        }

        foreach (var block in file.CodeBlocks)
        {
            var members = SyntaxFactory.ParseCompilationUnit("class __NwCode {" + block.Code + "\n}");
            foreach (var property in members.DescendantNodes().OfType<PropertyDeclarationSyntax>())
            {
                if (property.Parent is ClassDeclarationSyntax { Identifier.ValueText: "__NwCode" } && IsSettable(property))
                {
                    result.Add(className + "." + property.Identifier.ValueText);
                }
            }
        }

        return result;
    }

    // public, not static, with a public set or init: what an object initializer of the tag can assign.
    private static bool IsSettable(PropertyDeclarationSyntax property) =>
        property.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))
        && !property.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
        && property.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)) is { Modifiers.Count: 0 };

    /// <summary>
    /// <c>Class.Prop</c> for every property a parent can set on a C# component class: its public instance properties
    /// with a public <c>set</c> or <c>init</c>, its own and those it inherits. Nothing for a class that isn't a component.
    /// </summary>
    public static IEnumerable<string> PropertiesOf(INamedTypeSymbol? type)
    {
        var result = new List<string>();
        if (type is null || !IsComponent(type))
        {
            return result;
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public, SetMethod.DeclaredAccessibility: Accessibility.Public } property)
                {
                    result.Add(type.Name + "." + property.Name);
                }
            }
        }

        return result;
    }

    public static bool IsComponent(INamedTypeSymbol type)
    {
        for (var b = type.BaseType; b is not null; b = b.BaseType)
        {
            if (b.Name == "Component" && b.ContainingNamespace?.ToDisplayString() == "NetWasm.UI")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a template's text mentions <c>@bind-</c>, the only thing that needs components' properties.</summary>
    public static bool BindsProps(string text) => text.IndexOf("@bind-", System.StringComparison.Ordinal) >= 0;

    /// <summary>Tracking names of the generator's steps that say whether, and which, components' properties are read.</summary>
    public const string BindsPropsStep = "BindsProps", ComponentPropsStep = "ComponentProps", LibraryPropsStep = "LibraryProps";

    /// <summary>The tracking name of the step that joins the names of the project's properties that may be <c>[Reactive]</c>.</summary>
    public const string ReactiveNamesStep = "ReactiveNames";

    /// <summary>
    /// <c>@bind</c> on a <c>[Reactive]</c> property the template can't set. It comes with the C# error at the same place,
    /// which only says that the types don't match.
    /// </summary>
    public static readonly DiagnosticDescriptor BindError = new(
        "NWUI006", "Property can't be bound", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <summary>The tracking name of the step that reads the types templates need.</summary>
    public const string BindTypesStep = "BindTypes";

    /// <summary>The tracking name of the step that finds whether a C# edit changed anything a template can see.</summary>
    public const string VisibleCSharpStep = "VisibleCSharp";

    /// <summary>
    /// <c>Class.Prop</c> entries, separated by <c>|</c>, for one class of this project, found by its declaration: those
    /// of <see cref="PropertiesOf(INamedTypeSymbol?)"/> for a component that a tag can create (not abstract, not nested),
    /// nothing otherwise. A string, so that the generator keeps the result while the class's properties don't change.
    /// </summary>
    public static string ClassPropertiesOf(INamedTypeSymbol? type) =>
        type is null || type.IsAbstract || type.ContainingType is not null || type.TypeKind != TypeKind.Class
            ? string.Empty
            : string.Join("|", PropertiesOf(type));

    // Per referenced assembly, its components' properties: a library's symbols are kept across compilations while its
    // reference doesn't change, so a changed reference list reads only the assemblies that changed.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, string> LibraryProperties = new();

    /// <summary>
    /// <c>Class.Prop</c> entries, separated by <c>|</c>, for the public components of the referenced assemblies that
    /// use NetWasm.UI (a library's <c>Dialog</c>, say): see <see cref="PropertiesOf(INamedTypeSymbol?)"/>. The generator
    /// calls it only when the compilation's references change (see <see cref="LibraryReferences"/>).
    /// </summary>
    public static string LibraryPropertiesOf(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var all = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (assembly.Name == "NetWasm.UI" || assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == "NetWasm.UI")))
            {
                var entries = LibraryProperties.GetValue(assembly, static a =>
                {
                    var found = new List<string>();
                    AddComponents(a.GlobalNamespace, found);
                    return string.Join("|", found);
                });
                all.UnionWith(entries.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return string.Join("|", all);
    }

    // A library's components a template can use are its public ones.
    private static void AddComponents(INamespaceSymbol ns, List<string> found)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            if (type.DeclaredAccessibility == Accessibility.Public && type.TypeKind == TypeKind.Class && !type.IsAbstract)
            {
                found.AddRange(PropertiesOf(type));
            }
        }

        foreach (var inner in ns.GetNamespaceMembers())
        {
            AddComponents(inner, found);
        }
    }

    /// <summary>Tracking names of the generator's steps that find the <c>Prop&lt;T&gt;</c> properties.</summary>
    public const string ReactivePropsStep = "ReactiveProps", LibraryReactivePropsStep = "LibraryReactiveProps";

    /// <summary>
    /// Before a <c>Class.Prop</c> entry of a library's component, or of a property a component of the project inherits,
    /// among the project's own. Its tags compiled before the generator knew the property's type, so the emitter keeps
    /// what they could already pass (see <c>TemplateEmitter</c>).
    /// </summary>
    public const string LibraryPropMark = "~";

    /// <summary>Instead of <see cref="LibraryPropMark"/> before an entry of a global alias, which only a tag of that very name means.</summary>
    public const string GlobalAliasMark = "=";

    /// <summary>
    /// Before an entry with a library component's full name, for a property that isn't a <c>Prop&lt;T&gt;</c>, though one
    /// of the project's own components has the same short name and a <c>Prop&lt;T&gt;</c> of that name.
    /// </summary>
    public const string PlainPropMark = "-";

    // Per referenced assembly, its components' properties, kept like LibraryProperties: '+' and the full name
    // (Kit.Bar.Value) for a Prop<T>, '-' and the full name for any other.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, string[]> LibraryReactiveProps = new();

    /// <summary>
    /// <c>Class.Prop</c> entries, separated by <c>|</c>, for the <c>Prop&lt;T&gt;</c> properties of the public components
    /// of the referenced assemblies that use NetWasm.UI, with the class's simple name and with its full name. A name that
    /// is also another component's, which has the property with another type, is left out: a getter wouldn't compile
    /// there. The other properties are in it with the full name only, after <see cref="PlainPropMark"/>. The generator
    /// calls it only when the compilation's references change (see <see cref="LibraryReferences"/>).
    /// </summary>
    public static string LibraryReactivePropsOf(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var all = new SortedSet<string>(System.StringComparer.Ordinal);
        var others = new HashSet<string>(System.StringComparer.Ordinal);
        var plain = new List<string>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (assembly.Name != "NetWasm.UI" && !assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == "NetWasm.UI")))
            {
                continue;
            }

            foreach (var entry in LibraryReactiveProps.GetValue(assembly, static a =>
            {
                var found = new List<string>();
                AddReactiveProps(a.GlobalNamespace, found);
                return found.ToArray();
            }))
            {
                var name = entry.Substring(1);
                ISet<string> names = entry[0] == '-' ? others : all;
                names.Add(name);
                names.Add(ShortPropName(name));
                if (entry[0] == '-' && ShortPropName(name) != name)
                {
                    plain.Add(PlainPropMark + name);
                }
            }
        }

        all.ExceptWith(others);
        all.UnionWith(plain);
        return string.Join("|", all);
    }

    // Bar.Value of Kit.Bar.Value.
    private static string ShortPropName(string name) => name.Substring(name.LastIndexOf('.', name.LastIndexOf('.') - 1) + 1);

    // The public components a template can use, as in AddComponents.
    private static void AddReactiveProps(INamespaceSymbol ns, List<string> found)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            if (type.DeclaredAccessibility != Accessibility.Public || type.TypeKind != TypeKind.Class || type.IsAbstract || !IsComponent(type))
            {
                continue;
            }

            var name = ns.IsGlobalNamespace ? type.Name : ns.ToDisplayString() + "." + type.Name;

            // The most derived declaration of a name is the one a tag sets.
            var seen = new HashSet<string>(System.StringComparer.Ordinal);
            for (var t = type; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers())
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public, SetMethod.DeclaredAccessibility: Accessibility.Public } property
                        && seen.Add(property.Name))
                    {
                        found.Add((IsReactive(property) ? "+" : "-") + name + "." + property.Name);
                    }
                }
            }
        }

        foreach (var inner in ns.GetNamespaceMembers())
        {
            AddReactiveProps(inner, found);
        }
    }

    /// <summary>
    /// For <c>global using Gauge = Kit.Bar</c>: <c>Gauge</c>, a tab, and the names of the component's <c>Prop&lt;T&gt;</c>
    /// properties, separated by <c>|</c>. No properties for an alias of anything else.
    /// </summary>
    public static string AliasReactivePropsOf(UsingDirectiveSyntax alias, SemanticModel model, System.Threading.CancellationToken ct)
    {
        var found = new List<string>();
        if (model.GetSymbolInfo(alias.NamespaceOrType, ct).Symbol is INamedTypeSymbol type && IsComponent(type))
        {
            var seen = new HashSet<string>(System.StringComparer.Ordinal);
            for (var t = type; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers())
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, SetMethod: { } setter } property
                        && model.Compilation.IsSymbolAccessibleWithin(setter, model.Compilation.Assembly)
                        && seen.Add(property.Name) && IsReactive(property))
                    {
                        found.Add(property.Name);
                    }
                }
            }
        }

        return alias.Alias!.Name.Identifier.ValueText + "\t" + string.Join("|", found);
    }

    /// <summary>A type's name as written, without <c>global::</c> and type arguments; empty for one that has no name.</summary>
    public static string TypeName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax q => TypeName(q.Left) + "." + q.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
        SimpleNameSyntax s => s.Identifier.ValueText,
        _ => string.Empty,
    };

    // Per referenced assembly, its components' On… properties by full name (Kit.Bar.OnSelect), kept like
    // LibraryReactiveProps; one that doesn't take code to run has a '-' before it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, string[]> LibraryCallbacks = new();

    /// <summary>
    /// <c>Class.OnName</c> entries, separated by <c>|</c>, for the <c>On…</c> properties of the public components of the
    /// referenced assemblies that take code to run (<see cref="IsCallback"/>), with the class's simple name and with its
    /// full name. A simple name is left out when another library's component of that name has the property with another
    /// type, as in <see cref="LibraryReactivePropsOf"/>. The other <c>On…</c> properties are in it with the full name
    /// only, after <see cref="PlainCallbackMark"/>.
    /// </summary>
    public static string LibraryCallbacksOf(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var all = new SortedSet<string>(System.StringComparer.Ordinal);
        var others = new List<string>();
        var plain = new List<string>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (assembly.Name != "NetWasm.UI" && !assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == "NetWasm.UI")))
            {
                continue;
            }

            foreach (var entry in LibraryCallbacks.GetValue(assembly, static a =>
            {
                var found = new List<string>();
                AddCallbacks(a.GlobalNamespace, found);
                return found.ToArray();
            }))
            {
                if (entry[0] == PlainCallbackMark[0])
                {
                    others.Add(WithoutNamespace(entry.Substring(1)));
                    plain.Add(entry);
                }
                else
                {
                    all.Add(entry);
                    all.Add(WithoutNamespace(entry));
                }
            }
        }

        all.ExceptWith(others);
        all.UnionWith(plain);
        return string.Join("|", all);
    }

    // Bar.OnSelect of Kit.Bar.OnSelect.
    private static string WithoutNamespace(string entry) => entry.Substring(entry.LastIndexOf('.', entry.LastIndexOf('.') - 1) + 1);

    private static void AddCallbacks(INamespaceSymbol ns, List<string> found)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            if (type.DeclaredAccessibility != Accessibility.Public || type.TypeKind != TypeKind.Class || type.IsAbstract || !IsComponent(type))
            {
                continue;
            }

            AddCallbacks(type, found);
        }

        foreach (var inner in ns.GetNamespaceMembers())
        {
            AddCallbacks(inner, found);
        }
    }

    private static void AddCallbacks(INamedTypeSymbol type, List<string> found)
    {
        var name = type.ContainingNamespace is null or { IsGlobalNamespace: true } ? type.Name : type.ContainingNamespace.ToDisplayString() + "." + type.Name;

        // The most derived declaration of a name is the one a tag sets.
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, DeclaredAccessibility: Accessibility.Public } property
                    && IsCallbackName(property.Name) && seen.Add(property.Name))
                {
                    found.Add((IsCallback(property) ? string.Empty : PlainCallbackMark) + name + "." + property.Name);
                }
            }
        }
    }

    /// <summary>
    /// The <c>On…</c> properties of a component of this project by full name, inherited ones included, as in
    /// <see cref="LibraryCallbacksOf"/>: they tell components with the same short name apart. Of a template's code-behind
    /// class too: that it is a component is said in generated code.
    /// </summary>
    public static IEnumerable<string> CallbacksOf(INamedTypeSymbol? type)
    {
        var found = new List<string>();
        if (type is { IsAbstract: false } && (IsComponent(type) || type.BaseType?.SpecialType == SpecialType.System_Object))
        {
            AddCallbacks(type, found);
        }

        return found;
    }

    /// <summary>The same for the component a template declares.</summary>
    public static IEnumerable<string> CallbacksOf(string path, string text, string? rootNamespace, string? projectDir, string? templateBlocks)
    {
        // Most templates declare no On… property and no event.
        if (!text.Contains("@event") && !text.Contains(" On"))
        {
            return System.Array.Empty<string>();
        }

        try
        {
            var file = TemplateParser.Parse(text, templateBlocks);
            var ns = file.Namespace?.Code ?? NamespaceOf(RelativeDirectory(path, projectDir), rootNamespace);
            var prefix = string.IsNullOrEmpty(ns) ? string.Empty : ns + ".";
            var className = SafeIdentifier(FileStem(path));
            var events = new HashSet<string>(EventsOf(file, className), System.StringComparer.Ordinal);
            var found = file.Events.Select(e => prefix + className + ".On" + e.Name.Code).ToList();
            foreach (var property in PropertiesOf(file, className))
            {
                var name = property.Substring(className.Length + 1);
                if (IsCallbackName(name))
                {
                    var isCallback = events.Contains(className + "." + name.Substring(2)) || events.Contains(CallbackMark + property);
                    found.Add((isCallback ? string.Empty : PlainCallbackMark) + prefix + property);
                }
            }

            return found;
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return System.Array.Empty<string>();
        }
    }

    private static bool IsCallbackName(string name) =>
        name.Length > 2 && name.StartsWith("On", System.StringComparison.Ordinal) && char.IsUpper(name[2]);

    // The rule of EventName, for a property of another assembly: a parent there can use only what is public.
    private static bool IsCallback(IPropertySymbol property) =>
        !property.IsStatic && property.DeclaredAccessibility == Accessibility.Public && IsCallbackName(property.Name)
        && property.GetMethod?.DeclaredAccessibility == Accessibility.Public && property.SetMethod?.DeclaredAccessibility == Accessibility.Public
        && property.Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate, Name: "Action" or "Func" } type
        && type.ContainingNamespace?.ToDisplayString() == "System";

    /// <summary>
    /// The project's own events (<paramref name="own"/>) and the entries of <see cref="LibraryCallbacksOf"/>, marked with
    /// <see cref="CallbackMark"/>. A simple name the project itself gives a meaning (<paramref name="names"/>) isn't a
    /// library's, as in <see cref="JoinReactiveProps"/>. Where two of the project's components with one simple name disagree
    /// about a property (<paramref name="project"/>: <see cref="CallbacksOf(INamedTypeSymbol)"/>), only the full names say
    /// which takes code.
    /// </summary>
    public static string JoinEvents(IEnumerable<string> own, string library, IEnumerable<string> names, IEnumerable<string> project)
    {
        var all = new SortedSet<string>(own, System.StringComparer.Ordinal);
        foreach (var same in project.Distinct().GroupBy(static e => WithoutNamespace(e.TrimStart(PlainCallbackMark[0])), System.StringComparer.Ordinal))
        {
            if (same.Any(static e => e[0] == PlainCallbackMark[0]) && same.Any(static e => e[0] != PlainCallbackMark[0]))
            {
                all.Add(PlainCallbackMark + same.Key);
                all.UnionWith(same.Select(static e => e[0] == PlainCallbackMark[0] ? e : CallbackMark + e));
            }
        }

        if (library.Length > 0)
        {
            var taken = new HashSet<string>(names, System.StringComparer.Ordinal);
            foreach (var entry in library.Split('|'))
            {
                if (entry[0] == PlainCallbackMark[0])
                {
                    // Only where the project's component of that short name would say otherwise: the templates are compiled
                    // again when this list changes.
                    var callback = WithoutNamespace(entry);
                    if (all.Contains(CallbackMark + callback) || all.Contains(callback.Remove(callback.IndexOf('.') + 1, "On".Length)))
                    {
                        all.Add(entry);
                    }
                }
                else if (!taken.Contains(entry.Substring(0, entry.LastIndexOf('.'))))
                {
                    all.Add(CallbackMark + entry);
                }
            }
        }

        return string.Join("|", all);
    }

    private static bool IsReactive(IPropertySymbol property) =>
        property.Type is INamedTypeSymbol { Name: "Prop", TypeArguments.Length: 1 } prop
        && prop.ContainingNamespace?.ToDisplayString() == "NetWasm.UI";

    /// <summary>
    /// What <see cref="JoinReactiveProps"/> needs about one class of this project to find the <c>Prop&lt;T&gt;</c>
    /// properties it inherits: <c>Class, base, properties</c>, separated by tabs. The properties are separated by
    /// <c>|</c>, with a <c>-</c> before one that isn't a <c>Prop&lt;T&gt;</c>; those the class declares as
    /// <c>Prop&lt;T&gt;</c> itself are found from their syntax and left out. The base is empty for a component. The
    /// compilation doesn't hold the classes generated from templates, so a class that isn't a component as far as it
    /// shows gives the name its base classes end with, which may be a template's. Null for a class with nothing to tell.
    /// </summary>
    public static string? ClassReactivePropsOf(INamedTypeSymbol? type, Compilation compilation)
    {
        if (type is null || type.IsAbstract || type.TypeKind != TypeKind.Class)
        {
            return null;
        }

        var root = string.Empty;
        if (!IsComponent(type))
        {
            var last = type;
            while (last.BaseType is { SpecialType: not SpecialType.System_Object } b)
            {
                last = b;
            }

            if (SymbolEqualityComparer.Default.Equals(last, type))
            {
                return null;
            }

            root = last.Name;
        }

        // The most derived declaration of a name is the one a tag sets.
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        var found = new List<string>();
        for (var t = type; t is not null && !(t.Name == "Component" && t.ContainingNamespace?.ToDisplayString() == "NetWasm.UI"); t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, SetMethod: { } setter } property
                    && compilation.IsSymbolAccessibleWithin(setter, compilation.Assembly)
                    && seen.Add(property.Name))
                {
                    if (!IsReactive(property))
                    {
                        found.Add("-" + property.Name);
                    }
                    else if (!SymbolEqualityComparer.Default.Equals(t, type))
                    {
                        found.Add(property.Name);
                    }
                    else if (root.Length > 0)
                    {
                        // Hides a template's property of that name.
                        found.Add("+" + property.Name);
                    }
                }
            }
        }

        return root.Length == 0 && found.Count == 0 ? null : type.Name + "\t" + root + "\t" + string.Join("|", found);
    }

    // The entries of the properties this project's classes inherit. As for libraries, classes of the same name that
    // disagree on a property leave it out, and a template or global alias of the name wins over them. The names of the
    // components found are added to 'names'.
    private static void AddInheritedReactiveProps(SortedSet<string> all, IReadOnlyCollection<string> templateProps, IEnumerable<string> inherited, HashSet<string> templates, HashSet<string> aliases, HashSet<string> names)
    {
        var found = new HashSet<string>(System.StringComparer.Ordinal);
        var others = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var row in inherited)
        {
            var parts = row.Split('\t');
            string name = parts[0], root = parts[1];
            if (root.Length > 0 && !templates.Contains(root))
            {
                continue;
            }

            names.Add(name);
            if (templates.Contains(name) || aliases.Contains(name))
            {
                continue;
            }

            var own = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var property in parts[2].Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var prop = property.TrimStart('-', '+');
                own.Add(prop);
                if (property[0] != '+')
                {
                    (property[0] == '-' ? others : found).Add(name + "." + prop);
                }
            }

            if (root.Length > 0)
            {
                foreach (var entry in templateProps)
                {
                    var dot = entry.IndexOf('.');
                    if (dot == root.Length && entry.StartsWith(root, System.StringComparison.Ordinal) && !own.Contains(entry.Substring(dot + 1)))
                    {
                        found.Add(name + entry.Substring(dot));
                    }
                }
            }
        }

        found.ExceptWith(others);
        found.ExceptWith(all);
        all.UnionWith(found.Select(static e => LibraryPropMark + e));
    }

    /// <summary>
    /// The <c>Prop&lt;T&gt;</c> properties a template can set: those the project's templates and classes declare
    /// (<paramref name="templateProps"/>, <paramref name="classProps"/>), and, marked with <see cref="LibraryPropMark"/>,
    /// those its classes inherit (<paramref name="inherited"/>, see <see cref="ClassReactivePropsOf"/>) and those of
    /// <see cref="LibraryReactivePropsOf"/>. A simple name the project itself gives a meaning isn't a
    /// library's: its templates (<paramref name="templates"/>), components (<paramref name="components"/>) and global
    /// aliases, which have the properties of the component they name (<paramref name="aliases"/>, see
    /// <see cref="AliasReactivePropsOf"/>).
    /// </summary>
    public static string JoinReactiveProps(IReadOnlyCollection<string> templateProps, IEnumerable<string> classProps, IReadOnlyCollection<string> inherited, string library, IEnumerable<string> templates, IEnumerable<string> components, IReadOnlyCollection<string> aliases)
    {
        var all = new SortedSet<string>(templateProps, System.StringComparer.Ordinal);
        all.UnionWith(classProps);
        if (inherited.Count > 0 || library.Length > 0 || aliases.Count > 0)
        {
            var templateNames = new HashSet<string>(templates, System.StringComparer.Ordinal);
            var aliasNames = new HashSet<string>(aliases.Select(GenericName), System.StringComparer.Ordinal);
            var names = new HashSet<string>(components, System.StringComparer.Ordinal);
            names.UnionWith(templateNames);
            AddInheritedReactiveProps(all, templateProps, inherited, templateNames, aliasNames, names);
            foreach (var alias in aliases)
            {
                // Beside a component of the project with that name, which of the two a tag means depends on the
                // namespaces: the alias then adds nothing, and the value is passed once.
                var tab = alias.IndexOf('\t');
                if (names.Add(alias.Substring(0, tab)))
                {
                    all.UnionWith(alias.Substring(tab + 1).Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries)
                        .Select(prop => GlobalAliasMark + alias.Substring(0, tab) + "." + prop));
                }
            }

            if (library.Length == 0)
            {
                return string.Join("|", all);
            }

            foreach (var entry in library.Split('|'))
            {
                if (entry[0] == PlainPropMark[0])
                {
                    // Only where the project's component of that short name would say otherwise: the templates are compiled
                    // again when this list changes.
                    var prop = ShortPropName(entry);
                    if (all.Contains(prop) || all.Contains(LibraryPropMark + prop))
                    {
                        all.Add(entry);
                    }
                }
                else if (!names.Contains(entry.Substring(0, entry.LastIndexOf('.'))))
                {
                    all.Add(LibraryPropMark + entry);
                }
            }
        }

        return string.Join("|", all);
    }

    /// <summary>Tracking names of the generator's steps that find the components' events.</summary>
    public const string EventsStep = "Events", LibraryCallbacksStep = "LibraryCallbacks";

    /// <summary>Tracking names of the generator's steps that find the <c>[SlotText]</c> properties.</summary>
    public const string TextSlotsStep = "TextSlots", LibraryTextSlotsStep = "LibraryTextSlots";

    /// <summary>The attribute that marks a slot property whose <c>Slot.Text</c> its component reads.</summary>
    public const string SlotTextAttribute = "NetWasm.UI.SlotTextAttribute";

    private static bool IsTextSlot(IPropertySymbol property)
    {
        foreach (var a in property.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() == SlotTextAttribute)
            {
                return true;
            }
        }

        return false;
    }

    // Per referenced assembly, its [SlotText] properties, kept like LibraryProperties.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, string> LibraryTextSlots = new();

    /// <summary>
    /// <c>Class.Prop</c> entries, separated by <c>|</c>, for the <c>[SlotText]</c> properties of the public components
    /// of the referenced assemblies that use NetWasm.UI (a <c>SelectItem</c>'s <c>ChildContent</c>). The generator calls
    /// it only when the compilation's references change (see <see cref="LibraryReferences"/>).
    /// </summary>
    public static string LibraryTextSlotsOf(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var all = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (assembly.Name == "NetWasm.UI" || assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == "NetWasm.UI")))
            {
                var entries = LibraryTextSlots.GetValue(assembly, static a =>
                {
                    var found = new List<string>();
                    AddTextSlots(a.GlobalNamespace, found);
                    return string.Join("|", found);
                });
                all.UnionWith(entries.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return string.Join("|", all);
    }

    // The public components a template can use, as in AddComponents; a marked property a component inherits counts
    // for the component itself, since the tag names the component.
    private static void AddTextSlots(INamespaceSymbol ns, List<string> found)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            if (type.DeclaredAccessibility == Accessibility.Public && type.TypeKind == TypeKind.Class && !type.IsAbstract)
            {
                AddTextSlots(type, found);
            }
        }

        foreach (var inner in ns.GetNamespaceMembers())
        {
            AddTextSlots(inner, found);
        }
    }

    private static void AddTextSlots(INamedTypeSymbol type, List<string> found)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false } property && IsTextSlot(property))
                {
                    found.Add(type.Name + "." + property.Name);
                }
            }
        }
    }

    /// <summary>
    /// <c>Class.Prop</c> entries, separated by <c>|</c>, for the <c>[SlotText]</c> properties of one class of this
    /// project, its own and inherited ones; empty for a class a tag can't create (abstract, nested).
    /// </summary>
    public static string ClassTextSlotsOf(INamedTypeSymbol? type)
    {
        if (type is null || type.IsAbstract || type.ContainingType is not null || type.TypeKind != TypeKind.Class)
        {
            return string.Empty;
        }

        var found = new List<string>();
        AddTextSlots(type, found);
        return string.Join("|", found);
    }

    /// <summary>Tracking names of the generator's steps that find the generic components.</summary>
    public const string GenericsStep = "Generics", LibraryGenericsStep = "LibraryGenerics";

    // Per referenced assembly, its public components, kept like LibraryProperties: a line per component, which is only
    // the name for one without type parameters.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, string[]> LibraryComponents = new();

    /// <summary>
    /// The public generic components of the referenced assemblies that use NetWasm.UI, a line each (see
    /// <see cref="GenericComponent.Serialize"/>). The generator calls it only when the compilation's references change
    /// (see <see cref="LibraryReferences"/>).
    /// </summary>
    public static string LibraryGenericsOf(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var plain = new HashSet<string>(System.StringComparer.Ordinal);
        var generics = new SortedDictionary<string, List<string>>(System.StringComparer.Ordinal);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (assembly.Name != "NetWasm.UI" && !assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == "NetWasm.UI")))
            {
                continue;
            }

            foreach (var line in LibraryComponents.GetValue(assembly, static a =>
            {
                var found = new List<string>();
                AddGenerics(a.GlobalNamespace, found);
                return found.ToArray();
            }))
            {
                var end = line.IndexOf('\t');
                if (end < 0)
                {
                    plain.Add(line);
                    continue;
                }

                var name = line.Substring(0, end);
                if (!generics.TryGetValue(name, out var same))
                {
                    generics[name] = same = new List<string>();
                }

                same.Add(line);
            }
        }

        var all = new List<string>();
        foreach (var entry in generics)
        {
            var known = GenericComponent.ParseAll(string.Join("\n", entry.Value));
            if (!known.TryGetValue(entry.Key, out var g))
            {
                // Different type parameters: which one a tag means is left to the C# compiler.
                continue;
            }

            if (entry.Value.Count > 1)
            {
                // Different components with the same type parameters. A tag that gives them works for each, but what
                // to infer them from isn't known.
                g = new GenericComponent(g.Name, g.TypeParams) { CanInfer = true };
            }

            g.SharesName = plain.Contains(entry.Key);
            all.Add(g.Serialize());
        }

        return string.Join("\n", all);
    }

    private static void AddGenerics(INamespaceSymbol ns, List<string> found)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            // Not Lazy: as a tag it is the built-in view, or what an alias names (see LazyName).
            if (type.DeclaredAccessibility == Accessibility.Public && type.TypeKind == TypeKind.Class && !type.IsAbstract && type.Name != "Lazy" && IsComponent(type))
            {
                found.Add(type.TypeParameters.Length == 0 ? type.Name : GenericComponent.FromSymbol(type).Serialize());
            }
        }

        foreach (var inner in ns.GetNamespaceMembers())
        {
            AddGenerics(inner, found);
        }
    }

    /// <summary>
    /// The generic components a template can use: the project's own (<paramref name="own"/>), and those of
    /// <see cref="LibraryGenericsOf"/>. The project's component wins over a library's with the same name;
    /// <paramref name="plain"/> are the names of the project's components without type parameters and its global aliases.
    /// </summary>
    public static string JoinGenerics(IEnumerable<string?> own, string library, IEnumerable<string?> plain)
    {
        var all = new SortedSet<string>(own.Where(static g => g is not null)!, System.StringComparer.Ordinal);
        if (library.Length > 0)
        {
            var generic = new HashSet<string>(all.Select(static g => g.Substring(0, g.IndexOf('\t'))), System.StringComparer.Ordinal);
            var names = new HashSet<string>(plain.Where(static n => n is not null)!, System.StringComparer.Ordinal);
            foreach (var g in GenericComponent.ParseAll(library).Values)
            {
                if (!generic.Contains(g.Name))
                {
                    g.SharesName |= names.Contains(g.Name);
                    all.Add(g.Serialize());
                }
            }
        }

        return string.Join("\n", all);
    }

    /// <summary>The name of a <see cref="GenericComponentOf(INamedTypeSymbol?)"/> or <see cref="AliasReactivePropsOf"/> entry.</summary>
    public static string GenericName(string generic) => generic.Substring(0, generic.IndexOf('\t'));

    /// <summary>The name of a component class without type parameters; null for any other class.</summary>
    public static string? PlainComponentOf(INamedTypeSymbol? type) =>
        type is not null && type.TypeParameters.Length == 0 && IsComponent(type) ? type.Name : null;

    /// <summary>The class name of a template without <c>@typeparam</c>, given its <see cref="GenericComponentOf(string, string, string)"/>.</summary>
    public static string? PlainComponentOf(string path, string? generic) =>
        generic is null ? SafeIdentifier(FileStem(path)) : null;

    /// <summary><c>Class.Prop</c> for every <c>@prop</c> and every <c>Prop&lt;T&gt;</c> property in <c>@code</c> of a template.</summary>
    public static IEnumerable<string> PropsOf(string path, string text, string? templateBlocks = null)
    {
        TemplateFile file;
        try
        {
            file = TemplateParser.Parse(text, templateBlocks);
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
            return System.Array.Empty<string>();
        }

        return PropsOf(file, SafeIdentifier(FileStem(path)));
    }

    private static List<string> PropsOf(TemplateFile file, string className)
    {
        var result = new List<string>();
        foreach (var p in file.Props)
        {
            result.Add(className + "." + p.Name.Code);
        }

        foreach (var block in file.CodeBlocks)
        {
            var tree = CSharpSyntaxTree.ParseText("class __C {" + block.Code + "\n}");
            foreach (var member in tree.GetRoot().DescendantNodes())
            {
                if (member is PropertyDeclarationSyntax { Parent: ClassDeclarationSyntax { Identifier.ValueText: "__C" } } prop && IsPropType(prop.Type))
                {
                    result.Add(className + "." + prop.Identifier.ValueText);
                }
            }
        }

        return result;
    }

    /// <summary><c>Prop&lt;T&gt;</c>, optionally qualified (<c>NetWasm.UI.Prop&lt;T&gt;</c>, <c>global::…</c>).</summary>
    public static bool IsPropType(TypeSyntax type)
    {
        var name = type switch
        {
            QualifiedNameSyntax q => q.Right,
            AliasQualifiedNameSyntax a => a.Name,
            _ => type,
        };
        return name is GenericNameSyntax { Identifier.ValueText: "Prop", TypeArgumentList.Arguments.Count: 1 };
    }

    public static Diagnostic ToDiagnostic(CompiledTemplate t) => ToDiagnostic(t, t.Diagnostic!);

    public static Diagnostic ToDiagnostic(CompiledTemplate t, TemplateDiagnostic d)
    {
        var descriptor = d.Id switch
        {
            "NWUI002" => StructureError,
            "NWUI003" => UnsupportedError,
            "NWUI004" => UndeclaredEventWarning,
            "NWUI006" => BindError,
            // The @code forms of the C# generators' diagnostics keep their ids (TemplateReactive).
            "NWUI021" => ReactiveClassGenerator.MutableCollection,
            "NWUI024" => ComputedGenerator.ComputedError,
            "NWUI025" => EffectMethodCheck.EffectError,
            _ => ParseError,
        };
        return Diagnostic.Create(descriptor, Location.Create(t.Path, d.Span, d.Lines), d.Message);
    }

    private static string RelativeDirectory(string path, string? projectDir)
    {
        if (string.IsNullOrEmpty(projectDir))
        {
            return string.Empty;
        }

        // Paths are compared as strings with either separator so that the result does not depend
        // on the OS the generator runs on.
        var file = path.Replace('\\', '/');
        var root = projectDir!.Replace('\\', '/').TrimEnd('/');
        var cut = file.LastIndexOf('/');
        var dir = cut < 0 ? string.Empty : file.Substring(0, cut);
        if (dir.StartsWith(root, System.StringComparison.OrdinalIgnoreCase) && (dir.Length == root.Length || dir[root.Length] == '/'))
        {
            return dir.Substring(root.Length).Trim('/');
        }

        if (Path.IsPathRooted(path) && Path.IsPathRooted(projectDir))
        {
            return string.Empty;
        }

        var fullDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        var fullRoot = Path.GetFullPath(projectDir).TrimEnd('\\', '/');
        if (!fullDir.StartsWith(fullRoot, System.StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return fullDir.Substring(fullRoot.Length).Trim('\\', '/');
    }

    private static string FileStem(string path)
    {
        var start = System.Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
        var name = path.Substring(start);
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name.Substring(0, dot) : name;
    }

    private static string SafeIdentifier(string name)
    {
        var b = new StringBuilder();
        foreach (var c in name)
        {
            b.Append(CSharpScanner.IsIdentPart(c) ? c : '_');
        }

        if (b.Length == 0 || !CSharpScanner.IsIdentStart(b[0]))
        {
            b.Insert(0, '_');
        }

        var s = b.ToString();
        return SyntaxFacts.GetKeywordKind(s) != SyntaxKind.None ? "@" + s : s;
    }

    private static string Sanitize(string hint)
    {
        var b = new StringBuilder();
        foreach (var c in hint)
        {
            b.Append(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
        }

        return b.ToString();
    }
}

/// <summary>Compiles every <c>*.nwui</c> AdditionalFile into a <c>Component</c> partial class.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class TemplateGenerator : IIncrementalGenerator
{
    /// <summary>The tracking name of the step that declares each template's class for the typing pass.</summary>
    internal const string ComponentStubsStep = "NetWasmUI.ComponentStubs";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var options = context.AnalyzerConfigOptionsProvider.Select(static (p, _) =>
        {
            p.GlobalOptions.TryGetValue("build_property.RootNamespace", out var ns);
            p.GlobalOptions.TryGetValue("build_property.ProjectDir", out var dir);

            // <NetWasmUIModelBinding>true</NetWasmUIModelBinding>: @bind takes any assignable expression and picks its
            // binder from the element and the value's type, with @bind: options. Off by default for now.
            p.GlobalOptions.TryGetValue("build_property.NetWasmUIModelBinding", out var modelBinding);
            return (Namespace: ns, ProjectDir: dir, ModelBinding: string.Equals(modelBinding, "true", System.StringComparison.OrdinalIgnoreCase));
        });

        // <NetWasmUITemplateBlocks>: tags of top-level blocks that packages own (a styles package lists 'style'). A
        // listed block beside the root element is left out of the component; unset, such a block is NWUI002 as before.
        var templateBlocks = context.AnalyzerConfigOptionsProvider.Select(static (p, _) =>
        {
            // NetWasm.UI.targets passes NetWasmUITemplateBlocks as _NetWasmUITemplateBlocks, with ',' for ';' (which starts a
            // comment in the .editorconfig the compiler reads). A project that makes the property itself visible works too.
            p.GlobalOptions.TryGetValue("build_property._NetWasmUITemplateBlocks", out var passed);
            p.GlobalOptions.TryGetValue("build_property.NetWasmUITemplateBlocks", out var blocks);
            var tags = TemplateParser.BlockTags(passed + "," + blocks);
            return tags is null ? null : string.Join(";", new SortedSet<string>(tags, System.StringComparer.Ordinal));
        });

        // NwUiElementAttributes metadata on a .nwui AdditionalFile (CompilerVisibleItemMetadata): attributes packages put on
        // every element of that template, each package adding its own. Unset or blank, the template compiles as before.
        var sources = context.AdditionalTextsProvider
            .Where(static t => t.Path.EndsWith(".nwui", System.StringComparison.OrdinalIgnoreCase))
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, ct) =>
            {
                pair.Right.GetOptions(pair.Left).TryGetValue("build_metadata.AdditionalFiles.NwUiElementAttributes", out var attribute);
                return (pair.Left.Path, Text: pair.Left.GetText(ct)?.ToString() ?? string.Empty, Attribute: string.IsNullOrWhiteSpace(attribute) ? null : attribute!.Trim());
            })
            .Combine(templateBlocks)
            .Select(static (pair, _) => (pair.Left.Path, pair.Left.Text, pair.Left.Attribute, Blocks: pair.Right));

        // Which component props are Prop<T> (from .nwui files, hand-written C# components and, below, libraries):
        // parents pass those as getters. Kept as one sorted string so the pipeline can compare it cheaply.
        var templateProps = sources.SelectMany(static (t, _) => TemplateCompiler.PropsOf(t.Path, t.Text, t.Blocks)).Collect();
        var csharpProps = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is PropertyDeclarationSyntax { Parent: ClassDeclarationSyntax } p && TemplateCompiler.IsPropType(p.Type),
                static (ctx, _) => ((ClassDeclarationSyntax)ctx.Node.Parent!).Identifier.ValueText + "." + ((PropertyDeclarationSyntax)ctx.Node).Identifier.ValueText)
            .Collect();
        // Components without a parameterless constructor: a component tag fills the parameters with Inject<T>().
        var constructors = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && (c.ParameterList is not null || c.Members.Any(m => m is ConstructorDeclarationSyntax)),
                static (ctx, ct) => TemplateCompiler.InjectedConstructorOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .Where(static c => c is not null)
            .Collect()
            .Select(static (all, _) => string.Join("\n", new SortedSet<string>(all!, System.StringComparer.Ordinal)));

        // Generic components: a tag gives their type arguments as TItem="Type".
        // The names of the components without type parameters tell a tag of theirs from one of a library's generic
        // component with the same name.
        var templateGenerics = sources.Select(static (t, _) =>
        {
            var generic = TemplateCompiler.GenericComponentOf(t.Path, t.Text, t.Blocks);
            return (Generic: generic, Plain: TemplateCompiler.PlainComponentOf(t.Path, generic));
        }).Collect();
        var csharpGenerics = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { TypeParameterList: not null },
                static (ctx, ct) => TemplateCompiler.GenericComponentOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .Collect();
        var csharpPlain = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { TypeParameterList: null, BaseList: not null },
                static (ctx, ct) => TemplateCompiler.PlainComponentOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .Where(static n => n is not null)
            .Collect();
        var globalAliases = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is UsingDirectiveSyntax { Alias: not null, GlobalKeyword.RawKind: (int)SyntaxKind.GlobalKeyword },
                static (ctx, ct) => TemplateCompiler.AliasReactivePropsOf((UsingDirectiveSyntax)ctx.Node, ctx.SemanticModel, ct))
            .Collect();
        var libraryGenerics = context.CompilationProvider
            .Select(static (c, _) => new LibraryReferences(c))
            .Select(static (r, ct) => r.Generics(ct))
            .WithTrackingName(TemplateCompiler.LibraryGenericsStep);
        var generics = templateGenerics.Combine(csharpGenerics).Combine(csharpPlain.Combine(globalAliases)).Combine(libraryGenerics)
            .Select(static (p, _) => TemplateCompiler.JoinGenerics(
                p.Left.Left.Left.Select(static t => t.Generic).Concat(p.Left.Left.Right),
                p.Right,
                p.Left.Left.Left.Select(static t => t.Plain).Concat(p.Left.Right.Left).Concat(p.Left.Right.Right.Select(static a => TemplateCompiler.GenericName(a)))))
            .WithTrackingName(TemplateCompiler.GenericsStep);

        // Libraries' Prop<T> properties are read again only when the references change.
        var libraryReactiveProps = context.CompilationProvider
            .Select(static (c, _) => new LibraryReferences(c))
            .Select(static (r, ct) => r.ReactiveProps(ct))
            .WithTrackingName(TemplateCompiler.LibraryReactivePropsStep);

        // ... and those a class inherits, which the property scan above files under the base class only. One class at a
        // time, as for inherited events below, so an edit elsewhere leaves the joined set as it was.
        var inheritedProps = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (ctx, ct) => TemplateCompiler.ClassReactivePropsOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct), ctx.SemanticModel.Compilation))
            .Where(static p => p is not null)
            .Select(static (p, _) => p!)
            .Collect();
        var reactiveProps = templateProps.Combine(csharpProps).Combine(inheritedProps).Combine(libraryReactiveProps)
            .Combine(templateGenerics.Combine(csharpGenerics).Combine(csharpPlain).Combine(globalAliases))
            .Select(static (p, _) => TemplateCompiler.JoinReactiveProps(
                p.Left.Left.Left.Left,
                p.Left.Left.Left.Right,
                p.Left.Left.Right,
                p.Left.Right,
                p.Right.Left.Left.Left.Select(static t => t.Plain ?? TemplateCompiler.GenericName(t.Generic!)),
                p.Right.Left.Left.Right.Where(static g => g is not null).Select(static g => TemplateCompiler.GenericName(g!)).Concat(p.Right.Left.Right.Select(static n => n!)),
                p.Right.Right))
            .WithTrackingName(TemplateCompiler.ReactivePropsStep);

        // Declared component events: '@event' in templates and On… delegate properties of C# classes. A parent's
        // '@onchoose' then sets the property OnChoose instead of listening for a DOM event.
        var templateEvents = sources.SelectMany(static (t, _) => TemplateCompiler.EventsOf(t.Path, t.Text, t.Blocks)).Collect();
        var csharpEvents = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is PropertyDeclarationSyntax { Parent: ClassDeclarationSyntax } p && p.Identifier.ValueText.StartsWith("On", System.StringComparison.Ordinal),
                static (ctx, _) => TemplateCompiler.EventEntryOf((PropertyDeclarationSyntax)ctx.Node))
            .Where(static e => e is not null)
            .Collect();

        // ... and those a class inherits from a base class of this project ('class Chooser : ChooserBase'), which the
        // property scan above files under the base class only.
        var inheritedEvents = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (ctx, ct) => TemplateCompiler.InheritedEventsOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct), ct))
            .SelectMany(static (e, _) => e)
            .Collect();

        // Code-behind classes with a member 'e', which that name means in their template's handlers (OnKey(e, post)).
        var membersE = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && c.Modifiers.Any(static m => m.IsKind(SyntaxKind.PartialKeyword)),
                static (ctx, ct) => TemplateCompiler.MemberEOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .Where(static e => e is not null)
            .Collect();

        // ... and what else gives a template that name: 'global using static', a type called 'e', and the template's own
        // '@using static', whose type is looked up only when a template has one.
        var everywhereE = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => TemplateCompiler.MayBeEverywhereE(node),
                static (ctx, ct) => TemplateCompiler.IsEverywhereE(ctx.Node, ctx.SemanticModel, ct))
            .Where(static e => e)
            .Collect();
        var staticE = sources.SelectMany(static (t, _) => TemplateCompiler.StaticUsingsOf(t.Text, t.Blocks)).Collect()
            .Select(static (all, _) => string.Join("|", new SortedSet<string>(all, System.StringComparer.Ordinal)))
            .Combine(context.CompilationProvider)
            .Select(static (p, _) => TemplateCompiler.StaticEntriesOf(p.Left, p.Right));
        var ownE = membersE.Combine(everywhereE).Combine(staticE)
            .Select(static (p, _) => string.Join("|", p.Left.Left.Select(static e => e!)
                .Concat(p.Left.Right.IsEmpty ? System.Array.Empty<string>() : new[] { TemplateCompiler.EverywhereE })
                .Concat(p.Right.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries))));

        // The On… properties of the project's components by full name, which tell two with one short name apart.
        var csharpCallbacks = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && (c.BaseList is not null || c.Modifiers.Any(static m => m.IsKind(SyntaxKind.PartialKeyword))),
                static (ctx, ct) => TemplateCompiler.CallbacksOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .SelectMany(static (e, _) => e)
            .Collect();
        var templateCallbacks = sources.Combine(options)
            .SelectMany(static (p, _) => TemplateCompiler.CallbacksOf(p.Left.Path, p.Left.Text, p.Right.Namespace, p.Right.ProjectDir, p.Left.Blocks))
            .Collect();

        // Libraries' On… delegate properties, which take code to run too (OnSelect="@Go(item)"): read again only when the
        // references change.
        var libraryCallbacks = context.CompilationProvider
            .Select(static (c, _) => new LibraryReferences(c))
            .Select(static (r, ct) => r.Callbacks(ct))
            .WithTrackingName(TemplateCompiler.LibraryCallbacksStep);
        var events = templateEvents.Combine(csharpEvents).Combine(inheritedEvents.Combine(ownE)).Combine(libraryCallbacks.Combine(csharpCallbacks.Combine(templateCallbacks)))
            .Combine(templateGenerics.Combine(csharpGenerics).Combine(csharpPlain).Combine(globalAliases))
            .Select(static (p, _) => TemplateCompiler.JoinEvents(
                p.Left.Left.Left.Left.Concat(p.Left.Left.Left.Right.Select(static e => e!)).Concat(p.Left.Left.Right.Left)
                    .Concat(p.Left.Left.Right.Right.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries)),
                p.Left.Right.Left,
                p.Right.Left.Left.Left.Select(static t => t.Plain ?? TemplateCompiler.GenericName(t.Generic!))
                    .Concat(p.Right.Left.Left.Right.Where(static g => g is not null).Select(static g => TemplateCompiler.GenericName(g!)))
                    .Concat(p.Right.Left.Right.Select(static n => n!))
                    .Concat(p.Right.Right.Select(static a => TemplateCompiler.GenericName(a))),
                p.Left.Right.Right.Left.Concat(p.Left.Right.Right.Right)))
            .WithTrackingName(TemplateCompiler.EventsStep);

        // The properties a parent can set on each component, so that @bind-open finds Open: those templates declare,
        // those of this project's C# components (inherited ones included), and those of referenced libraries' components.
        // Only @bind- needs them, so while no template mentions it (a cheap text check), no template or library is read
        // for them and every template gets the same empty set.
        var bindsProps = sources.Select(static (t, _) => TemplateCompiler.BindsProps(t.Text)).Collect()
            .Select(static (all, _) => all.Contains(true))
            .WithTrackingName(TemplateCompiler.BindsPropsStep);
        var templateProperties = sources.Combine(bindsProps)
            .SelectMany(static (p, _) => p.Right ? TemplateCompiler.PropertiesOf(p.Left.Path, p.Left.Text, p.Left.Blocks) : System.Array.Empty<string>())
            .Collect();

        // This project's C# components, one class at a time as for inherited events: an edit elsewhere gives each class
        // the same string, so the set below stays cached.
        var csharpProperties = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (ctx, ct) => TemplateCompiler.ClassPropertiesOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .Where(static p => p.Length > 0)
            .Collect();

        // Referenced libraries' components: read again only when the references change, not on every edit.
        var libraryProperties = context.CompilationProvider.Combine(bindsProps)
            .Select(static (p, _) => p.Right ? new LibraryReferences(p.Left) : LibraryReferences.None)
            .Select(static (r, ct) => r.Properties(ct))
            .WithTrackingName(TemplateCompiler.LibraryPropsStep);

        var properties = templateProperties.Combine(csharpProperties).Combine(libraryProperties).Combine(bindsProps).Select(static (p, _) =>
        {
            if (!p.Right)
            {
                return string.Empty;
            }

            var all = new SortedSet<string>(p.Left.Left.Left, System.StringComparer.Ordinal);
            foreach (var entries in p.Left.Left.Right.Append(p.Left.Right))
            {
                all.UnionWith(entries.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries));
            }

            return string.Join("|", all);
        }).WithTrackingName(TemplateCompiler.ComponentPropsStep);

        // Slot properties marked [SlotText], whose component reads Slot.Text: content that is only text goes to them as
        // Slot(string). This project's classes one at a time, as for inherited events, and referenced libraries' read
        // again only when the references change. Without any, every template compiles as before.
        var csharpTextSlots = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (ctx, ct) => TemplateCompiler.ClassTextSlotsOf(ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct)))
            .Where(static p => p.Length > 0)
            .Collect();
        var libraryTextSlots = context.CompilationProvider
            .Select(static (c, _) => new LibraryReferences(c))
            .Select(static (r, ct) => r.TextSlots(ct))
            .WithTrackingName(TemplateCompiler.LibraryTextSlotsStep);
        var textSlots = csharpTextSlots.Combine(libraryTextSlots).Select(static (p, _) =>
        {
            var all = new SortedSet<string>(System.StringComparer.Ordinal);
            foreach (var entries in p.Left.Append(p.Right))
            {
                all.UnionWith(entries.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries));
            }

            return string.Join("|", all);
        }).WithTrackingName(TemplateCompiler.TextSlotsStep);

        // What the plain name Lazy can mean in a template, so that <Lazy piece="…"> makes a component of that name only
        // where the generated 'new Lazy' would (see LazyName). Source types and global aliases of that name one at a time;
        // libraries are read again only when the references change.
        var templateLazy = sources.Combine(options)
            .Select(static (p, _) => TemplateCompiler.LazyComponentOf(p.Left.Path, p.Left.Text, p.Right.Namespace, p.Right.ProjectDir, p.Left.Blocks))
            .Where(static e => e is not null)
            .Collect();
        var csharpLazy = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => LazyName.IsDeclaration(node),
                static (ctx, ct) => LazyName.EntryOf(ctx.Node, ctx.SemanticModel, ct))
            .Where(static e => e is not null)
            .Collect();
        var libraryLazy = context.CompilationProvider
            .Select(static (c, _) => new LibraryReferences(c))
            .Select(static (r, ct) => r.LazyTypes(ct))
            .WithTrackingName(LazyName.LibraryStep);
        var lazyTypes = templateLazy.Combine(csharpLazy).Combine(libraryLazy)
            .Select(static (p, _) => LazyName.Join(p.Left.Left.Concat(p.Left.Right).Append(p.Right)))
            .WithTrackingName(LazyName.Step);

        // The names of this project's properties that may be [Reactive]: a template that binds one (@bind="item.Done") reads
        // the compilation to find whether it does, and binds the signal behind it (see ReactiveBinds). Only @bind needs
        // them, so while no template has one, and with model binding on, every template gets the same empty set.
        var reactiveBinds = sources.Combine(options).Select(static (p, _) => !p.Right.ModelBinding && ReactiveBinds.MayBind(p.Left.Text)).Collect()
            .Select(static (all, _) => all.Contains(true));
        var templateReactive = sources.Combine(reactiveBinds)
            .SelectMany(static (p, _) => p.Right ? ReactiveBinds.NamesOf(p.Left.Text, p.Left.Blocks) : System.Array.Empty<string>())
            .Collect();
        var csharpReactive = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => ReactiveBinds.NameOf(node) is not null,
                static (ctx, _) => ReactiveBinds.NameOf(ctx.Node)!)
            .Collect();
        var reactiveNames = templateReactive.Combine(csharpReactive).Combine(reactiveBinds)
            .Select(static (p, _) => p.Right ? string.Join("|", new SortedSet<string>(p.Left.Left.Concat(p.Left.Right), System.StringComparer.Ordinal)) : string.Empty)
            .WithTrackingName(TemplateCompiler.ReactiveNamesStep);

        // One bool per template, so that a new reactive property compiles only the templates that bind its name again.
        var bindSources = sources.Combine(reactiveNames)
            .Select(static (p, _) => (Source: p.Left, BindsReactive: ReactiveBinds.NeedsTypes(p.Left.Text, p.Left.Blocks, p.Right)));

        // An app's own attributes named Effect or Watch, looked up only for the namespaces of templates that may use them.
        var ownEffects = sources.Combine(options)
            .Select(static (p, _) => TemplateCompiler.EffectScopeOf(p.Left.Path, p.Left.Text, p.Right.Namespace, p.Right.ProjectDir, p.Left.Blocks))
            .Where(static n => n is not null)
            .Collect()
            .Select(static (all, _) => all.IsEmpty ? null : string.Join("|", new SortedSet<string>(all.Select(static n => n!), System.StringComparer.Ordinal)))
            .Combine(context.CompilationProvider)
            .Select(static (p, ct) => p.Left is null ? string.Empty : EffectNames.OwnOf(p.Left, p.Right, ct));
        var symbols = context.ParseOptionsProvider.Select(static (o, _) => string.Join(";", o.PreprocessorSymbolNames));

        var inputs = bindSources
            .Combine(options)
            .Combine(reactiveProps)
            .Combine(constructors)
            .Combine(generics)
            .Combine(events)
            .Combine(properties.Combine(textSlots).Combine(lazyTypes.Combine(ownEffects.Combine(symbols))))
            .Select(static (pair, _) => new TemplateInput(
                pair.Left.Left.Left.Left.Left.Left.Source.Path, pair.Left.Left.Left.Left.Left.Left.Source.Text, pair.Left.Left.Left.Left.Left.Right.Namespace, pair.Left.Left.Left.Left.Left.Right.ProjectDir,
                pair.Left.Left.Left.Left.Left.Right.ModelBinding, pair.Left.Left.Left.Left.Right, pair.Left.Left.Left.Right, pair.Left.Left.Right, pair.Left.Right, pair.Right.Left.Left,
                pair.Left.Left.Left.Left.Left.Left.Source.Blocks, pair.Left.Left.Left.Left.Left.Left.Source.Attribute, pair.Right.Left.Right, pair.Right.Right.Left,
                pair.Left.Left.Left.Left.Left.Left.BindsReactive, pair.Right.Right.Right.Left, pair.Right.Right.Right.Right));

        // Most templates compile from their text alone, and stay cached while C# code changes.
        var templates = inputs
            .Where(static t => !t.NeedsTypes)
            .Select(static (t, _) => TemplateCompiler.CompileInput(t, t.ModelBinding ? new BindSettings(true, false, null) : null));

        // With model binding, a template with @bind also needs the compilation to find the bound expressions' types, and
        // a template giving a component property a literal value that may be a number, bool or enum needs it to find the
        // property's type (see TemplateCompiler.CompileWithTypes). Without it, only a template that may bind a [Reactive]
        // property by name does. Their types are read again when the C# they can see changes, for all of them at once, and
        // a template is emitted again only when its types changed.
        // The components written as templates, declared for that pass: the compilation doesn't hold their classes. While
        // no template needs types, no template is parsed for this.
        var typesNeeded = inputs.Select(static (t, _) => t.NeedsTypes).Collect().Select(static (all, _) => all.Contains(true));
        var components = sources
            .Combine(options)
            .Combine(typesNeeded)
            .Where(static pair => pair.Right || pair.Left.Right.ModelBinding)
            .Select(static (pair, _) => pair.Left)
            .Select(static (pair, _) => (pair.Left.Path, Stub: TemplateCompiler.ComponentStubOf(pair.Left.Path, pair.Left.Text, pair.Right.Namespace, pair.Right.ProjectDir, pair.Left.Blocks)))
            .WithTrackingName(ComponentStubsStep)
            .Collect()
            .Select(static (all, _) => new TemplateComponents(all));

        // Equal to the one of the run before when an edit changed nothing a template can see. The pipeline goes on with that
        // earlier one then, which has the types that were read.
        var visible = context.CompilationProvider
            .Combine(typesNeeded)
            .Select(static (pair, ct) => pair.Right ? new VisibleCSharp(pair.Left, ct) : null)
            .WithTrackingName(TemplateCompiler.VisibleCSharpStep);

        var typedTemplates = inputs
            .Where(static t => t.NeedsTypes)
            .Select(static (t, _) => new TypeProbe(t))
            .Collect()
            .Combine(context.CompilationProvider)
            .Combine(components)
            .Combine(visible)
            .SelectMany(static (pair, ct) => TemplateCompiler.ReadTypes(pair.Left.Left.Left, pair.Left.Left.Right, pair.Left.Right, pair.Right, ct))
            .WithTrackingName(TemplateCompiler.BindTypesStep)
            .Select(static (read, _) => TemplateCompiler.EmitWithTypes(read));

        context.RegisterSourceOutput(templates, Output);
        context.RegisterSourceOutput(typedTemplates, Output);
    }

    // Adds a compiled template's source, or reports why it didn't compile.
    private static void Output(SourceProductionContext spc, CompiledTemplate t)
    {
        if (t.Diagnostic is not null)
        {
            spc.ReportDiagnostic(TemplateCompiler.ToDiagnostic(t));
            return;
        }

        foreach (var w in t.Warnings)
        {
            spc.ReportDiagnostic(TemplateCompiler.ToDiagnostic(t, w));
        }

        spc.AddSource(t.HintName, SourceText.From(t.Source!, Encoding.UTF8));
    }
}

/// <summary>
/// A compilation's metadata references, compared by instance: equal while the references don't change, as when only
/// source files are edited, so the step that reads the libraries' components stays cached. It holds its compilation
/// weakly, for that step to read the symbols in the same run.
/// </summary>
internal sealed class LibraryReferences : System.IEquatable<LibraryReferences>
{
    public static readonly LibraryReferences None = new(null);

    private readonly System.Collections.Immutable.ImmutableArray<MetadataReference> references;
    private readonly System.WeakReference<Compilation>? compilation;

    public LibraryReferences(Compilation? compilation)
    {
        references = compilation?.ExternalReferences ?? System.Collections.Immutable.ImmutableArray<MetadataReference>.Empty;
        this.compilation = compilation is null ? null : new System.WeakReference<Compilation>(compilation);
    }

    /// <summary>See <see cref="TemplateCompiler.LibraryPropertiesOf"/>; empty for <see cref="None"/>.</summary>
    public string Properties(System.Threading.CancellationToken ct) =>
        compilation is not null && compilation.TryGetTarget(out var c) ? TemplateCompiler.LibraryPropertiesOf(c, ct) : string.Empty;

    /// <summary>See <see cref="TemplateCompiler.LibraryGenericsOf"/>; empty for <see cref="None"/>.</summary>
    public string Generics(System.Threading.CancellationToken ct) =>
        compilation is not null && compilation.TryGetTarget(out var c) ? TemplateCompiler.LibraryGenericsOf(c, ct) : string.Empty;

    /// <summary>See <see cref="TemplateCompiler.LibraryReactivePropsOf"/>; empty for <see cref="None"/>.</summary>
    public string ReactiveProps(System.Threading.CancellationToken ct) =>
        compilation is not null && compilation.TryGetTarget(out var c) ? TemplateCompiler.LibraryReactivePropsOf(c, ct) : string.Empty;

    /// <summary>See <see cref="TemplateCompiler.LibraryCallbacksOf"/>; empty for <see cref="None"/>.</summary>
    public string Callbacks(System.Threading.CancellationToken ct) =>
        compilation is not null && compilation.TryGetTarget(out var c) ? TemplateCompiler.LibraryCallbacksOf(c, ct) : string.Empty;

    /// <summary>See <see cref="LazyName.LibraryTypesOf"/>; empty for <see cref="None"/>.</summary>
    public string LazyTypes(System.Threading.CancellationToken ct) =>
        compilation is not null && compilation.TryGetTarget(out var c) ? LazyName.LibraryTypesOf(c, ct) : string.Empty;

    /// <summary>See <see cref="TemplateCompiler.LibraryTextSlotsOf"/>; empty for <see cref="None"/>.</summary>
    public string TextSlots(System.Threading.CancellationToken ct) =>
        compilation is not null && compilation.TryGetTarget(out var c) ? TemplateCompiler.LibraryTextSlotsOf(c, ct) : string.Empty;

    public bool Equals(LibraryReferences? other)
    {
        if (other is null || (compilation is null) != (other.compilation is null) || references.Length != other.references.Length)
        {
            return false;
        }

        for (var i = 0; i < references.Length; i++)
        {
            if (!ReferenceEquals(references[i], other.references[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as LibraryReferences);

    public override int GetHashCode() => references.Length;
}

/// <summary>
/// The first pass of a template that needs types: its source with each bound expression marked, for
/// <see cref="TemplateCompiler.ReadTypes"/>.
/// It comes from the template's input alone, which it is compared by, so it is kept, parsed, while C# code changes.
/// </summary>
internal sealed class TypeProbe : System.IEquatable<TypeProbe>
{
    // The parsed source and the options it was parsed with, replaced as one reference.
    private System.Tuple<CSharpParseOptions, SyntaxTree>? parsed;

    public TypeProbe(TemplateInput input)
    {
        Input = input;
        Compiled = TemplateCompiler.CompileInput(input, new BindSettings(input.ModelBinding, true, null));
    }

    public TemplateInput Input { get; }

    public CompiledTemplate Compiled { get; }

    /// <summary>The source as a syntax tree; null for a template with an error.</summary>
    public SyntaxTree? Tree(CSharpParseOptions options, System.Threading.CancellationToken ct)
    {
        if (Compiled.Source is null)
        {
            return null;
        }

        var cache = parsed;
        if (cache is null || !ReferenceEquals(cache.Item1, options))
        {
            parsed = cache = System.Tuple.Create(options, CSharpSyntaxTree.ParseText(Compiled.Source, options, cancellationToken: ct));
        }

        return cache.Item2;
    }

    public bool Equals(TypeProbe? other) => other is not null && Input.Equals(other.Input);

    public override bool Equals(object? obj) => Equals(obj as TypeProbe);

    public override int GetHashCode() => Input.GetHashCode();
}

/// <summary>Everything one template compiles from, compared by value so the incremental pipeline can cache it.</summary>
internal sealed class TemplateInput : System.IEquatable<TemplateInput>
{
    public TemplateInput(string path, string text, string? ns, string? projectDir, bool modelBinding, string reactiveProps, string constructors, string generics, string events, string props, string? blocks = null, string? elementAttributes = null, string? textSlots = null, string? lazyTypes = null, bool bindsReactive = false, string? ownEffects = null, string? symbols = null)
    {
        BindsReactive = bindsReactive;
        Path = path;
        Text = text;
        Namespace = ns;
        ProjectDir = projectDir;
        ModelBinding = modelBinding;
        ReactiveProps = reactiveProps;
        Constructors = constructors;
        Generics = generics;
        Events = events;
        Props = props;
        Blocks = blocks;
        ElementAttributes = elementAttributes;
        TextSlots = textSlots ?? string.Empty;

        // Only a template with a <Lazy> tag reads them, so a new type of that name compiles no other template again.
        LazyTypes = text.IndexOf("<Lazy", System.StringComparison.Ordinal) >= 0 ? lazyTypes ?? string.Empty : string.Empty;

        // Likewise for a template without an [Effect] or [Watch] method.
        if (EffectNames.MayBeIn(text))
        {
            OwnEffects = ownEffects;
            Symbols = symbols;
        }
    }

    public string Path { get; }
    public string Text { get; }
    public string? Namespace { get; }
    public string? ProjectDir { get; }
    public bool ModelBinding { get; }
    public string ReactiveProps { get; }
    public string Constructors { get; }
    public string Generics { get; }
    public string Events { get; }
    public string Props { get; }

    /// <summary><c>NetWasmUITemplateBlocks</c>, normalized (sorted, <c>;</c>-separated); null when unset.</summary>
    public string? Blocks { get; }

    /// <summary>The file's <c>NwUiElementAttributes</c> metadata, trimmed; null when unset or blank.</summary>
    public string? ElementAttributes { get; }

    /// <summary><c>Class.Prop</c> for the slot properties marked <c>[SlotText]</c>, separated by <c>|</c>.</summary>
    public string TextSlots { get; }

    /// <summary>What the name <c>Lazy</c> can mean (see <see cref="LazyName"/>); empty for a template without a <c>&lt;Lazy&gt;</c> tag.</summary>
    public string LazyTypes { get; }

    /// <summary>Without model binding: whether the template binds a name a <c>[Reactive]</c> property may have (see <see cref="ReactiveBinds.NeedsTypes"/>).</summary>
    public bool BindsReactive { get; }

    /// <summary>The app's own attributes named <c>Effect</c> or <c>Watch</c> (<see cref="EffectNames.OwnOf"/>); null for a template that names neither.</summary>
    public string? OwnEffects { get; }

    /// <summary>The preprocessor symbols, separated by <c>;</c>; null for a template that names neither attribute.</summary>
    public string? Symbols { get; }

    /// <summary>
    /// Whether types from the compilation are needed. With model binding on: for a template that may bind (a cheap
    /// text check; one that only mentions @bind in a comment costs a little more to compile, nothing else), or that gives
    /// a component property a literal value that may be a number, bool or enum member. Without the property, only for
    /// <see cref="BindsReactive"/>, and literal values stay strings.
    /// </summary>
    public bool NeedsTypes => needsTypes ??= BindsReactive || (ModelBinding
        && (Text.IndexOf("@bind", System.StringComparison.Ordinal) >= 0 || TemplateCompiler.HasTypedLiterals(Text, Blocks)));

    private bool? needsTypes;

    public bool Equals(TemplateInput? other) =>
        other is not null && Path == other.Path && Text == other.Text && Namespace == other.Namespace && ProjectDir == other.ProjectDir
        && ModelBinding == other.ModelBinding && ReactiveProps == other.ReactiveProps && Constructors == other.Constructors && Generics == other.Generics && Events == other.Events && Props == other.Props
        && Blocks == other.Blocks && ElementAttributes == other.ElementAttributes && TextSlots == other.TextSlots && LazyTypes == other.LazyTypes && BindsReactive == other.BindsReactive
        && OwnEffects == other.OwnEffects && Symbols == other.Symbols;

    public override bool Equals(object? obj) => Equals(obj as TemplateInput);

    public override int GetHashCode() => (Path.GetHashCode() * 397) ^ Text.GetHashCode();
}

/// <summary>
/// The components written as <c>.nwui</c> templates, as C# declarations of their classes and properties (see
/// <see cref="TemplateCompiler.ComponentStubOf"/>), compared by value so the pipeline can cache it. Parsed once for each
/// set of parse options, and shared by the templates that need types.
/// </summary>
internal sealed class TemplateComponents : System.IEquatable<TemplateComponents>
{
    private readonly (string Path, string? Stub)[] stubs;

    // The parsed declarations and the options they were parsed with, replaced as one reference.
    private System.Tuple<CSharpParseOptions, SyntaxTree?[]>? parsed;

    public TemplateComponents(System.Collections.Immutable.ImmutableArray<(string Path, string? Stub)> all) =>
        stubs = all.OrderBy(s => s.Path, System.StringComparer.Ordinal).ToArray();

    /// <summary>The declarations of every template but those at <paramref name="paths"/>, which declare their own classes.</summary>
    public IEnumerable<SyntaxTree> TreesExcept(HashSet<string> paths, CSharpParseOptions options, System.Threading.CancellationToken ct)
    {
        var cache = parsed;
        if (cache is null || !ReferenceEquals(cache.Item1, options))
        {
            var all = new SyntaxTree?[stubs.Length];
            for (var i = 0; i < stubs.Length; i++)
            {
                all[i] = stubs[i].Stub is { } stub ? CSharpSyntaxTree.ParseText(stub, options, cancellationToken: ct) : null;
            }

            parsed = cache = System.Tuple.Create(options, all);
        }

        for (var i = 0; i < stubs.Length; i++)
        {
            if (cache.Item2[i] is { } tree && !paths.Contains(stubs[i].Path))
            {
                yield return tree;
            }
        }
    }

    public bool Equals(TemplateComponents? other)
    {
        if (other is null || other.stubs.Length != stubs.Length)
        {
            return false;
        }

        for (var i = 0; i < stubs.Length; i++)
        {
            if (stubs[i].Path != other.stubs[i].Path || stubs[i].Stub != other.stubs[i].Stub)
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as TemplateComponents);

    public override int GetHashCode() => stubs.Length;
}
