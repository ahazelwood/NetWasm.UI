using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>[ReactiveView(typeof(Source))] partial class View;</c>: a reactive copy of a plain type. Every public readable
/// property of the source becomes a signal-backed property of the view (a nested view, a <c>SignalList</c> or a
/// <c>SignalDictionary</c> where the type calls for one), plus <c>From</c>, <c>Apply</c>, <c>ToDto</c> and change
/// tracking. All views of the compilation are known together, so a property whose type has a view uses it.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ReactiveViewGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor ViewError = new(
        "NWUI022", "Invalid [ReactiveView]", "{0}", "NetWasm.UI.Reactive", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NotConstructible = new(
        "NWUI023", "[ReactiveView] source can't be rebuilt", "{0}", "NetWasm.UI.Reactive", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    // How deep From/Apply/Differs follow nested views: deeper is taken for a cycle in the data.
    internal const int MaxDepth = 64;

    private static readonly SymbolDisplayFormat TypeFormat = ReactiveCollections.TypeFormat;

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var views = context.SyntaxProvider.ForAttributeWithMetadataName(
            "NetWasm.UI.Reactive.ReactiveViewAttribute",
            static (node, _) => node is ClassDeclarationSyntax,
            static (ctx, ct) => Read(ctx, ct)).Collect();

        context.RegisterSourceOutput(views, static (spc, all) => Emit(spc, all));
    }

    // --- Reading: everything as strings, so the incremental pipeline can compare results -------------------------

    internal static ViewInfo Read(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        var view = (INamedTypeSymbol)ctx.TargetSymbol;
        var syntax = (ClassDeclarationSyntax)ctx.TargetNode;
        var location = syntax.Identifier.GetLocation();
        var viewName = view.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var header = ReactiveCollections.Headers(view, ct, out var depth, out var notPartial);
        var hint = ReactiveCollections.Hint(view, "ReactiveView");
        var ns = view.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : string.Empty;

        if (notPartial is not null)
        {
            return ViewInfo.Failed(viewName, location, $"[ReactiveView] class '{view.Name}' is in or is '{notPartial}', which must be declared partial.");
        }

        if (view.TypeParameters.Length > 0)
        {
            return ViewInfo.Failed(viewName, location, $"[ReactiveView] class '{view.Name}' cannot be generic.");
        }

        var arguments = ctx.Attributes[0].ConstructorArguments;
        if (arguments.Length != 1 || arguments[0].Value is not INamedTypeSymbol source || source.TypeKind == TypeKind.Error)
        {
            return ViewInfo.Failed(viewName, location, $"[ReactiveView] on '{view.Name}' needs a class or record type: [ReactiveView(typeof(OrderDto))].");
        }

        // Classes and record classes only: a struct source is copied by value anyway, so a [Reactive] property of its
        // type, replaced whole, already does what a view would.
        if (source.IsUnboundGenericType || source.TypeKind != TypeKind.Class)
        {
            return ViewInfo.Failed(viewName, location, $"[ReactiveView] source '{source.ToDisplayString()}' must be a class or record class, not a struct, open generic, interface or enum. For a struct, use a [Reactive] property of its type and replace it whole.");
        }

        // Public readable instance properties, the most derived one of each name.
        var members = new List<MemberInfo>();
        var names = new HashSet<string>();
        for (var t = source; t is not null && t.SpecialType != SpecialType.System_Object && t.SpecialType != SpecialType.System_ValueType; t = t.BaseType)
        {
            foreach (var m in t.GetMembers())
            {
                if (m is not IPropertySymbol p || p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public ||
                    p.GetMethod is not { DeclaredAccessibility: Accessibility.Public } || !names.Add(p.Name))
                {
                    continue;
                }

                // A record's compiler-made EqualityContract is not data.
                if (p.Name == "EqualityContract" && p.IsImplicitlyDeclared)
                {
                    continue;
                }

                members.Add(Describe(p));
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
                var match = FindProperty(source, param.Name);
                ok &= match is not null && SymbolEqualityComparer.Default.Equals(match.Type.WithNullableAnnotation(NullableAnnotation.None), param.Type.WithNullableAnnotation(NullableAnnotation.None));
            }

            // A record's copy constructor takes the record itself: not a way to build one from properties.
            if (ok && (best is null || c.Parameters.Length > best.Parameters.Length) &&
                !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, source)))
            {
                best = c;
            }
        }

        var ctorArgs = new List<string>();
        var buildError = best is null ? $"'{source.Name}' has no public constructor whose parameters are its properties" : null;
        if (best is not null)
        {
            foreach (var param in best.Parameters)
            {
                ctorArgs.Add(FindProperty(source, param.Name)!.Name);
            }

            for (var i = 0; i < members.Count; i++)
            {
                var inCtor = ctorArgs.Contains(members[i].Name);
                var p = FindProperty(source, members[i].Name)!;
                var writable = p.SetMethod is { DeclaredAccessibility: Accessibility.Public };
                if (!inCtor && !writable)
                {
                    buildError ??= $"'{source.Name}.{members[i].Name}' is neither a constructor parameter nor publicly settable";
                }

                members[i] = members[i].WithBuild(inCtor ? MemberBuild.Constructor : writable ? MemberBuild.Initializer : MemberBuild.None);
            }
        }

        return new ViewInfo(
            viewName,
            view.Name,
            source.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            source.Name,
            source.IsValueType,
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

    private static IPropertySymbol? FindProperty(INamedTypeSymbol type, string name)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var m in t.GetMembers())
            {
                if (m is IPropertySymbol p && !p.IsStatic && string.Equals(p.Name, name, System.StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A declaration of the view's value members (and their <c>NameSignal</c>s) for the template generator's model
    /// binding pass, which can't see this generator's output: with it, <c>@bind="view.Title"</c> is read and assigned
    /// through a model like any other property. Never compiled into the app. Null for a view this generator rejects.
    /// </summary>
    internal static string? ProbeStub(ViewInfo v)
    {
        if (v.Error is not null)
        {
            return null;
        }

        var names = new HashSet<string>();
        foreach (var m in v.Members)
        {
            names.Add(m.Name);
        }

        var b = new StringBuilder();
        if (v.Namespace.Length > 0)
        {
            b.Append("namespace ").Append(v.Namespace).Append("\n{\n");
        }

        b.Append(v.Header);
        foreach (var m in v.Members)
        {
            if (m.Shape != Shape.Value)
            {
                continue;
            }

            b.Append("    public ").Append(m.Type).Append(' ').Append(m.Name).Append(" { get => default!; set { } }\n");
            if (!names.Contains(m.Name + "Signal"))
            {
                b.Append("    public global::NetWasm.UI.Reactive.Signal<").Append(m.Type).Append("> ").Append(m.Name).Append("Signal => default!;\n");
            }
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

    private static MemberInfo Describe(IPropertySymbol p)
    {
        var type = p.Type;
        string Display(ITypeSymbol t) => t.ToDisplayString(TypeFormat);
        string Key(ITypeSymbol t) => t.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            return new MemberInfo(p.Name, Display(type), Shape.Array, Display(array.ElementType), Key(array.ElementType), string.Empty);
        }

        if (type is INamedTypeSymbol { IsGenericType: true } named)
        {
            var args = named.TypeArguments;
            switch (named.ConstructedFrom.ToDisplayString())
            {
                case "System.Collections.Generic.List<T>":
                case "System.Collections.Generic.IList<T>":
                case "System.Collections.Generic.ICollection<T>":
                case "System.Collections.Generic.IReadOnlyList<T>":
                case "System.Collections.Generic.IReadOnlyCollection<T>":
                case "System.Collections.Generic.IEnumerable<T>":
                    return new MemberInfo(p.Name, Display(type), Shape.List, Display(args[0]), Key(args[0]), string.Empty);
                case "System.Collections.Generic.Dictionary<TKey, TValue>":
                case "System.Collections.Generic.IDictionary<TKey, TValue>":
                case "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>":
                    return new MemberInfo(p.Name, Display(type), Shape.Dictionary, Display(args[1]), Key(args[1]), Display(args[0]));
            }
        }

        return new MemberInfo(p.Name, Display(type), Shape.Value, Display(type), Key(type), string.Empty);
    }

    // --- Emitting --------------------------------------------------------------------------------------------------

    private static void Emit(SourceProductionContext spc, ImmutableArray<ViewInfo> all)
    {
        // Which source types have a view, and which views can rebuild their source (ToDto). A view whose members
        // hold another view can only rebuild if that one can: settle it by dropping views until nothing changes,
        // at most once per view.
        var viewOf = new Dictionary<string, ViewInfo>();
        foreach (var v in all)
        {
            if (v.Error is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(ViewError, v.Location, v.Error));
                continue;
            }

            if (viewOf.TryGetValue(v.SourceKey, out var other))
            {
                spc.ReportDiagnostic(Diagnostic.Create(ViewError, v.Location, $"'{v.SourceName}' already has a view, '{other.Name}'. One view per type."));
                continue;
            }

            viewOf[v.SourceKey] = v;
        }

        var buildable = new HashSet<string>(viewOf.Values.Where(v => v.BuildError is null).Select(v => v.SourceKey));
        for (var round = 0; round < viewOf.Count; round++)
        {
            var dropped = false;
            foreach (var v in viewOf.Values)
            {
                if (buildable.Contains(v.SourceKey) && v.Members.Any(m => viewOf.ContainsKey(m.ElementKey) && !buildable.Contains(m.ElementKey)))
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

        foreach (var v in viewOf.Values)
        {
            var canBuild = buildable.Contains(v.SourceKey);
            if (!canBuild)
            {
                var why = v.BuildError ?? "a view it holds can't rebuild its own source";
                spc.ReportDiagnostic(Diagnostic.Create(NotConstructible, v.Location,
                    $"[ReactiveView] '{v.Name}' can't rebuild '{v.SourceName}': {why}. ToDto, IsDirty, ChangedMembers, AcceptChanges and RevertChanges are not generated."));
            }

            spc.AddSource(v.Hint, SourceText.From(Source(v, viewOf, canBuild), Encoding.UTF8));
        }
    }

    private static string Source(ViewInfo v, Dictionary<string, ViewInfo> viewOf, bool canBuild)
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
            var nested = viewOf.TryGetValue(m.ElementKey, out var nv) ? nv.FullName : null;
            var field = "__nwView_" + m.Name;
            switch (m.Shape)
            {
                case Shape.Value when nested is not null:
                    b.Append("    private readonly ").Append(R).Append("Signal<").Append(nested).Append("?> ").Append(field).Append(" = new(null);\n");
                    b.Append("    /// <summary>The view of <c>").Append(v.SourceName).Append('.').Append(m.Name).Append("</c>.</summary>\n");
                    b.Append("    public ").Append(nested).Append("? ").Append(m.Name).Append(" { get => ").Append(field).Append(".Value; set => ").Append(field).Append(".Value = value; }\n\n");
                    break;
                case Shape.Value:
                    b.Append("    private readonly ").Append(R).Append("Signal<").Append(m.Type).Append("> ").Append(field).Append(" = new(default!);\n");
                    b.Append("    public ").Append(m.Type).Append(' ').Append(m.Name).Append(" { get => ").Append(field).Append(".Value; set => ").Append(field).Append(".Value = value; }\n\n");
                    if (!names.Contains(m.Name + "Signal"))
                    {
                        b.Append("    /// <summary>The signal behind <see cref=\"").Append(m.Name).Append("\"/>.</summary>\n");
                        b.Append("    public ").Append(R).Append("Signal<").Append(m.Type).Append("> ").Append(m.Name).Append("Signal => ").Append(field).Append(";\n\n");
                    }

                    break;
                case Shape.List or Shape.Array:
                    b.Append("    public ").Append(R).Append("SignalList<").Append(nested ?? m.Element).Append("> ").Append(m.Name).Append(" { get; } = new();\n\n");
                    break;
                case Shape.Dictionary:
                    b.Append("    public ").Append(R).Append("SignalDictionary<").Append(m.KeyType).Append(", ").Append(nested ?? m.Element).Append("> ").Append(m.Name).Append(" { get; } = new();\n\n");
                    break;
            }
        }

        // From and Apply.
        b.Append("    /// <summary>A view showing <paramref name=\"source\"/>; its values are the accepted ones.</summary>\n");
        b.Append("    public static ").Append(v.FullName).Append(" From(").Append(src).Append(" source) => __nwFrom(source, 0);\n\n");
        b.Append("    internal static ").Append(v.FullName).Append(" __nwFrom(").Append(src).Append(" source, int depth)\n    {\n");
        b.Append("        var view = new ").Append(v.FullName).Append("();\n        view.__nwApply(source, depth);\n");
        if (canBuild)
        {
            b.Append("        if (depth == 0)\n        {\n            view.AcceptChanges();\n        }\n");
        }

        b.Append("        return view;\n    }\n\n");
        b.Append("    /// <summary>Copies <paramref name=\"source\"/> in, in one update. Only members whose value differs notify, so after a refresh only what changed renders again.</summary>\n");
        b.Append("    public void Apply(").Append(src).Append(" source) => __nwApply(source, 0);\n\n");
        b.Append("    internal void __nwApply(").Append(src).Append(" source, int depth)\n    {\n");
        b.Append("        if (source is null)\n        {\n            throw new global::System.ArgumentNullException(nameof(source));\n        }\n\n");

        AppendDepthCheck(b, v);
        b.Append("        ").Append(R).Append("Scheduler.Batch(() =>\n        {\n");
        foreach (var m in v.Members)
        {
            var nested = viewOf.TryGetValue(m.ElementKey, out var nv) ? nv.FullName : null;
            switch (m.Shape)
            {
                case Shape.Value when nested is not null:
                    b.Append("            { var s = source.").Append(m.Name).Append("; if (s is null) { ").Append(m.Name).Append(" = null; } else if (").Append(m.Name)
                        .Append(" is null) { ").Append(m.Name).Append(" = ").Append(nested).Append(".__nwFrom(s, depth + 1); } else { ").Append(m.Name).Append(".__nwApply(s, depth + 1); } }\n");
                    break;
                case Shape.Value:
                    b.Append("            ").Append(m.Name).Append(" = source.").Append(m.Name).Append(";\n");
                    break;
                case Shape.List or Shape.Array:
                    // Positional: index i of the source goes to index i of the list, so an unchanged item writes
                    // nothing, an edited one notifies only itself, and the tail is added or removed.
                    b.Append("            {\n                var list = ").Append(m.Name).Append(";\n                var i = 0;\n");
                    b.Append("                if (source.").Append(m.Name).Append(" is { } items)\n                {\n                    foreach (var x in items)\n                    {\n");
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
                        b.Append("            ").Append(m.Name).Append(".ReplaceAll((").Append(G).Append("IEnumerable<").Append(G).Append("KeyValuePair<").Append(m.KeyType).Append(", ").Append(m.Element)
                            .Append(">>?)source.").Append(m.Name).Append(" ?? global::System.Array.Empty<").Append(G).Append("KeyValuePair<").Append(m.KeyType).Append(", ").Append(m.Element).Append(">>());\n");
                    }
                    else
                    {
                        b.Append("            {\n                var map = ").Append(m.Name).Append(";\n                var s = source.").Append(m.Name).Append(";\n");
                        b.Append("                var gone = new ").Append(G).Append("List<").Append(m.KeyType).Append(">();\n");
                        b.Append("                foreach (var key in new ").Append(G).Append("List<").Append(m.KeyType).Append(">(map.Keys))\n                {\n                    if (s is null || !s.ContainsKey(key)) { gone.Add(key); }\n                }\n\n");
                        b.Append("                foreach (var key in gone) { map.Remove(key); }\n");
                        b.Append("                if (s is not null)\n                {\n                    foreach (var pair in s)\n                    {\n");
                        b.Append("                        if (map.TryPeek(pair.Key, out var existing) && existing is not null && pair.Value is not null) { existing.__nwApply(pair.Value, depth + 1); }\n");
                        b.Append("                        else { map[pair.Key] = pair.Value is null ? null! : ").Append(nested).Append(".__nwFrom(pair.Value, depth + 1); }\n");
                        b.Append("                    }\n                }\n            }\n");
                    }

                    break;
            }
        }

        b.Append("        });\n    }\n\n");

        if (canBuild)
        {
            AppendBuild(b, v, viewOf);
            AppendTracking(b, v, viewOf);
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

    private static void AppendDepthCheck(StringBuilder b, ViewInfo v)
    {
        b.Append("        if (depth > ").Append(MaxDepth).Append(")\n        {\n");
        b.Append("            throw new global::System.InvalidOperationException(\"").Append(v.Name).Append(": '").Append(v.SourceName)
            .Append("' is nested more than ").Append(MaxDepth).Append(" levels deep, or refers back to itself.\");\n        }\n\n");
    }

    // ToDto: the constructor's arguments, then an object initializer for the rest. Collections are copied into the
    // type the source declares (a List<T> for list interfaces, an array for arrays, a Dictionary for dictionaries).
    private static void AppendBuild(StringBuilder b, ViewInfo v, Dictionary<string, ViewInfo> viewOf)
    {
        b.Append("    /// <summary>A new <c>").Append(v.SourceName).Append("</c> with the view's current values (nested views and collections copied).</summary>\n");
        b.Append("    public ").Append(v.SourceType).Append(" ToDto() => __nwToDto(0);\n\n");
        b.Append("    internal ").Append(v.SourceType).Append(" __nwToDto(int depth)\n    {\n");
        AppendDepthCheck(b, v);
        b.Append("        return new ").Append(v.SourceType).Append('(');
        for (var i = 0; i < v.CtorArgs.Length; i++)
        {
            var m = v.Members.First(x => x.Name == v.CtorArgs[i]);
            b.Append(i == 0 ? string.Empty : ", ").Append(Copy(m, viewOf));
        }

        b.Append(')');
        var init = v.Members.Where(m => m.Build == MemberBuild.Initializer).ToList();
        if (init.Count > 0)
        {
            b.Append("\n        {\n");
            foreach (var m in init)
            {
                b.Append("            ").Append(m.Name).Append(" = ").Append(Copy(m, viewOf)).Append(",\n");
            }

            b.Append("        }");
        }

        b.Append(";\n    }\n\n");
    }

    private static string Copy(MemberInfo m, Dictionary<string, ViewInfo> viewOf)
    {
        var nested = viewOf.ContainsKey(m.ElementKey);
        var item = nested ? "(x is null ? null! : x.__nwToDto(depth + 1))" : "x";
        switch (m.Shape)
        {
            case Shape.Value:
                return nested ? "(" + m.Name + " is null ? null! : " + m.Name + ".__nwToDto(depth + 1))" : m.Name;
            case Shape.Array:
                return "__nwArray(" + m.Name + ", x => " + item + ")";
            case Shape.List:
                return "__nwList(" + m.Name + ", x => " + item + ")";
            default:
                return "__nwDictionary(" + m.Name + ", x => " + item + ")";
        }
    }

    // IsDirty and ChangedMembers compare the view with the snapshot taken by AcceptChanges, deeply: replacing a nested
    // view with an equal one is not a change, and editing an item inside a list is.
    private static void AppendTracking(StringBuilder b, ViewInfo v, Dictionary<string, ViewInfo> viewOf)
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
        b.Append("    public void AcceptChanges() => __nwAccepted.Value = __nwToDto(0);\n\n");
        b.Append("    /// <summary>Puts the accepted values back (a cancel button).</summary>\n");
        b.Append("    public void RevertChanges()\n    {\n        var accepted = ").Append("__nwAccepted.Peek();\n");
        b.Append("        if (accepted is not null)\n        {\n            __nwApply(accepted, 0);\n        }\n    }\n\n");

        // Deep comparison with a source object, used for nested views too.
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
            var nested = viewOf.ContainsKey(m.ElementKey);
            b.Append("    private bool __nwDiffers_").Append(m.Name).Append('(').Append(v.SourceType).Append(" other, int depth)\n    {\n");
            switch (m.Shape)
            {
                case Shape.Value when nested:
                    b.Append("        var mine = ").Append(m.Name).Append(";\n        var theirs = other.").Append(m.Name).Append(";\n");
                    b.Append("        return (mine is null) != (theirs is null) || (mine is not null && mine.__nwDiffers(theirs!, depth + 1));\n");
                    break;
                case Shape.Value:
                    b.Append("        return !").Append(G).Append("EqualityComparer<").Append(m.Type).Append(">.Default.Equals(").Append(m.Name).Append(", other.").Append(m.Name).Append(");\n");
                    break;
                case Shape.List or Shape.Array:
                    b.Append("        var list = ").Append(m.Name).Append(";\n        var i = 0;\n");
                    b.Append("        if (other.").Append(m.Name).Append(" is { } items)\n        {\n            foreach (var x in items)\n            {\n");
                    b.Append("                if (i >= list.Count) { return true; }\n");
                    b.Append(nested
                        ? "                var mine = list[i];\n                if ((mine is null) != (x is null) || (mine is not null && mine.__nwDiffers(x!, depth + 1))) { return true; }\n"
                        : "                if (!" + G + "EqualityComparer<" + m.Element + ">.Default.Equals(list[i], x)) { return true; }\n");
                    b.Append("                i++;\n            }\n        }\n\n        return i != list.Count;\n");
                    break;
                default:
                    b.Append("        var map = ").Append(m.Name).Append(";\n        var theirs = other.").Append(m.Name).Append(";\n");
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

        /// <summary>The source property's type.</summary>
        public string Type { get; }

        public Shape Shape { get; }

        /// <summary>The item type (the value type for a dictionary; the type itself for a value).</summary>
        public string Element { get; }

        /// <summary><see cref="Element"/> without nullability, to look its view up.</summary>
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

    internal sealed class ViewInfo : System.IEquatable<ViewInfo>
    {
        public ViewInfo(string fullName, string name, string sourceType, string sourceName, bool sourceIsValueType, string ns, string header, int depth, string hint,
            ImmutableArray<MemberInfo> members, ImmutableArray<string> ctorArgs, string? buildError, string? error, Location location)
        {
            FullName = fullName;
            Name = name;
            SourceType = sourceType;
            SourceName = sourceName;
            SourceIsValueType = sourceIsValueType;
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

        /// <summary>The source type without nullability: how views of it are found.</summary>
        public string SourceKey => SourceType;

        public string SourceName { get; }

        public bool SourceIsValueType { get; }

        public string Namespace { get; }

        public string Header { get; }

        public int Depth { get; }

        public string Hint { get; }

        public ImmutableArray<MemberInfo> Members { get; }

        public ImmutableArray<string> CtorArgs { get; }

        public string? BuildError { get; }

        public string? Error { get; }

        public Location Location { get; }

        public static ViewInfo Failed(string fullName, Location location, string error) =>
            new(fullName, string.Empty, string.Empty, string.Empty, false, string.Empty, string.Empty, 0, string.Empty,
                ImmutableArray<MemberInfo>.Empty, ImmutableArray<string>.Empty, null, error, location);

        public bool Equals(ViewInfo? other) =>
            other is not null && FullName == other.FullName && SourceType == other.SourceType && Header == other.Header && Hint == other.Hint &&
            BuildError == other.BuildError && Error == other.Error && Members.SequenceEqual(other.Members) && CtorArgs.SequenceEqual(other.CtorArgs) &&
            Equals(Location, other.Location);

        public override bool Equals(object? obj) => Equals(obj as ViewInfo);

        public override int GetHashCode() => FullName.GetHashCode();
    }
}
