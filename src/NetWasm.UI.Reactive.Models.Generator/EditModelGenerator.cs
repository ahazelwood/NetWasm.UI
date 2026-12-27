using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace NetWasm.UI.Reactive.Models.Generator;

/// <summary>
/// <c>[EditModel(typeof(Source))] partial class SourceEdit;</c>: a reactive, editable copy of a plain type. Every public readable
/// property of the source becomes a signal-backed property of the edit model (a nested edit model, a <c>SignalList</c> or a
/// <c>SignalDictionary</c> where the type calls for one), plus <c>From</c>, <c>Apply</c>, <c>ToDto</c> and change
/// tracking. All edit models of the compilation are known together, so a property whose type has an edit model uses it.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EditModelGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor EditModelError = new(
        "NWUI022", "Invalid [EditModel]", "{0}", "NetWasm.UI.Reactive.Models", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NotConstructible = new(
        "NWUI023", "[EditModel] source can't be rebuilt", "{0}", "NetWasm.UI.Reactive.Models", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    // How deep From/Apply/Differs follow nested edit models: deeper is taken for a cycle in the data.
    internal const int MaxDepth = 64;

    // The members every edit model gets. All of them are taken even when ToDto() and change tracking are left out
    // (NWUI023), so that a source that becomes rebuildable later doesn't turn into an error.
    private static readonly HashSet<string> GeneratedNames = new()
    {
        "From", "Apply", "ToDto", "IsDirty", "ChangedMembers", "AcceptChanges", "RevertChanges",
    };

    private static readonly SymbolDisplayFormat NamespaceFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider.ForAttributeWithMetadataName(
            "NetWasm.UI.Reactive.Models.EditModelAttribute",
            static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
            static (ctx, ct) => Read(ctx, ct)).Collect();

        context.RegisterSourceOutput(models, static (spc, all) => Emit(spc, all));
    }

    // --- Reading: everything as strings, so the incremental pipeline can compare results -------------------------

    internal static EditInfo Read(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        var model = (INamedTypeSymbol)ctx.TargetSymbol;
        var syntax = (TypeDeclarationSyntax)ctx.TargetNode;
        var location = syntax.Identifier.GetLocation();
        var modelName = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var header = Headers(model, ct, out var depth, out var notPartial);
        var hint = Hint(model, "EditModel");
        var ns = model.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString(NamespaceFormat) : string.Empty;

        if (notPartial is not null)
        {
            return EditInfo.Failed(modelName, location, $"[EditModel] class '{model.Name}' is in or is '{notPartial}', which must be declared partial.");
        }

        // A record compares by value, and the signals and collections behind its properties would make two equal
        // records unequal (the reason [Reactive] takes classes only too).
        if (model.IsRecord)
        {
            return EditInfo.Failed(modelName, location, $"[EditModel] '{model.Name}' must be a class, not a record: the signals behind its properties would break a record's value equality.");
        }

        if (model.TypeParameters.Length > 0)
        {
            return EditInfo.Failed(modelName, location, $"[EditModel] class '{model.Name}' cannot be generic.");
        }

        var arguments = ctx.Attributes[0].ConstructorArguments;
        if (arguments.Length != 1 || arguments[0].Value is not INamedTypeSymbol source || source.TypeKind == TypeKind.Error)
        {
            return EditInfo.Failed(modelName, location, $"[EditModel] on '{model.Name}' needs a class or record type: [EditModel(typeof(OrderDto))].");
        }

        // Classes and record classes only: a struct source is copied by value anyway, so a [Reactive] property of its
        // type, replaced whole, already does what an edit model would.
        if (source.IsUnboundGenericType || source.TypeKind != TypeKind.Class)
        {
            return EditInfo.Failed(modelName, location, $"[EditModel] source '{source.ToDisplayString()}' must be a class or record class, not a struct, open generic, interface or enum. For a struct, use a [Reactive] property of its type and replace it whole.");
        }

        // Public readable instance properties, the most derived one of each name.
        var members = new List<MemberInfo>();
        var properties = new List<IPropertySymbol>();
        var names = new HashSet<string>();
        for (var t = source; t is not null && t.SpecialType != SpecialType.System_Object && t.SpecialType != SpecialType.System_ValueType; t = t.BaseType)
        {
            foreach (var m in t.GetMembers())
            {
                if (m is not IPropertySymbol p || p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public ||
                    p.GetMethod is not { DeclaredAccessibility: Accessibility.Public } || !names.Add(p.Name))
                {
                    // A record's compiler-made EqualityContract is protected or private, so never data here either.
                    continue;
                }

                if (GeneratedNames.Contains(p.Name))
                {
                    return EditInfo.Failed(modelName, location, $"[EditModel] source '{source.Name}' has a property '{p.Name}', but every edit model has a member of that name itself. Write this model by hand, as a [Reactive] class.");
                }

                if (p.Name == model.Name)
                {
                    return EditInfo.Failed(modelName, location, $"[EditModel] source '{source.Name}' has a property '{p.Name}', and a class can't have a member with its own name. Give the edit model another name.");
                }

                members.Add(Describe(p));
                properties.Add(p);
            }
        }

        // How ToDto() builds the source: the public constructor whose parameters all name properties (by name, any
        // case, and the same type), taking the most of them; the rest through public set or init accessors.
        IMethodSymbol? best = null;
        foreach (var c in source.InstanceConstructors)
        {
            if (c.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            var ok = true;
            foreach (var param in c.Parameters)
            {
                var match = PropertyFor(param, properties);
                ok &= match >= 0 && SymbolEqualityComparer.Default.Equals(properties[match].Type.WithNullableAnnotation(NullableAnnotation.None), param.Type.WithNullableAnnotation(NullableAnnotation.None));
            }

            // A record's copy constructor is protected or private, so skipped above. A public one taking the type itself
            // names a property of that type (a node's parent) like any other parameter, and is matched like one.
            if (ok && (best is null || c.Parameters.Length > best.Parameters.Length))
            {
                best = c;
            }
        }

        var ctorArgs = new List<string>();
        var buildError = source.IsAbstract ? $"'{source.Name}' is abstract"
            : best is null ? $"'{source.Name}' has no public constructor whose parameters are its properties" : null;
        if (best is not null)
        {
            foreach (var param in best.Parameters)
            {
                ctorArgs.Add(properties[PropertyFor(param, properties)].Name);
            }

            for (var i = 0; i < members.Count; i++)
            {
                var inCtor = ctorArgs.Contains(members[i].Name);
                var writable = properties[i].SetMethod is { DeclaredAccessibility: Accessibility.Public };
                if (!inCtor && !writable)
                {
                    buildError ??= $"'{source.Name}.{members[i].Name}' is neither a constructor parameter nor publicly settable";
                }

                members[i] = members[i].WithBuild(inCtor ? MemberBuild.Constructor : writable ? MemberBuild.Initializer : MemberBuild.None);
            }
        }

        return new EditInfo(
            modelName,
            model.Name,
            source.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            source.Name,
            ns,
            header,
            depth,
            hint,
            members.ToImmutableArray(),
            ctorArgs.ToImmutableArray(),
            buildError,
            null,
            location);
    }

    // A name as C# source: a keyword used as a name (a property 'class') needs its '@'.
    private static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    // The index of the property a constructor parameter sets, or -1: the one of the same name, else one that differs in
    // case. Only properties the edit model has too: a private one can't be read to pass its value.
    private static int PropertyFor(IParameterSymbol parameter, List<IPropertySymbol> properties)
    {
        var exact = properties.FindIndex(p => p.Name == parameter.Name);
        return exact >= 0 ? exact : properties.FindIndex(p => string.Equals(p.Name, parameter.Name, System.StringComparison.OrdinalIgnoreCase));
    }

    private static MemberInfo Describe(IPropertySymbol p)
    {
        var type = p.Type;
        string Display(ITypeSymbol t) => t.ToDisplayString(TypeFormat);
        string Key(ITypeSymbol t) => t.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            return new MemberInfo(p.Name, Display(type), Shape.Array, Display(array.ElementType), Key(array.ElementType), string.Empty);
        }

        if (type is INamedTypeSymbol { IsGenericType: true } named && Collections.TryGetValue(named.ConstructedFrom.ToDisplayString(), out var shape))
        {
            var args = named.TypeArguments;
            return shape == Shape.List
                ? new MemberInfo(p.Name, Display(type), Shape.List, Display(args[0]), Key(args[0]), string.Empty)
                : new MemberInfo(p.Name, Display(type), Shape.Dictionary, Display(args[1]), Key(args[1]), Display(args[0]));
        }

        return new MemberInfo(p.Name, Display(type), Shape.Value, Display(type), Key(type), string.Empty);
    }

    // The collection types a member is copied item by item as, by their generic definition's name: one lookup.
    private static readonly Dictionary<string, Shape> Collections = new()
    {
        ["System.Collections.Generic.List<T>"] = Shape.List,
        ["System.Collections.Generic.IList<T>"] = Shape.List,
        ["System.Collections.Generic.ICollection<T>"] = Shape.List,
        ["System.Collections.Generic.IReadOnlyList<T>"] = Shape.List,
        ["System.Collections.Generic.IReadOnlyCollection<T>"] = Shape.List,
        ["System.Collections.Generic.IEnumerable<T>"] = Shape.List,
        ["System.Collections.Generic.Dictionary<TKey, TValue>"] = Shape.Dictionary,
        ["System.Collections.Generic.IDictionary<TKey, TValue>"] = Shape.Dictionary,
        ["System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"] = Shape.Dictionary,
    };

    // --- Emitting --------------------------------------------------------------------------------------------------

    private static void Emit(SourceProductionContext spc, ImmutableArray<EditInfo> all)
    {
        // Which source types have an edit model, and which edit models can rebuild their source (ToDto). An edit model whose members
        // hold another edit model can only rebuild if that one can: settle it by dropping edit models until nothing changes,
        // at most once per model.
        var modelOf = new Dictionary<string, EditInfo>();
        foreach (var v in all)
        {
            if (v.Error is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(EditModelError, v.Location, v.Error));
                continue;
            }

            if (modelOf.TryGetValue(v.SourceKey, out var other))
            {
                spc.ReportDiagnostic(Diagnostic.Create(EditModelError, v.Location, $"'{v.SourceName}' already has an edit model, '{other.Name}'. One edit model per type."));
                continue;
            }

            modelOf[v.SourceKey] = v;
        }

        var buildable = new HashSet<string>(modelOf.Values.Where(v => v.BuildError is null).Select(v => v.SourceKey));
        for (var round = 0; round < modelOf.Count; round++)
        {
            var dropped = false;
            foreach (var v in modelOf.Values)
            {
                if (buildable.Contains(v.SourceKey) && v.Members.Any(m => modelOf.ContainsKey(m.ElementKey) && !buildable.Contains(m.ElementKey)))
                {
                    buildable.Remove(v.SourceKey);
                    dropped = true;
                }
            }

            if (!dropped)
            {
                break;
            }
        }

        foreach (var v in modelOf.Values)
        {
            var canBuild = buildable.Contains(v.SourceKey);
            if (!canBuild)
            {
                var why = v.BuildError ?? "an edit model it holds can't rebuild its own source";
                spc.ReportDiagnostic(Diagnostic.Create(NotConstructible, v.Location,
                    $"[EditModel] '{v.Name}' can't rebuild '{v.SourceName}': {why}. ToDto, IsDirty, ChangedMembers, AcceptChanges and RevertChanges are not generated."));
            }

            spc.AddSource(v.Hint, SourceText.From(Source(v, modelOf, canBuild), Encoding.UTF8));
        }
    }

    private static string Source(EditInfo v, Dictionary<string, EditInfo> modelOf, bool canBuild)
    {
        const string R = "global::NetWasm.UI.Reactive.";
        const string G = "global::System.Collections.Generic.";
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n#pragma warning disable CS1591, CS8601, CS8602, CS8604, CS8618, CS8625\n\n");
        if (v.Namespace.Length > 0)
        {
            b.Append("namespace ").Append(v.Namespace).Append("\n{\n");
        }

        b.Append(v.Header);
        var src = v.SourceType;

        // Members. A value member also gets its signal as <c>NameSignal</c>, as a [Reactive] property does, so a
        // template can @bind it without model binding; skipped where the source has a member of that name.
        var names = new HashSet<string>();
        foreach (var m in v.Members)
        {
            names.Add(m.Name);
        }

        foreach (var m in v.Members)
        {
            var nested = modelOf.TryGetValue(m.ElementKey, out var nv) ? nv.FullName : null;
            var field = "__nwEdit_" + m.Name;
            switch (m.Shape)
            {
                case Shape.Value when nested is not null:
                    b.Append("    private readonly ").Append(R).Append("Signal<").Append(nested).Append("?> ").Append(field).Append(" = new(null);\n");
                    b.Append("    /// <summary>The edit model of <c>").Append(v.SourceName).Append('.').Append(m.Name).Append("</c>.</summary>\n");
                    b.Append("    public ").Append(nested).Append("? ").Append(m.Code).Append(" { get => ").Append(field).Append(".Value; set => ").Append(field).Append(".Value = value; }\n\n");
                    break;
                case Shape.Value:
                    b.Append("    private readonly ").Append(R).Append("Signal<").Append(m.Type).Append("> ").Append(field).Append(" = new(default!);\n");
                    b.Append("    public ").Append(m.Type).Append(' ').Append(m.Code).Append(" { get => ").Append(field).Append(".Value; set => ").Append(field).Append(".Value = value; }\n\n");
                    if (!names.Contains(m.Name + "Signal"))
                    {
                        b.Append("    /// <summary>The signal behind <see cref=\"").Append(m.Code).Append("\"/>.</summary>\n");
                        b.Append("    public ").Append(R).Append("Signal<").Append(m.Type).Append("> ").Append(m.Name).Append("Signal => ").Append(field).Append(";\n\n");
                    }

                    break;
                case Shape.List or Shape.Array:
                    b.Append("    public ").Append(R).Append("SignalList<").Append(nested ?? m.Element).Append("> ").Append(m.Code).Append(" { get; } = new();\n\n");
                    break;
                case Shape.Dictionary:
                    b.Append("    public ").Append(R).Append("SignalDictionary<").Append(m.KeyType).Append(", ").Append(nested ?? m.Element).Append("> ").Append(m.Code).Append(" { get; } = new();\n\n");
                    break;
            }
        }

        // From and Apply.
        b.Append("    /// <summary>An edit model showing <paramref name=\"source\"/>; its values are the accepted ones.</summary>\n");
        b.Append("    public static ").Append(v.FullName).Append(" From(").Append(src).Append(" source) => __nwFrom(source, 0);\n\n");
        b.Append("    internal static ").Append(v.FullName).Append(" __nwFrom(").Append(src).Append(" source, int depth)\n    {\n");
        b.Append("        var model = new ").Append(v.FullName).Append("();\n        model.__nwApply(source, depth);\n");
        if (canBuild)
        {
            b.Append("        if (depth == 0)\n        {\n            model.AcceptChanges();\n        }\n");
        }

        b.Append("        return model;\n    }\n\n");
        b.Append("    /// <summary>Copies <paramref name=\"source\"/> in, in one update. Only members whose value differs notify, so after a refresh only what changed renders again.</summary>\n");
        b.Append("    public void Apply(").Append(src).Append(" source) => __nwApply(source, 0);\n\n");
        b.Append("    internal void __nwApply(").Append(src).Append(" source, int depth)\n    {\n");
        b.Append("        if (source is null)\n        {\n            throw new global::System.ArgumentNullException(nameof(source));\n        }\n\n");

        AppendDepthCheck(b, v);
        // Untracked: the copying reads the edit model to write only what differs. An effect that refreshes a model must not
        // subscribe to that model, or the user's next edit would run it again and be overwritten. RevertChanges gets this too.
        b.Append("        ").Append(R).Append("Scheduler.Untracked(() => ").Append(R).Append("Scheduler.Batch(() =>\n        {\n");
        foreach (var m in v.Members)
        {
            var nested = modelOf.TryGetValue(m.ElementKey, out var nv) ? nv.FullName : null;
            switch (m.Shape)
            {
                case Shape.Value when nested is not null:
                    b.Append("            { var s = source.").Append(m.Code).Append("; if (s is null) { ").Append(m.This).Append(" = null; } else if (").Append(m.This)
                        .Append(" is null) { ").Append(m.This).Append(" = ").Append(nested).Append(".__nwFrom(s, depth + 1); } else { ").Append(m.This).Append(".__nwApply(s, depth + 1); } }\n");
                    break;
                case Shape.Value:
                    b.Append("            ").Append(m.This).Append(" = source.").Append(m.Code).Append(";\n");
                    break;
                case Shape.List or Shape.Array:
                    // Positional: index i of the source goes to index i of the list, so an unchanged item writes
                    // nothing, an edited one notifies only itself, and the tail is added or removed.
                    b.Append("            {\n                var list = ").Append(m.This).Append(";\n                var i = 0;\n");
                    b.Append("                if (source.").Append(m.Code).Append(" is { } items)\n                {\n                    foreach (var x in items)\n                    {\n");
                    if (nested is not null)
                    {
                        b.Append("                        if (i < list.Count && list.Peek(i) is { } existing && x is not null) { existing.__nwApply(x, depth + 1); }\n");
                        b.Append("                        else if (i < list.Count) { list[i] = x is null ? null! : ").Append(nested).Append(".__nwFrom(x, depth + 1); }\n");
                        b.Append("                        else { list.Add(x is null ? null! : ").Append(nested).Append(".__nwFrom(x, depth + 1)); }\n");
                    }
                    else
                    {
                        b.Append("                        if (i < list.Count) { list[i] = x; } else { list.Add(x); }\n");
                    }

                    b.Append("                        i++;\n                    }\n                }\n\n");
                    b.Append("                while (list.Peek().Count > i)\n                {\n                    list.RemoveAt(list.Peek().Count - 1);\n                }\n            }\n");
                    break;
                case Shape.Dictionary:
                    if (nested is null)
                    {
                        b.Append("            ").Append(m.This).Append(".ReplaceAll((").Append(G).Append("IEnumerable<").Append(G).Append("KeyValuePair<").Append(m.KeyType).Append(", ").Append(m.Element)
                            .Append(">>?)source.").Append(m.Code).Append(" ?? global::System.Array.Empty<").Append(G).Append("KeyValuePair<").Append(m.KeyType).Append(", ").Append(m.Element).Append(">>());\n");
                    }
                    else
                    {
                        b.Append("            {\n                var map = ").Append(m.This).Append(";\n                var s = source.").Append(m.Code).Append(";\n");
                        // By the map's own comparer, not the source's: to a source that ignores case, a key it now writes
                        // in another case is still there, and the entry under the old spelling would stay.
                        b.Append("                var keep = new ").Append(G).Append("HashSet<").Append(m.KeyType).Append(">();\n");
                        b.Append("                if (s is not null) { foreach (var pair in s) { keep.Add(pair.Key); } }\n\n");
                        b.Append("                foreach (var key in new ").Append(G).Append("List<").Append(m.KeyType).Append(">(map.Keys))\n                {\n                    if (!keep.Contains(key)) { map.Remove(key); }\n                }\n\n");
                        b.Append("                if (s is not null)\n                {\n                    foreach (var pair in s)\n                    {\n");
                        b.Append("                        if (map.TryPeek(pair.Key, out var existing) && existing is not null && pair.Value is not null) { existing.__nwApply(pair.Value, depth + 1); }\n");
                        b.Append("                        else { map[pair.Key] = pair.Value is null ? null! : ").Append(nested).Append(".__nwFrom(pair.Value, depth + 1); }\n");
                        b.Append("                    }\n                }\n            }\n");
                    }

                    break;
            }
        }

        b.Append("        }));\n    }\n\n");

        if (canBuild)
        {
            AppendBuild(b, v, modelOf);
            AppendTracking(b, v, modelOf);
        }

        for (var i = 0; i < v.Depth; i++)
        {
            b.Append("}\n");
        }

        if (v.Namespace.Length > 0)
        {
            b.Append("}\n");
        }

        return b.ToString();
    }

    private static void AppendDepthCheck(StringBuilder b, EditInfo v)
    {
        b.Append("        if (depth > ").Append(MaxDepth).Append(")\n        {\n");
        b.Append("            throw new global::System.InvalidOperationException(\"").Append(v.Name).Append(": '").Append(v.SourceName)
            .Append("' is nested more than ").Append(MaxDepth).Append(" levels deep, or refers back to itself.\");\n        }\n\n");
    }

    // ToDto: the constructor's arguments, then an object initializer for the rest. Collections are copied into the
    // type the source declares (a List<T> for list interfaces, an array for arrays, a Dictionary for dictionaries).
    private static void AppendBuild(StringBuilder b, EditInfo v, Dictionary<string, EditInfo> modelOf)
    {
        b.Append("    /// <summary>A new <c>").Append(v.SourceName).Append("</c> with the edit model's current values (nested edit models and collections copied).</summary>\n");
        b.Append("    public ").Append(v.SourceType).Append(" ToDto() => __nwToDto(0);\n\n");
        b.Append("    internal ").Append(v.SourceType).Append(" __nwToDto(int depth)\n    {\n");
        AppendDepthCheck(b, v);
        b.Append("        return new ").Append(v.SourceType).Append('(');
        for (var i = 0; i < v.CtorArgs.Length; i++)
        {
            var m = v.Members.First(x => x.Name == v.CtorArgs[i]);
            b.Append(i == 0 ? string.Empty : ", ").Append(Copy(m, modelOf));
        }

        b.Append(')');
        var init = v.Members.Where(m => m.Build == MemberBuild.Initializer).ToList();
        if (init.Count > 0)
        {
            b.Append("\n        {\n");
            foreach (var m in init)
            {
                b.Append("            ").Append(m.Code).Append(" = ").Append(Copy(m, modelOf)).Append(",\n");
            }

            b.Append("        }");
        }

        b.Append(";\n    }\n\n");
    }

    private static string Copy(MemberInfo m, Dictionary<string, EditInfo> modelOf)
    {
        var nested = modelOf.ContainsKey(m.ElementKey);
        var item = nested ? "(x is null ? null! : x.__nwToDto(depth + 1))" : "x";
        switch (m.Shape)
        {
            case Shape.Value:
                return nested ? "(" + m.This + " is null ? null! : " + m.This + ".__nwToDto(depth + 1))" : m.This;
            case Shape.Array:
                return "__nwArray(" + m.This + ", x => " + item + ")";
            case Shape.List:
                return "__nwList(" + m.This + ", x => " + item + ")";
            default:
                return "__nwDictionary(" + m.This + ", x => " + item + ")";
        }
    }

    // IsDirty and ChangedMembers compare the edit model with the snapshot taken by AcceptChanges, deeply: replacing a nested
    // edit model with an equal one is not a change, and editing an item inside a list is.
    private static void AppendTracking(StringBuilder b, EditInfo v, Dictionary<string, EditInfo> modelOf)
    {
        const string R = "global::NetWasm.UI.Reactive.";
        const string G = "global::System.Collections.Generic.";
        b.Append("    // The values last accepted (From, AcceptChanges), as a source object: what IsDirty compares against.\n");
        b.Append("    private readonly ").Append(R).Append("Signal<").Append(v.SourceType).Append("?> __nwAccepted = new(default, ").Append(G).Append("EqualityComparer<").Append(v.SourceType).Append("?>.Default);\n\n");
        b.Append("    /// <summary>Whether any value differs from the accepted ones. Tracked.</summary>\n");
        b.Append("    public bool IsDirty => ChangedMembers.Count > 0;\n\n");
        b.Append("    /// <summary>The names of the members whose value differs from the accepted ones (a PATCH body, an \"unsaved changes\" prompt). Tracked.</summary>\n");
        b.Append("    public ").Append(G).Append("IReadOnlyList<string> ChangedMembers\n    {\n        get\n        {\n");
        b.Append("            var accepted = __nwAccepted.Value;\n            var changed = new ").Append(G).Append("List<string>();\n");
        b.Append("            if (accepted is null)\n            {\n                return changed;\n            }\n\n");
        foreach (var m in v.Members)
        {
            b.Append("            if (__nwDiffers_").Append(m.Name).Append("(accepted, 0)) { changed.Add(\"").Append(m.Name).Append("\"); }\n");
        }

        b.Append("            return changed;\n        }\n    }\n\n");
        b.Append("    /// <summary>Makes the current values the accepted ones (after a successful save).</summary>\n");
        // Untracked, as Apply is: an effect that accepts after a save must not accept every later edit as well.
        // Nothing is written when nothing differs, so an effect that also reads IsDirty settles. Null first, because the signal
        // skips a value that equals the one it has: a source with an Equals of its own (by id) would never be replaced.
        b.Append("    public void AcceptChanges() => ").Append(R).Append("Scheduler.Untracked(() => ").Append(R).Append("Scheduler.Batch(() =>\n    {\n");
        b.Append("        if (__nwAccepted.Peek() is { } accepted && !__nwDiffers(accepted, 0))\n        {\n            return;\n        }\n\n");
        b.Append("        var current = __nwToDto(0);\n        __nwAccepted.Value = null;\n        __nwAccepted.Value = current;\n    }));\n\n");
        b.Append("    /// <summary>Puts the accepted values back (a cancel button).</summary>\n");
        b.Append("    public void RevertChanges()\n    {\n        var accepted = ").Append("__nwAccepted.Peek();\n");
        b.Append("        if (accepted is not null)\n        {\n            __nwApply(accepted, 0);\n        }\n    }\n\n");

        // Deep comparison with a source object, used for nested edit models too.
        b.Append("    internal bool __nwDiffers(").Append(v.SourceType).Append(" other, int depth)\n    {\n");
        AppendDepthCheck(b, v);
        b.Append("        return ");
        for (var i = 0; i < v.Members.Length; i++)
        {
            b.Append(i == 0 ? string.Empty : "\n            || ").Append("__nwDiffers_").Append(v.Members[i].Name).Append("(other, depth)");
        }

        b.Append(v.Members.Length == 0 ? "false;\n    }\n\n" : ";\n    }\n\n");
        foreach (var m in v.Members)
        {
            var nested = modelOf.ContainsKey(m.ElementKey);
            b.Append("    private bool __nwDiffers_").Append(m.Name).Append('(').Append(v.SourceType).Append(" other, int depth)\n    {\n");
            switch (m.Shape)
            {
                case Shape.Value when nested:
                    b.Append("        var mine = ").Append(m.This).Append(";\n        var theirs = other.").Append(m.Code).Append(";\n");
                    b.Append("        return (mine is null) != (theirs is null) || (mine is not null && mine.__nwDiffers(theirs!, depth + 1));\n");
                    break;
                case Shape.Value:
                    b.Append("        return !").Append(G).Append("EqualityComparer<").Append(m.Type).Append(">.Default.Equals(").Append(m.This).Append(", other.").Append(m.Code).Append(");\n");
                    break;
                case Shape.List or Shape.Array:
                    b.Append("        var list = ").Append(m.This).Append(";\n        var i = 0;\n");
                    b.Append("        if (other.").Append(m.Code).Append(" is { } items)\n        {\n            foreach (var x in items)\n            {\n");
                    b.Append("                if (i >= list.Count) { return true; }\n");
                    b.Append(nested
                        ? "                var mine = list[i];\n                if ((mine is null) != (x is null) || (mine is not null && mine.__nwDiffers(x!, depth + 1))) { return true; }\n"
                        : "                if (!" + G + "EqualityComparer<" + m.Element + ">.Default.Equals(list[i], x)) { return true; }\n");
                    b.Append("                i++;\n            }\n        }\n\n        return i != list.Count;\n");
                    break;
                default:
                    b.Append("        var map = ").Append(m.This).Append(";\n        var theirs = other.").Append(m.Code).Append(";\n");
                    b.Append("        if (theirs is null) { return map.Count != 0; }\n        if (theirs.Count != map.Count) { return true; }\n");
                    b.Append("        foreach (var pair in theirs)\n        {\n            if (!map.TryGetValue(pair.Key, out var mine)) { return true; }\n");
                    b.Append(nested
                        ? "            if ((mine is null) != (pair.Value is null) || (mine is not null && mine.__nwDiffers(pair.Value!, depth + 1))) { return true; }\n"
                        : "            if (!" + G + "EqualityComparer<" + m.Element + ">.Default.Equals(mine, pair.Value)) { return true; }\n");
                    b.Append("        }\n\n        return false;\n");
                    break;
            }

            b.Append("    }\n\n");
        }

        // Copy helpers for ToDto: one pass each, sized up front.
        b.Append("    private static ").Append(G).Append("List<TOut> __nwList<TIn, TOut>(").Append(R).Append("SignalList<TIn> items, global::System.Func<TIn, TOut> map)\n    {\n");
        b.Append("        var result = new ").Append(G).Append("List<TOut>(items.Count);\n        foreach (var x in items) { result.Add(map(x)); }\n        return result;\n    }\n\n");
        b.Append("    private static TOut[] __nwArray<TIn, TOut>(").Append(R).Append("SignalList<TIn> items, global::System.Func<TIn, TOut> map)\n    {\n");
        b.Append("        var result = new TOut[items.Count];\n        for (var i = 0; i < result.Length; i++) { result[i] = map(items[i]); }\n        return result;\n    }\n\n");
        b.Append("    private static ").Append(G).Append("Dictionary<TKey, TOut> __nwDictionary<TKey, TIn, TOut>(").Append(R).Append("SignalDictionary<TKey, TIn> items, global::System.Func<TIn, TOut> map)\n        where TKey : notnull\n    {\n");
        b.Append("        var result = new ").Append(G).Append("Dictionary<TKey, TOut>(items.Count);\n        foreach (var pair in items) { result.Add(pair.Key, map(pair.Value)); }\n        return result;\n    }\n");
    }

    /// <summary>The partial declarations of <paramref name="type"/> and the types around it, outermost first.</summary>
    private static string Headers(INamedTypeSymbol type, CancellationToken ct, out int depth, out string? notPartial)
    {
        var declarations = new StringBuilder();
        depth = 0;
        notPartial = null;
        for (var t = type; t is not null; t = t.ContainingType)
        {
            var partial = false;
            foreach (var r in t.DeclaringSyntaxReferences)
            {
                // The model and the types around it are classes, structs, records or interfaces: type declarations.
                if (((TypeDeclarationSyntax)r.GetSyntax(ct)).Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    partial = true;
                }
            }

            if (!partial)
            {
                notPartial = t.Name;
                return string.Empty;
            }

            var header = new StringBuilder("partial ").Append(t.IsRecord ? "record " : t.TypeKind == TypeKind.Struct ? "struct " : t.TypeKind == TypeKind.Interface ? "interface " : "class ").Append(Escape(t.Name));
            if (t.TypeParameters.Length > 0)
            {
                header.Append('<');
                for (var i = 0; i < t.TypeParameters.Length; i++)
                {
                    header.Append(i == 0 ? string.Empty : ", ").Append(Escape(t.TypeParameters[i].Name));
                }

                header.Append('>');
            }

            declarations.Insert(0, header.Append('\n').Append("{\n").ToString());
            depth++;
        }

        return declarations.ToString();
    }

    /// <summary>A hint name from the type's full name: <c>Shop.OrderEdit.EditModel.g.cs</c>.</summary>
    private static string Hint(INamedTypeSymbol type, string suffix)
    {
        var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
        var hint = new StringBuilder();
        foreach (var c in typeName)
        {
            hint.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
        }

        return hint.Append('.').Append(suffix).Append(".g.cs").ToString();
    }

    // --- Model ----------------------------------------------------------------------------------------------------

    internal enum Shape
    {
        Value,
        List,
        Array,
        Dictionary,
    }

    internal enum MemberBuild
    {
        None,
        Constructor,
        Initializer,
    }

    internal sealed class MemberInfo : System.IEquatable<MemberInfo>
    {
        public MemberInfo(string name, string type, Shape shape, string element, string elementKey, string keyType, MemberBuild build = MemberBuild.None)
        {
            Name = name;
            Type = type;
            Shape = shape;
            Element = element;
            ElementKey = elementKey;
            KeyType = keyType;
            Build = build;
        }

        public string Name { get; }

        /// <summary>The name as C# source, for a declaration or after a dot.</summary>
        public string Code => Escape(Name);

        /// <summary>The edit model's own property. With <c>this</c>, as a source property can be named like a parameter or a
        /// variable of the generated code (<c>source</c>, <c>list</c>).</summary>
        public string This => "this." + Code;

        /// <summary>The source property's type.</summary>
        public string Type { get; }

        public Shape Shape { get; }

        /// <summary>The item type (the value type for a dictionary; the type itself for a value).</summary>
        public string Element { get; }

        /// <summary><see cref="Element"/> without nullability, to look its edit model up.</summary>
        public string ElementKey { get; }

        public string KeyType { get; }

        public MemberBuild Build { get; }

        public MemberInfo WithBuild(MemberBuild build) => new(Name, Type, Shape, Element, ElementKey, KeyType, build);

        public bool Equals(MemberInfo? other) =>
            other is not null && Name == other.Name && Type == other.Type && Shape == other.Shape && Element == other.Element &&
            ElementKey == other.ElementKey && KeyType == other.KeyType && Build == other.Build;

        public override bool Equals(object? obj) => Equals(obj as MemberInfo);

        public override int GetHashCode() => (Name + "|" + Type).GetHashCode();
    }

    internal sealed class EditInfo : System.IEquatable<EditInfo>
    {
        public EditInfo(string fullName, string name, string sourceType, string sourceName, string ns, string header, int depth, string hint,
            ImmutableArray<MemberInfo> members, ImmutableArray<string> ctorArgs, string? buildError, string? error, Location location)
        {
            FullName = fullName;
            Name = name;
            SourceType = sourceType;
            SourceName = sourceName;
            Namespace = ns;
            Header = header;
            Depth = depth;
            Hint = hint;
            Members = members;
            CtorArgs = ctorArgs;
            BuildError = buildError;
            Error = error;
            Location = location;
        }

        public string FullName { get; }

        public string Name { get; }

        public string SourceType { get; }

        /// <summary>The source type without nullability: how edit models of it are found.</summary>
        public string SourceKey => SourceType;

        public string SourceName { get; }

        public string Namespace { get; }

        public string Header { get; }

        public int Depth { get; }

        public string Hint { get; }

        public ImmutableArray<MemberInfo> Members { get; }

        public ImmutableArray<string> CtorArgs { get; }

        public string? BuildError { get; }

        public string? Error { get; }

        public Location Location { get; }

        public static EditInfo Failed(string fullName, Location location, string error) =>
            new(fullName, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, 0, string.Empty,
                ImmutableArray<MemberInfo>.Empty, ImmutableArray<string>.Empty, null, error, location);

        public bool Equals(EditInfo? other) =>
            other is not null && FullName == other.FullName && SourceType == other.SourceType && Header == other.Header && Hint == other.Hint &&
            BuildError == other.BuildError && Error == other.Error && Members.SequenceEqual(other.Members) && CtorArgs.SequenceEqual(other.CtorArgs) &&
            Equals(Location, other.Location);

        public override bool Equals(object? obj) => Equals(obj as EditInfo);

        public override int GetHashCode() => FullName.GetHashCode();
    }
}
