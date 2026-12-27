using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>[Computed]</c> in a C# file: <c>[Computed] public partial int Total { get; }</c> with its formula in
/// <c>ComputeTotal()</c> gets an implementation that caches the formula in a <c>Computed&lt;T&gt;</c>. A generator
/// can't change code written in a C# file, so the property is partial and the formula is a method.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ComputedGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor ComputedError = new(
        "NWUI024", "Invalid [Computed] property", "{0}", "NetWasm.UI.Reactive", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var properties = context.SyntaxProvider.ForAttributeWithMetadataName(
            "NetWasm.UI.Reactive.ComputedAttribute",
            static (node, _) => node is PropertyDeclarationSyntax,
            static (ctx, ct) => Analyze(ctx, ct));

        context.RegisterSourceOutput(properties, static (spc, r) =>
        {
            if (r.Error is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(ComputedError, r.ErrorLocation, r.Error));
                return;
            }

            spc.AddSource(r.HintName, SourceText.From(r.Source, Encoding.UTF8));
        });
    }

    private static Result Analyze(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        var syntax = (PropertyDeclarationSyntax)ctx.TargetNode;
        var property = (IPropertySymbol)ctx.TargetSymbol;
        var location = syntax.Identifier.GetLocation();
        var name = property.Name;
        var method = "Compute" + name;
        var form = $"[Computed] public partial {property.Type.ToDisplayString()} {name} {{ get; }} with private {property.Type.ToDisplayString()} {method}() => …;";

        if (!syntax.Modifiers.Any(SyntaxKind.PartialKeyword) || syntax.ExpressionBody is not null || syntax.AccessorList is null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' in a C# file must be partial with its formula in a method, since a generator can't change code you wrote: {form}");
        }

        if (syntax.AccessorList.Accessors.Count != 1 || !syntax.AccessorList.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration) || syntax.AccessorList.Accessors[0].Body is not null || syntax.AccessorList.Accessors[0].ExpressionBody is not null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' has only a getter, with no body: {form}");
        }

        if (property.IsStatic)
        {
            return Result.Failed(location, $"[Computed] property '{name}' can't be static: its cache belongs to an instance.");
        }

        // A struct copy, and the copy constructor the compiler writes for a record (a 'with'), copy the cache field: the
        // copy would read the original's cached value, worked out from the original's data.
        var owner = property.ContainingType;
        if (owner.IsValueType)
        {
            return Result.Failed(location, $"[Computed] property '{name}' can't be in a struct: a copy would share the original's cache. Make the type a class.");
        }

        if (owner.TypeKind == TypeKind.Interface)
        {
            return Result.Failed(location, $"[Computed] property '{name}' can't be in interface '{owner.Name}': its cache is a field, which an interface can't hold. Put it in a class.");
        }

        if (owner.IsRecord)
        {
            return Result.Failed(location, $"[Computed] property '{name}' can't be in record '{owner.Name}': a 'with' copy would share the original's cache. Make the type a class.");
        }

        if (property.PartialImplementationPart is not null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' already has an implementation; the generator writes it. Remove the implementing declaration.");
        }

        var compute = property.ContainingType.GetMembers(method).OfType<IMethodSymbol>().FirstOrDefault(m => m.Parameters.Length == 0 && !m.IsStatic && m.TypeParameters.Length == 0);
        if (compute is null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' needs its formula in a parameterless instance method named '{method}': {form}");
        }

        var header = Headers(property.ContainingType, ct, out var depth, out var notPartial);
        if (notPartial is not null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' is in '{notPartial}', which must be declared partial.");
        }

        // The implementing part repeats every modifier of the declaring one (virtual, override, sealed, new, unsafe as well
        // as the access), or the compiler rejects the pair (CS8800).
        var modifiers = new StringBuilder();
        foreach (var m in syntax.Modifiers)
        {
            if (!m.IsKind(SyntaxKind.PartialKeyword))
            {
                modifiers.Append(m.ValueText).Append(' ');
            }
        }

        var type = property.Type.ToDisplayString(TypeFormat);
        var holder = property.ContainingType.ToDisplayString(TypeFormat);
        var field = "__nwComputed_" + name;
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n#pragma warning disable CS1591\n\n");
        var ns = property.ContainingNamespace;
        if (!ns.IsGlobalNamespace)
        {
            b.Append("namespace ").Append(ns.ToDisplayString(NamespaceFormat)).Append("\n{\n");
        }

        b.Append(header);
        b.Append("    private global::NetWasm.UI.Reactive.Computed<").Append(type).Append(">? ").Append(field).Append(";\n\n");
        // A static lambda that takes the holder, not the method group: converting ComputeX to a Func would allocate a
        // delegate on every read, cache hit or not, while a static lambda is one cached delegate per type.
        b.Append("    ").Append(modifiers).Append("partial ").Append(type).Append(' ').Append(Escape(name))
            .Append(" => global::NetWasm.UI.Reactive.ComputedProperty.Get(this, ref ").Append(field)
            .Append(", static holder => ((").Append(holder).Append(")holder).").Append(method).Append("());\n");
        for (var i = 0; i < depth; i++)
        {
            b.Append("}\n");
        }

        if (!ns.IsGlobalNamespace)
        {
            b.Append("}\n");
        }

        return new Result(Hint(property.ContainingType, name), b.ToString(), null, null);
    }

    // The declarations of the type and the types it's nested in, outermost first, each opened with '{'; the name of the
    // first one that isn't partial instead, since the generated part couldn't join it. Shared with ReactiveClassGenerator.
    internal static string Headers(INamedTypeSymbol type, CancellationToken ct, out int depth, out string? notPartial)
    {
        var declarations = new StringBuilder();
        depth = 0;
        notPartial = null;
        for (var t = type; t is not null; t = t.ContainingType)
        {
            // A type that holds another is a class, struct, record or interface: a TypeDeclarationSyntax.
            var partial = false;
            foreach (var r in t.DeclaringSyntaxReferences)
            {
                partial |= ((TypeDeclarationSyntax)r.GetSyntax(ct)).Modifiers.Any(SyntaxKind.PartialKeyword);
            }

            if (!partial)
            {
                notPartial = t.Name;
                return string.Empty;
            }

            // The same kind as the declaration it joins: the [Computed] class itself, or one it is nested in.
            var kind = t.TypeKind == TypeKind.Interface ? "interface "
                : t.IsRecord ? (t.TypeKind == TypeKind.Struct ? "record struct " : "record ")
                : t.TypeKind == TypeKind.Struct ? "struct " : "class ";
            var header = new StringBuilder("partial ").Append(kind).Append(Escape(t.Name));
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

    // A name as C# source: a keyword used as a name (a property 'class', a type 'event') needs its '@'.
    internal static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    internal static readonly SymbolDisplayFormat NamespaceFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    // A file name for one property's generated part: the type's full name with anything but letters, digits, '.' and '_'
    // replaced, then the property, then a hash of the exact names. Hint names compare without case and the replacing
    // merges names, so 'X' and 'x' in one class, or 'C<T>' and 'C_T_', would otherwise get one name, and a clash makes
    // the generator fail for the whole project.
    private static string Hint(INamedTypeSymbol type, string property)
    {
        var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
        var hint = new StringBuilder();
        foreach (var c in typeName + "." + property)
        {
            hint.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
        }

        // FNV-1a over the exact characters: stable from run to run, unlike string.GetHashCode.
        var hash = 2166136261u;
        foreach (var c in typeName + "|" + property)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hint.Append(".Computed.").Append(hash.ToString("x8")).Append(".g.cs").ToString();
    }

    // Internal for its equality tests: the incremental pipeline compares results to skip unchanged ones.
    internal sealed class Result : System.IEquatable<Result>
    {
        public Result(string hintName, string source, string? error, Location? errorLocation)
        {
            HintName = hintName;
            Source = source;
            Error = error;
            ErrorLocation = errorLocation;
        }

        public string HintName { get; }

        public string Source { get; }

        public string? Error { get; }

        public Location? ErrorLocation { get; }

        public static Result Failed(Location location, string error) => new(string.Empty, string.Empty, error, location);

        public bool Equals(Result? other) =>
            other is not null && HintName == other.HintName && Source == other.Source && Error == other.Error && Equals(ErrorLocation, other.ErrorLocation);

        public override bool Equals(object? obj) => Equals(obj as Result);

        public override int GetHashCode() => (HintName + "|" + Source + "|" + Error).GetHashCode();
    }
}
