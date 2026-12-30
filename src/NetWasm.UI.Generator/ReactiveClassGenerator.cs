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
/// except those marked <c>[NotReactive]</c> (a plain field), <c>[Computed]</c> (<see cref="ComputedGenerator"/>) or
/// with their own <c>[Reactive]</c> (<see cref="ReactiveGenerator"/>). A property typed <c>SignalList&lt;T&gt;</c> or
/// <c>SignalDictionary&lt;TKey, TValue&gt;</c> gets one created behind it (see <see cref="ReactiveCollections"/>).
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ReactiveClassGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor MutableCollection = new(
        "NWUI021", "In-place changes to this collection are not seen", "{0}", "NetWasm.UI.Reactive", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal const string ReactiveName = "NetWasm.UI.Reactive.ReactiveAttribute";
    internal const string NotReactiveName = "NetWasm.UI.Reactive.NotReactiveAttribute";
    private const string ComputedName = "NetWasm.UI.Reactive.ComputedAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
            ReactiveName,
            static (node, _) => node is TypeDeclarationSyntax,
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

        // Classes only. A record compares by value, and the signals and collections behind its properties would be
        // compared by reference, so two equal records would never be equal, nor a 'with' copy its source. A struct's
        // copies would share its signals: writing one copy would notify the readers of every other. (AttributeUsage
        // already refuses structs; this covers a struct the attribute reaches anyway, and records, which it allows.)
        if (type.IsRecord || type.TypeKind != TypeKind.Class)
        {
            var kind = type.IsRecord ? "record" : type.TypeKind.ToString().ToLowerInvariant();
            diagnostics.Add(new Problem(location, $"[Reactive] cannot be put on {kind} '{type.Name}': only a partial class can be reactive. A record compares by value, and the signals behind its properties would make two equal records unequal; a struct's copies would share its signals. Make it a partial class.", false));
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        if (ctx.Attributes[0].ConstructorArguments.Length > 0)
        {
            diagnostics.Add(new Problem(location, $"[Reactive] on class '{type.Name}' takes no initial value; give each property its own with [Reactive(value)], or set it in the constructor.", false));
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        var header = ComputedGenerator.Headers(type, ct, out var depth, out var notPartial);
        if (notPartial is not null)
        {
            diagnostics.Add(new Problem(location, $"[Reactive] class '{type.Name}' is in or is '{notPartial}', which must be declared partial.", false));
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        // The attribute classes, compared by symbol below. ctx.Attributes[0] is this class's [Reactive].
        var reactive = ctx.Attributes[0].AttributeClass;
        var notReactive = ctx.SemanticModel.Compilation.GetTypeByMetadataName(NotReactiveName);
        var computed = ctx.SemanticModel.Compilation.GetTypeByMetadataName(ComputedName);
        var body = new StringBuilder();
        foreach (var member in type.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member is not IPropertySymbol property || property.PartialImplementationPart is not null || !IsPartialDefinition(property, ct, out var syntax))
            {
                continue;
            }

            // Its own [Reactive]: ReactiveGenerator implements it. [Computed]: ComputedGenerator does (a cache, not a signal).
            if (Has(property, reactive) || Has(property, computed))
            {
                continue;
            }

            var name = property.Name;
            var at = syntax.Identifier.GetLocation();
            var typeName = property.Type.ToDisplayString(ReactiveCollections.TypeFormat);
            if (Has(property, notReactive))
            {
                var plain = ReactiveCollections.EmitPlain(syntax, typeName);
                if (plain.Error is not null)
                {
                    diagnostics.Add(new Problem(at, $"[NotReactive] property '{name}' {plain.Error}", false));
                }
                else
                {
                    body.Append(plain.Source).Append('\n');
                }

                continue;
            }

            var collection = ReactiveCollections.Classify(property.Type);
            if (collection.Kind is CollectionKind.List or CollectionKind.Dictionary)
            {
                var emitted = ReactiveCollections.EmitCollection(syntax, typeName, collection);
                if (emitted.Error is not null)
                {
                    diagnostics.Add(new Problem(at, $"Property '{name}' of [Reactive] class '{type.Name}' {emitted.Error}", false));
                }
                else
                {
                    body.Append(emitted.Source).Append('\n');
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
                diagnostics.Add(new Problem(at, $"Property '{name}' of [Reactive] class '{type.Name}' is a {property.Type.ToDisplayString()}: replacing it is seen, but adding, removing or setting items in place is not. Declare it as {collection.Suggestion}.", true));
            }

            body.Append(ReactiveMember.Emit(syntax, typeName, "default!")).Append('\n');
        }

        if (body.Length == 0)
        {
            return new ClassResult(string.Empty, string.Empty, diagnostics);
        }

        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n#pragma warning disable CS1591\n\n");
        var ns = type.ContainingNamespace;
        if (!ns.IsGlobalNamespace)
        {
            b.Append("namespace ").Append(ns.ToDisplayString(ComputedGenerator.NamespaceFormat)).Append("\n{\n");
        }

        b.Append(header).Append(body);
        for (var i = 0; i < depth; i++)
        {
            b.Append("}\n");
        }

        if (!ns.IsGlobalNamespace)
        {
            b.Append("}\n");
        }

        return new ClassResult(Hint(type), b.ToString(), diagnostics);
    }

    private static bool IsPartialDefinition(IPropertySymbol property, CancellationToken ct, out PropertyDeclarationSyntax syntax)
    {
        syntax = null!;

        // A property of a class has exactly one declaration (the other part of a partial one is its own symbol, and a
        // class has no implicit properties); an indexer's is an IndexerDeclarationSyntax.
        if (property.DeclaringSyntaxReferences[0].GetSyntax(ct) is not PropertyDeclarationSyntax p
            || !p.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return false;
        }

        // A partial property declared with bodies is an implementation, not a definition: an expression body (which
        // leaves no accessor list) or an accessor with a body. One without its definition is the compiler's error.
        if (p.AccessorList is null)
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

    internal static bool Has(ISymbol symbol, INamedTypeSymbol? attribute)
    {
        foreach (var a in symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute))
            {
                return true;
            }
        }

        return false;
    }

    // One file per class: its full name with anything but letters, digits, '.' and '_' replaced, then a hash of the
    // exact name, since hint names compare without case and the replacing merges names ('C<T>' and 'C_T_').
    private static string Hint(INamedTypeSymbol type)
    {
        var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
        var hint = new StringBuilder();
        var hash = 2166136261u;   // FNV-1a: stable from run to run, unlike string.GetHashCode
        foreach (var c in typeName)
        {
            hint.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
            hash = (hash ^ c) * 16777619u;
        }

        return hint.Append(".ReactiveClass.").Append(hash.ToString("x8")).Append(".g.cs").ToString();
    }

    internal readonly struct Problem : System.IEquatable<Problem>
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

    // Compared by value: the incremental pipeline skips results equal to the last ones.
    internal sealed class ClassResult : System.IEquatable<ClassResult>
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

    /// <summary>For <see cref="CollectionKind.Mutable"/>: what to declare instead.</summary>
    public string Suggestion { get; }
}

/// <summary>Which collection types a reactive property backs with a reactive collection, and the code for it.</summary>
internal static class ReactiveCollections
{
    public static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// <c>SignalList&lt;T&gt;</c> and <c>SignalDictionary&lt;TKey, TValue&gt;</c> get one created behind the property.
    /// A collection that can be changed in place (a list or dictionary type or interface, an array, a set, a queue …)
    /// is <see cref="CollectionKind.Mutable"/>: a plain signal, whose in-place changes nothing sees, so it gets warning
    /// NWUI021. Read-only interfaces (<c>IReadOnlyList&lt;T&gt;</c>, <c>IEnumerable&lt;T&gt;</c> …) are plain signals:
    /// replacing the value is the only change they offer.
    /// </summary>
    public static CollectionInfo Classify(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return Mutable("SignalList<" + array.ElementType.ToDisplayString() + ">");
        }

        if (type is not INamedTypeSymbol { IsGenericType: true } named || !Shapes.TryGetValue(named.ConstructedFrom.ToDisplayString(), out var shape))
        {
            return default;
        }

        var args = named.TypeArguments;
        return Info(shape, i => args[i].ToDisplayString(TypeFormat), i => args[i].ToDisplayString());
    }

    /// <summary>
    /// What a known collection shape is backed by or warned about, from its type arguments as the backing type names
    /// them and as a message shows them. The template compiler, which classifies by name, uses it too.
    /// </summary>
    internal static CollectionInfo Info(Shape shape, System.Func<int, string> backing, System.Func<int, string> shown) => shape switch
    {
        Shape.SignalList => new CollectionInfo(CollectionKind.List, "global::NetWasm.UI.Reactive.SignalList<" + backing(0) + ">", string.Empty),
        Shape.SignalDictionary => new CollectionInfo(CollectionKind.Dictionary, "global::NetWasm.UI.Reactive.SignalDictionary<" + backing(0) + ", " + backing(1) + ">", string.Empty),
        Shape.ListLike => Mutable("SignalList<" + shown(0) + ">"),
        Shape.DictionaryLike => Mutable("SignalDictionary<" + shown(0) + ", " + shown(1) + ">"),
        _ => Mutable("SignalList<" + shown(0) + ">, or replace it whole"),
    };

    internal static CollectionInfo Mutable(string suggestion) => new(CollectionKind.Mutable, string.Empty, suggestion);

    internal enum Shape
    {
        SignalList,
        SignalDictionary,
        ListLike,
        DictionaryLike,
        SetLike,
    }

    // The collection types Classify knows, by their generic definition's name: one lookup per property.
    internal static readonly Dictionary<string, Shape> Shapes = new()
    {
        ["NetWasm.UI.Reactive.SignalList<T>"] = Shape.SignalList,
        ["NetWasm.UI.Reactive.SignalDictionary<TKey, TValue>"] = Shape.SignalDictionary,
        ["System.Collections.Generic.IList<T>"] = Shape.ListLike,
        ["System.Collections.Generic.ICollection<T>"] = Shape.ListLike,
        ["System.Collections.Generic.List<T>"] = Shape.ListLike,
        ["System.Collections.ObjectModel.Collection<T>"] = Shape.ListLike,
        ["System.Collections.ObjectModel.ObservableCollection<T>"] = Shape.ListLike,
        ["System.Collections.Generic.IDictionary<TKey, TValue>"] = Shape.DictionaryLike,
        ["System.Collections.Generic.Dictionary<TKey, TValue>"] = Shape.DictionaryLike,
        ["System.Collections.Generic.SortedDictionary<TKey, TValue>"] = Shape.DictionaryLike,
        ["System.Collections.Generic.ISet<T>"] = Shape.SetLike,
        ["System.Collections.Generic.HashSet<T>"] = Shape.SetLike,
        ["System.Collections.Generic.SortedSet<T>"] = Shape.SetLike,
        ["System.Collections.Generic.Queue<T>"] = Shape.SetLike,
        ["System.Collections.Generic.Stack<T>"] = Shape.SetLike,
        ["System.Collections.Generic.LinkedList<T>"] = Shape.SetLike,
    };

    /// <summary>
    /// A collection property: a reactive collection field created once, a getter that returns it and, if the property
    /// has a setter, a setter that copies the assigned collection into it (one change for a list).
    /// </summary>
    public static (string? Source, string? Error) EmitCollection(PropertyDeclarationSyntax p, string type, CollectionInfo info)
    {
        // An expression body leaves no accessor list, so this covers it too.
        if (p.Initializer is not null || p.AccessorList is null)
        {
            return (null, "must be declared as { get; } or { get; set; } without a body or initializer; the generator creates the collection.");
        }

        if (p.Modifiers.Any(SyntaxKind.AbstractKeyword) || p.Modifiers.Any(SyntaxKind.ExternKeyword))
        {
            return (null, "cannot be abstract or extern.");
        }

        // The property always has its one collection, and assigning copies into it: a null would throw, though a
        // nullable type allows it.
        if (p.Type is NullableTypeSyntax nullable)
        {
            return (null, $"cannot be nullable: it always has a collection, and assigning copies the items into it. Declare it as {nullable.ElementType}; to empty it, call Clear().");
        }

        string? getModifiers = null;
        string? setModifiers = null;
        foreach (var a in p.AccessorList.Accessors)
        {
            if (a.Body is not null || a.ExpressionBody is not null)
            {
                return (null, "must be declared as { get; } or { get; set; } without a body; the generator implements it.");
            }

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
        b.Append("    ").Append(modifiers).Append(type).Append(' ').Append(ComputedGenerator.Escape(name)).Append("\n    {\n");
        b.Append("        ").Append(getModifiers).Append("get => ").Append(field).Append(";\n");
        if (setModifiers is not null)
        {
            // Assigning copies: the property keeps its one reactive collection, so readers and loops that hold it
            // stay subscribed. Later changes to the assigned collection itself are not seen.
            b.Append("        ").Append(setModifiers).Append("set => ").Append(field)
                .Append(".ReplaceAll(value ?? throw new global::System.ArgumentNullException(nameof(value)));\n");
        }

        b.Append("    }\n");
        return (b.ToString(), null);
    }

    /// <summary>A <c>[NotReactive]</c> partial property: a plain field behind it.</summary>
    public static (string? Source, string? Error) EmitPlain(PropertyDeclarationSyntax p, string type)
    {
        // An expression body leaves no accessor list, so this covers it too.
        if (p.Initializer is not null || p.AccessorList is null)
        {
            return (null, "must be declared without a body or initializer.");
        }

        if (p.Modifiers.Any(SyntaxKind.AbstractKeyword) || p.Modifiers.Any(SyntaxKind.ExternKeyword))
        {
            return (null, "cannot be abstract or extern.");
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
        b.Append("    ").Append(modifiers).Append(type).Append(' ').Append(ComputedGenerator.Escape(name)).Append("\n    {\n");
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
}
