using System.Linq;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>[Reactive]</c> on a class: implements every <c>partial</c> property of the class as if it had <c>[Reactive]</c>,
/// except those marked <c>[NotReactive]</c> or with their own <c>[Reactive]</c> (which <see cref="ReactiveGenerator"/>
/// implements). Collection-typed properties get a <c>SignalList&lt;T&gt;</c> or <c>SignalDictionary&lt;TKey, TValue&gt;</c>
/// behind them (see <see cref="ReactiveCollections"/>).
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ReactiveClassGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor MutableCollection = new(
        "NWUI021", "In-place changes to this collection are not seen", "{0}", "NetWasm.UI.Reactive", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private const string ReactiveName = "NetWasm.UI.Reactive.ReactiveAttribute";
    private const string NotReactiveName = "NetWasm.UI.Reactive.NotReactiveAttribute";
    private const string ComputedName = "NetWasm.UI.Reactive.ComputedAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
            ReactiveName,
            static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax,
            static (ctx, ct) => Analyze(ctx, ct));

        context.RegisterSourceOutput(classes, static (spc, r) =>
        {
            foreach (var d in r.Diagnostics)
            {
                spc.ReportDiagnostic(Diagnostic.Create(d.Warning ? MutableCollection : ReactiveGenerator.ReactiveError, d.Location, d.Message));
            }

            if (r.Source.Length > 0)
            {
                spc.AddSource(r.HintName, SourceText.From(r.Source, Encoding.UTF8));
            }
        });
    }

    private static ClassResult Analyze(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        var type = (INamedTypeSymbol)ctx.TargetSymbol;
        var typeSyntax = (TypeDeclarationSyntax)ctx.TargetNode;
        var diagnostics = new List<Problem>();
        var location = typeSyntax.Identifier.GetLocation();

        if (type.TypeKind == TypeKind.Struct)
        {
            // Each copy of a struct would carry the same signals, so writing one copy would notify the readers of
            // every other: shared state that looks like a value.
            diagnostics.Add(new Problem(location, $"[Reactive] cannot be put on struct '{type.Name}': copies of it would share its signals. Use a partial class, or keep the struct as the value of a [Reactive] property and replace it whole.", false));
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        var header = ReactiveCollections.Headers(type, ct, out var depth, out var notPartial);
        if (notPartial is not null)
        {
            diagnostics.Add(new Problem(location, $"[Reactive] class '{type.Name}' is in or is '{notPartial}', which must be declared partial.", false));
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        var body = new StringBuilder();
        var copies = new List<string>();   // for a record's copy constructor: how each generated field is copied
        foreach (var member in type.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member is not IPropertySymbol property || property.PartialImplementationPart is not null || !IsPartialDefinition(property, ct, out var syntax))
            {
                continue;
            }

            if (Has(property, ReactiveName))
            {
                // Its own [Reactive]: ReactiveGenerator implements it, with the same field names.
                var own = ReactiveCollections.Classify(property.Type);
                var getterOnly = syntax.AccessorList is { Accessors.Count: 1 } only && only.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration);
                copies.Add(ReactiveCollections.CopyField("__nwReactive_" + property.Name, getterOnly && own.Kind is CollectionKind.List or CollectionKind.Dictionary ? own.Kind : CollectionKind.None));
                continue;
            }

            if (Has(property, ComputedName))
            {
                // ComputedGenerator implements it (a cache, not a signal), and a copy builds its own cache.
                continue;
            }

            var name = property.Name;
            var at = syntax.Identifier.GetLocation();
            if (Has(property, NotReactiveName))
            {
                var plain = ReactiveCollections.EmitPlain(syntax, property.Type.ToDisplayString(ReactiveCollections.TypeFormat));
                if (plain.Error is not null)
                {
                    diagnostics.Add(new Problem(at, $"[NotReactive] property '{name}' {plain.Error}", false));
                }
                else
                {
                    body.Append(plain.Source).Append('\n');
                    copies.Add(ReactiveCollections.CopyField("__nwPlain_" + name, CollectionKind.Mutable));
                }

                continue;
            }

            var collection = ReactiveCollections.Classify(property.Type);
            if (collection.Kind is CollectionKind.List or CollectionKind.Dictionary)
            {
                var emitted = ReactiveCollections.EmitCollection(syntax, property.Type.ToDisplayString(ReactiveCollections.TypeFormat), collection);
                if (emitted.Error is not null)
                {
                    diagnostics.Add(new Problem(at, $"Property '{name}' of [Reactive] class '{type.Name}' {emitted.Error}", false));
                }
                else
                {
                    body.Append(emitted.Source).Append('\n');
                    copies.Add(ReactiveCollections.CopyField("__nwReactive_" + name, collection.Kind));
                }

                continue;
            }

            var shape = ReactiveMember.CheckShape(syntax);
            if (shape is not null)
            {
                diagnostics.Add(new Problem(at, $"Property '{name}' of [Reactive] class '{type.Name}' {shape} Or mark it [NotReactive].", false));
                continue;
            }

            if (collection.Kind == CollectionKind.Mutable)
            {
                diagnostics.Add(new Problem(at, $"Property '{name}' of [Reactive] class '{type.Name}' is a {property.Type.ToDisplayString()}: replacing it is seen, but adding, removing or setting items in place is not. Declare it as {collection.Suggestion} to get a reactive collection behind it.", true));
            }

            body.Append(ReactiveMember.Emit(syntax, property.Type.ToDisplayString(ReactiveCollections.TypeFormat), "default!")).Append('\n');
            copies.Add(ReactiveCollections.CopyField("__nwReactive_" + name, CollectionKind.None));
        }

        if (type.IsRecord && body.Length > 0)
        {
            var copy = CopyConstructor(type, copies, ct, out var problem);
            if (problem is not null)
            {
                diagnostics.Add(new Problem(location, problem, false));
                return new ClassResult(string.Empty, string.Empty, diagnostics);
            }

            body.Append(copy);
        }

        if (body.Length == 0)
        {
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n#pragma warning disable CS1591\n\n");
        var ns = type.ContainingNamespace;
        if (ns is { IsGlobalNamespace: false })
        {
            b.Append("namespace ").Append(ns.ToDisplayString()).Append("\n{\n");
        }

        b.Append(header).Append(body);
        for (var i = 0; i < depth; i++)
        {
            b.Append("}\n");
        }

        if (ns is { IsGlobalNamespace: false })
        {
            b.Append("}\n");
        }

        return new ClassResult(ReactiveCollections.Hint(type, "ReactiveClass"), b.ToString(), diagnostics);
    }

    /// <summary>
    /// A record's copy constructor (what <c>with</c> calls). The one the compiler writes copies every field, so a copy
    /// would hold the very signals of the original: writing the copy would change the original and notify its readers.
    /// This one gives the copy its own signals and collections, with the original's current values, and copies the
    /// record's other state as the compiler's would.
    /// </summary>
    private static string CopyConstructor(INamedTypeSymbol type, List<string> copies, CancellationToken ct, out string? problem)
    {
        problem = null;
        var assignments = new List<string>(copies);
        foreach (var member in type.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member is IMethodSymbol { MethodKind: MethodKind.Constructor, IsImplicitlyDeclared: false, Parameters.Length: 1 } ctor
                && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type))
            {
                problem = $"[Reactive] record '{type.Name}' declares its own copy constructor. Remove it: the generator writes one, so a 'with' copy gets its own signals instead of sharing the original's.";
                return string.Empty;
            }

            if (member is not IFieldSymbol { IsStatic: false, IsConst: false } field)
            {
                continue;
            }

            switch (field.AssociatedSymbol)
            {
                case null:
                    assignments.Add("this." + field.Name + " = original." + field.Name + ";");
                    break;
                case IEventSymbol e:
                    assignments.Add("this." + e.Name + " = original." + e.Name + ";");
                    break;
                case IPropertySymbol p when p.SetMethod is not null || IsAutoGetter(p, ct):
                    // An auto-property (positional ones included): assignable here even when it is get-only or init.
                    assignments.Add("this." + p.Name + " = original." + p.Name + ";");
                    break;
                case IPropertySymbol p:
                    problem = $"[Reactive] record '{type.Name}' has get-only property '{p.Name}' with a body that uses its backing field: a copy constructor can't copy it. Give it a set or init accessor, or make the type a class.";
                    return string.Empty;
            }
        }

        var b = new StringBuilder();
        b.Append("    /// <summary>For <c>with</c>: the copy gets its own signals, holding the original's values.</summary>\n");
        b.Append("    ").Append(type.IsSealed ? "private " : "protected ").Append(type.Name).Append('(')
            .Append(type.ToDisplayString(ReactiveCollections.TypeFormat)).Append(" original)");
        if (type.BaseType is { IsRecord: true })
        {
            b.Append("\n        : base(original)");
        }

        b.Append("\n    {\n");
        foreach (var a in assignments)
        {
            b.Append("        ").Append(a).Append('\n');
        }

        b.Append("    }\n");
        return b.ToString();
    }

    private static bool IsAutoGetter(IPropertySymbol p, CancellationToken ct)
    {
        foreach (var r in p.DeclaringSyntaxReferences)
        {
            if (r.GetSyntax(ct) is PropertyDeclarationSyntax { ExpressionBody: null, AccessorList: { } list }
                && list.Accessors.All(a => a.Body is null && a.ExpressionBody is null))
            {
                return true;
            }

            if (r.GetSyntax(ct) is ParameterSyntax)
            {
                return true;   // a positional record parameter
            }
        }

        return false;
    }

    private static bool IsPartialDefinition(IPropertySymbol property, CancellationToken ct, out PropertyDeclarationSyntax syntax)
    {
        syntax = null!;
        if (property.DeclaringSyntaxReferences.Length != 1)
        {
            return false;
        }

        if (property.DeclaringSyntaxReferences[0].GetSyntax(ct) is not PropertyDeclarationSyntax p || !p.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return false;
        }

        // A partial property declared with accessor bodies is an implementation, not a definition.
        if (p.ExpressionBody is not null || p.AccessorList is null)
        {
            return false;
        }

        foreach (var a in p.AccessorList.Accessors)
        {
            if (a.Body is not null || a.ExpressionBody is not null)
            {
                return false;
            }
        }

        syntax = p;
        return true;
    }

    private static bool Has(ISymbol symbol, string attribute)
    {
        foreach (var a in symbol.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() == attribute)
            {
                return true;
            }
        }

        return false;
    }

    private readonly struct Problem : System.IEquatable<Problem>
    {
        public Problem(Location location, string message, bool warning)
        {
            Location = location;
            Message = message;
            Warning = warning;
        }

        public Location Location { get; }

        public string Message { get; }

        public bool Warning { get; }

        public bool Equals(Problem other) => Warning == other.Warning && Message == other.Message && Equals(Location, other.Location);

        public override bool Equals(object? obj) => obj is Problem p && Equals(p);

        public override int GetHashCode() => Message.GetHashCode();
    }

    private sealed class ClassResult : System.IEquatable<ClassResult>
    {
        public ClassResult(string hintName, string source, List<Problem> diagnostics)
        {
            HintName = hintName;
            Source = source;
            Diagnostics = diagnostics.ToImmutableArray();
        }

        public string HintName { get; }

        public string Source { get; }

        public ImmutableArray<Problem> Diagnostics { get; }

        public bool Equals(ClassResult? other)
        {
            if (other is null || HintName != other.HintName || Source != other.Source || Diagnostics.Length != other.Diagnostics.Length)
            {
                return false;
            }

            for (var i = 0; i < Diagnostics.Length; i++)
            {
                if (!Diagnostics[i].Equals(other.Diagnostics[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as ClassResult);

        public override int GetHashCode() => (HintName + "|" + Source).GetHashCode();
    }
}

internal enum CollectionKind
{
    None,
    List,
    Dictionary,
    Mutable,
}

internal readonly struct CollectionInfo
{
    public CollectionInfo(CollectionKind kind, string backing, string suggestion)
    {
        Kind = kind;
        Backing = backing;
        Suggestion = suggestion;
    }

    public CollectionKind Kind { get; }

    /// <summary>The reactive type behind the property (<c>global::NetWasm.UI.Reactive.SignalList&lt;T&gt;</c>).</summary>
    public string Backing { get; }

    /// <summary>For <see cref="CollectionKind.Mutable"/>: the interface to declare instead.</summary>
    public string Suggestion { get; }
}

/// <summary>Which collection types a reactive property backs with a reactive collection, and the code for it.</summary>
internal static class ReactiveCollections
{
    public static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// SignalList / SignalDictionary themselves, and the standard collection interfaces they implement: the app's code
    /// keeps the standard type and every call through it is seen. Concrete List/Dictionary/arrays and other mutable
    /// collections can't be: their methods aren't virtual, so they are <see cref="CollectionKind.Mutable"/>.
    /// </summary>
    public static CollectionInfo Classify(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IList<" + array.ElementType.ToDisplayString() + ">");
        }

        if (type is not INamedTypeSymbol { IsGenericType: true } named)
        {
            return default;
        }

        var definition = named.ConstructedFrom.ToDisplayString();
        var args = named.TypeArguments;
        string Arg(int i) => args[i].ToDisplayString(TypeFormat);
        switch (definition)
        {
            case "NetWasm.UI.Reactive.SignalList<T>":
            case "System.Collections.Generic.IList<T>":
            case "System.Collections.Generic.ICollection<T>":
            case "System.Collections.Generic.IReadOnlyList<T>":
            case "System.Collections.Generic.IReadOnlyCollection<T>":
                return new CollectionInfo(CollectionKind.List, "global::NetWasm.UI.Reactive.SignalList<" + Arg(0) + ">", string.Empty);
            case "NetWasm.UI.Reactive.SignalDictionary<TKey, TValue>":
            case "System.Collections.Generic.IDictionary<TKey, TValue>":
            case "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>":
                return new CollectionInfo(CollectionKind.Dictionary, "global::NetWasm.UI.Reactive.SignalDictionary<" + Arg(0) + ", " + Arg(1) + ">", string.Empty);
            case "System.Collections.Generic.List<T>":
            case "System.Collections.ObjectModel.Collection<T>":
            case "System.Collections.ObjectModel.ObservableCollection<T>":
                return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IList<" + args[0].ToDisplayString() + ">");
            case "System.Collections.Generic.Dictionary<TKey, TValue>":
            case "System.Collections.Generic.SortedDictionary<TKey, TValue>":
                return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IDictionary<" + args[0].ToDisplayString() + ", " + args[1].ToDisplayString() + ">");
            case "System.Collections.Generic.HashSet<T>":
            case "System.Collections.Generic.Queue<T>":
            case "System.Collections.Generic.Stack<T>":
            case "System.Collections.Generic.LinkedList<T>":
                return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IList<" + args[0].ToDisplayString() + "> (or replace it whole)");
            default:
                return default;
        }
    }

    /// <summary>
    /// A collection property: a reactive collection field created once, a getter that returns it and, if the property
    /// has a setter, a setter that copies the assigned collection into it (one diff for a list).
    /// </summary>
    public static (string? Source, string? Error) EmitCollection(PropertyDeclarationSyntax p, string type, CollectionInfo info)
    {
        if (p.Initializer is not null || p.ExpressionBody is not null || p.AccessorList is null)
        {
            return (null, "must be declared as { get; } or { get; set; } without a body or initializer; the generator creates the collection.");
        }

        if (p.Modifiers.Any(SyntaxKind.AbstractKeyword) || p.Modifiers.Any(SyntaxKind.ExternKeyword))
        {
            return (null, "cannot be abstract or extern.");
        }

        string? getModifiers = null;
        string? setModifiers = null;
        foreach (var a in p.AccessorList.Accessors)
        {
            var mods = a.Modifiers.Count == 0 ? string.Empty : a.Modifiers.ToString() + " ";
            if (a.IsKind(SyntaxKind.GetAccessorDeclaration))
            {
                getModifiers = mods;
            }
            else if (a.IsKind(SyntaxKind.SetAccessorDeclaration))
            {
                setModifiers = mods;
            }
            else
            {
                return (null, "cannot have an init accessor; use { get; } or { get; set; }.");
            }
        }

        if (getModifiers is null)
        {
            return (null, "must have a get accessor.");
        }

        var name = p.Identifier.ValueText;
        var field = "__nwReactive_" + name;
        var s = p.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " : string.Empty;
        var modifiers = new StringBuilder();
        foreach (var m in p.Modifiers)
        {
            modifiers.Append(m.ValueText).Append(' ');
        }

        var b = new StringBuilder();
        b.Append("    private ").Append(s).Append("readonly ").Append(info.Backing).Append(' ').Append(field).Append(" = new();\n\n");
        b.Append("    ").Append(modifiers).Append(type).Append(' ').Append(name).Append("\n    {\n");
        b.Append("        ").Append(getModifiers).Append("get => ").Append(field).Append(";\n");
        if (setModifiers is not null)
        {
            // Assigning copies: the property keeps its one reactive collection, so readers and lists that hold it
            // stay subscribed. Later changes to the assigned collection itself are not seen.
            b.Append("        ").Append(setModifiers).Append("set => ").Append(field)
                .Append(".ReplaceAll(value ?? throw new global::System.ArgumentNullException(nameof(value)));\n");
        }

        b.Append("    }\n");
        return (b.ToString(), null);
    }

    /// <summary>
    /// How a record's copy constructor copies a generated field: a new signal or collection holding the original's
    /// current value (read with Peek, so a copy made inside an effect doesn't subscribe it), or the plain value.
    /// </summary>
    public static string CopyField(string field, CollectionKind kind) => kind switch
    {
        CollectionKind.List => "this." + field + " = new(original." + field + ".Peek());",
        CollectionKind.Dictionary => "this." + field + " = new(original." + field + ", null, null);",
        CollectionKind.Mutable => "this." + field + " = original." + field + ";",
        _ => "this." + field + " = new(original." + field + ".Peek());",
    };

    /// <summary>A <c>[NotReactive]</c> partial property: a plain field behind it.</summary>
    public static (string? Source, string? Error) EmitPlain(PropertyDeclarationSyntax p, string type)
    {
        if (p.Initializer is not null || p.ExpressionBody is not null || p.AccessorList is null)
        {
            return (null, "must be declared without a body or initializer.");
        }

        var name = p.Identifier.ValueText;
        var field = "__nwPlain_" + name;
        var s = p.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " : string.Empty;
        var modifiers = new StringBuilder();
        foreach (var m in p.Modifiers)
        {
            modifiers.Append(m.ValueText).Append(' ');
        }

        var b = new StringBuilder();
        b.Append("    private ").Append(s).Append(type).Append(' ').Append(field).Append(" = default!;\n\n");
        b.Append("    ").Append(modifiers).Append(type).Append(' ').Append(name).Append("\n    {\n");
        var hasGet = false;
        foreach (var a in p.AccessorList.Accessors)
        {
            var mods = a.Modifiers.Count == 0 ? string.Empty : a.Modifiers.ToString() + " ";
            if (a.IsKind(SyntaxKind.GetAccessorDeclaration))
            {
                hasGet = true;
                b.Append("        ").Append(mods).Append("get => ").Append(field).Append(";\n");
            }
            else
            {
                var keyword = a.IsKind(SyntaxKind.InitAccessorDeclaration) ? "init" : "set";
                b.Append("        ").Append(mods).Append(keyword).Append(" => ").Append(field).Append(" = value;\n");
            }
        }

        if (!hasGet || p.AccessorList.Accessors.Count < 2)
        {
            return (null, "must have a get accessor and a set or init accessor.");
        }

        b.Append("    }\n");
        return (b.ToString(), null);
    }

    /// <summary>The partial declarations of <paramref name="type"/> and the types around it, outermost first.</summary>
    public static string Headers(INamedTypeSymbol type, CancellationToken ct, out int depth, out string? notPartial)
    {
        var declarations = new StringBuilder();
        depth = 0;
        notPartial = null;
        for (var t = type; t is not null; t = t.ContainingType)
        {
            var partial = false;
            foreach (var r in t.DeclaringSyntaxReferences)
            {
                if (r.GetSyntax(ct) is TypeDeclarationSyntax decl && decl.Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    partial = true;
                }
            }

            if (!partial)
            {
                notPartial = t.Name;
                return string.Empty;
            }

            var header = new StringBuilder("partial ").Append(t.IsRecord ? "record " : t.TypeKind == TypeKind.Struct ? "struct " : "class ").Append(t.Name);
            if (t.TypeParameters.Length > 0)
            {
                header.Append('<');
                for (var i = 0; i < t.TypeParameters.Length; i++)
                {
                    header.Append(i == 0 ? string.Empty : ", ").Append(t.TypeParameters[i].Name);
                }

                header.Append('>');
            }

            declarations.Insert(0, header.Append('\n').Append("{\n").ToString());
            depth++;
        }

        return declarations.ToString();
    }

    public static string Hint(INamedTypeSymbol type, string suffix)
    {
        var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
        var hint = new StringBuilder();
        foreach (var c in typeName)
        {
            hint.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
        }

        return hint.Append('.').Append(suffix).Append(".g.cs").ToString();
    }
}
