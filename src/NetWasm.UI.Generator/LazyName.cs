using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// What the plain name <c>Lazy</c> means in a template. A component tag compiles to <c>new Lazy</c>, and every template
/// imports <c>NetWasm.UI</c>, whose own <c>Lazy</c> is the built-in view. So <c>&lt;Lazy piece="…"&gt;</c> can only make a
/// component of that name where C# finds it before the imported namespaces: in the template's namespace or one around
/// it, or through an alias (<c>@using Lazy = Kit.Lazy</c>). A namespace imported with <c>@using</c> would only make the
/// name ambiguous (CS0104).
/// </summary>
/// <remarks>
/// The types are kept as one string, which the incremental pipeline compares cheaply: entries separated by <c>|</c>,
/// each a full name with its number of type parameters (<c>Kit.Lazy`0</c>) after <c>+</c> for a component a tag can
/// create, <c>-</c> for any other type (which hides those further out), or <c>=</c> for the target of a global alias.
/// </remarks>
internal static class LazyName
{
    /// <summary>Tracking names of the generator's steps that find the types, all of them and the referenced libraries'.</summary>
    public const string Step = "LazyTypes", LibraryStep = "LibraryLazy";

    /// <summary>
    /// Whether <c>new Lazy</c> with <paramref name="arity"/> type arguments makes a component in a template of namespace
    /// <paramref name="ns"/>. Follows C#'s lookup: the namespaces from the innermost out, then aliases.
    /// </summary>
    public static bool IsComponent(string? types, string? ns, IReadOnlyList<Directive> usings, int arity)
    {
        var known = new Dictionary<string, bool>(System.StringComparer.Ordinal);
        string? alias = null;
        foreach (var entry in (types ?? string.Empty).Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            var name = entry.Substring(1);
            if (entry[0] == '=')
            {
                alias = name;
            }
            else
            {
                // A template's code-behind is listed twice: as the component, and as a class whose base isn't generated yet.
                known[name] = entry[0] == '+' || (known.TryGetValue(name, out var component) && component);
            }
        }

        var type = "Lazy`" + arity;
        for (var scope = Plain(ns); scope.Length > 0; scope = scope.Substring(0, System.Math.Max(0, scope.LastIndexOf('.'))))
        {
            if (known.TryGetValue(scope + "." + type, out var component))
            {
                return component;
            }
        }

        // An alias takes no type arguments.
        if (arity == 0)
        {
            foreach (var u in usings)
            {
                if (u.Code.IndexOf('=') >= 0)
                {
                    alias = TargetOf(SyntaxFactory.ParseCompilationUnit("using " + u.Code + ";").Usings.FirstOrDefault()) ?? alias;
                }
            }
        }
        else
        {
            alias = null;
        }

        return known.TryGetValue(alias ?? type, out var found) && found;
    }

    /// <summary>The entry of a type named <c>Lazy</c> in <paramref name="ns"/>.</summary>
    public static string Entry(bool component, string? ns, int arity) =>
        (component ? "+" : "-") + (Plain(ns) is { Length: > 0 } plain ? plain + "." : string.Empty) + "Lazy`" + arity;

    /// <summary>The entries, sorted and once each.</summary>
    public static string Join(IEnumerable<string?> entries) =>
        string.Join("|", new SortedSet<string>(entries.Where(static e => !string.IsNullOrEmpty(e))!, System.StringComparer.Ordinal));

    /// <summary>Whether a node of the project's C# code can give the name a meaning: a top-level type or a global alias named <c>Lazy</c>.</summary>
    public static bool IsDeclaration(SyntaxNode node) => node switch
    {
        BaseTypeDeclarationSyntax { Identifier.ValueText: "Lazy" } or DelegateDeclarationSyntax { Identifier.ValueText: "Lazy" } => node.Parent is not TypeDeclarationSyntax,
        UsingDirectiveSyntax { Alias.Name.Identifier.ValueText: "Lazy" } u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword),
        _ => false,
    };

    /// <summary>The entry of a node <see cref="IsDeclaration"/> accepts; null for a <c>file</c> type, which only its own file sees.</summary>
    public static string? EntryOf(SyntaxNode node, SemanticModel model, System.Threading.CancellationToken ct)
    {
        if (node is UsingDirectiveSyntax u)
        {
            return "=" + TargetOf(u);
        }

        var type = (INamedTypeSymbol)model.GetDeclaredSymbol(node, ct)!;
        return type.IsFileLocal ? null : EntryOf(type);
    }

    /// <summary>
    /// The entries of the types named <c>Lazy</c> in the referenced assemblies that this project can use.
    /// <see cref="IAssemblySymbol.TypeNames"/> says which assemblies have one, so no other assembly's namespaces are read.
    /// </summary>
    public static string LibraryTypesOf(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var found = new List<string>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            if (assembly.TypeNames.Contains("Lazy"))
            {
                AddTypes(assembly.GlobalNamespace, compilation, found);
            }
        }

        return Join(found);
    }

    private static void AddTypes(INamespaceSymbol ns, Compilation compilation, List<string> found)
    {
        foreach (var type in ns.GetTypeMembers("Lazy"))
        {
            // An internal type is no candidate, unless its library makes this project a friend.
            if (compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            {
                found.Add(EntryOf(type));
            }
        }

        foreach (var inner in ns.GetNamespaceMembers())
        {
            AddTypes(inner, compilation, found);
        }
    }

    private static string EntryOf(INamedTypeSymbol type) =>
        Entry(!type.IsAbstract && TemplateCompiler.IsComponent(type), type.ContainingNamespace.IsGlobalNamespace ? null : type.ContainingNamespace.ToDisplayString(), type.Arity);

    // The full name an alias named Lazy stands for, as in an entry; null for another directive. An alias target is
    // always a full name, as other usings don't apply to it. "" for a target that is no type name (a tuple, say).
    private static string? TargetOf(UsingDirectiveSyntax? directive) =>
        directive is not { Alias.Name.Identifier.ValueText: "Lazy" } ? null
        : directive.Name is { } name ? FullName(name) + "`" + ((name is QualifiedNameSyntax q ? q.Right : name) is GenericNameSyntax g ? g.Arity : 0)
        : string.Empty;

    private static string FullName(NameSyntax name) => name switch
    {
        QualifiedNameSyntax q => FullName(q.Left) + "." + q.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,   // global::
        _ => ((SimpleNameSyntax)name).Identifier.ValueText,
    };

    // A namespace as written (@namespace My.@class), without the characters that don't change which one it is.
    private static string Plain(string? ns) => (ns ?? string.Empty).Replace("@", string.Empty).Replace(" ", string.Empty);
}
