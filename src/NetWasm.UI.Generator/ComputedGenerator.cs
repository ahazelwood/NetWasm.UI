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
/// can't change code written in a C# file, so the property is partial and the formula is a method; in a <c>.nwui</c>
/// <c>@code</c> block the template generator caches the property as written instead (see TemplateReactive).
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
            return Result.Failed(location, $"[Computed] property '{name}' in a C# file must be partial with its formula in a method, since a generator can't change code you wrote: {form} (In a .nwui @code block, write [Computed] public … {name} => …; instead.)");
        }

        if (syntax.AccessorList.Accessors.Count != 1 || !syntax.AccessorList.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration) || syntax.AccessorList.Accessors[0].Body is not null || syntax.AccessorList.Accessors[0].ExpressionBody is not null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' has only a getter, with no body: {form}");
        }

        if (property.IsStatic)
        {
            return Result.Failed(location, $"[Computed] property '{name}' can't be static: its cache belongs to an instance.");
        }

        // A struct copy, and the copy constructor the compiler writes for a record, copy the cache field: the copy would
        // read the original's cached value. A [Reactive] record's generated copy constructor starts a new cache instead.
        var owner = property.ContainingType;
        if (owner.IsValueType)
        {
            return Result.Failed(location, $"[Computed] property '{name}' can't be in a struct: a copy would share the original's cache. Make the type a class.");
        }

        if (owner.IsRecord && !owner.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "NetWasm.UI.Reactive.ReactiveAttribute"))
        {
            return Result.Failed(location, $"[Computed] property '{name}' is in record '{owner.Name}', which needs [Reactive]: then a 'with' copy gets its own cache instead of sharing the original's.");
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

        var header = ReactiveCollections.Headers(property.ContainingType, ct, out var depth, out var notPartial);
        if (notPartial is not null)
        {
            return Result.Failed(location, $"[Computed] property '{name}' is in '{notPartial}', which must be declared partial.");
        }

        var access = new StringBuilder();
        foreach (var m in syntax.Modifiers)
        {
            if (m.IsKind(SyntaxKind.PublicKeyword) || m.IsKind(SyntaxKind.InternalKeyword) || m.IsKind(SyntaxKind.ProtectedKeyword) || m.IsKind(SyntaxKind.PrivateKeyword))
            {
                access.Append(m.ValueText).Append(' ');
            }
        }

        var type = property.Type.ToDisplayString(TypeFormat);
        var field = "__nwComputed_" + name;
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n#pragma warning disable CS1591\n\n");
        var ns = property.ContainingNamespace;
        if (ns is { IsGlobalNamespace: false })
        {
            b.Append("namespace ").Append(ns.ToDisplayString()).Append("\n{\n");
        }

        b.Append(header);
        b.Append("    private global::NetWasm.UI.Reactive.Computed<").Append(type).Append(">? ").Append(field).Append(";\n\n");
        b.Append("    ").Append(access).Append("partial ").Append(type).Append(' ').Append(name)
            .Append(" => global::NetWasm.UI.Reactive.ComputedProperty.Get(ref ").Append(field).Append(", ").Append(method).Append(");\n");
        for (var i = 0; i < depth; i++)
        {
            b.Append("}\n");
        }

        if (ns is { IsGlobalNamespace: false })
        {
            b.Append("}\n");
        }

        return new Result(ReactiveCollections.Hint(property.ContainingType, "Computed." + name), b.ToString(), null, null);
    }

    private sealed class Result : System.IEquatable<Result>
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
