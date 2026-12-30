using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// Which attributes in a template's <c>@code</c> are <c>NetWasm.UI.Reactive.EffectAttribute</c> and
/// <c>WatchAttribute</c>, and not an app's own of the same name. Follows C#'s lookup from the text, as the component isn't
/// compiled yet: the types in the component, the namespaces from the innermost out, then aliases.
/// </summary>
internal sealed class EffectNames
{
    public const string Effect = "Effect", Watch = "Watch";

    private const string Suffix = "Attribute", Home = "NetWasm.UI.Reactive";

    private readonly string ns;
    private readonly HashSet<string> own;
    private readonly Dictionary<string, string> aliases = new(System.StringComparer.Ordinal);

    /// <param name="ns">The template's namespace.</param>
    /// <param name="usings">The template's <c>@using</c> lines.</param>
    /// <param name="own">The entries of <see cref="OwnOf"/>.</param>
    /// <param name="nested">The types declared in the component.</param>
    public EffectNames(string? ns, IEnumerable<Directive> usings, string? own, IEnumerable<BaseTypeDeclarationSyntax> nested)
    {
        this.ns = ns ?? string.Empty;
        this.own = new HashSet<string>((own ?? string.Empty).Split('|'), System.StringComparer.Ordinal);
        foreach (var type in nested)
        {
            this.own.Add(Entry(this.ns, type.Identifier.ValueText));
        }

        foreach (var u in usings)
        {
            var equals = u.Code.IndexOf('=');
            if (equals > 0)
            {
                aliases[u.Code.Substring(0, equals).Trim()] = Plain(u.Code.Substring(equals + 1));
            }
        }
    }

    /// <summary>Whether a text can have such an attribute: the quick check before any parsing.</summary>
    public static bool MayBeIn(string text) =>
        text.IndexOf(Effect, System.StringComparison.Ordinal) >= 0 || text.IndexOf(Watch, System.StringComparison.Ordinal) >= 0;

    /// <summary>
    /// Whether a method of the template can have such an attribute. An alias can give it any name:
    /// <c>@using Run = NetWasm.UI.Reactive.EffectAttribute</c>.
    /// </summary>
    public static bool MayBeIn(TemplateFile file) =>
        file.CodeBlocks.Exists(static b => MayBeIn(b.Code))
        || (file.CodeBlocks.Count > 0 && file.Usings.Any(static u => u.Code.IndexOf('=') > 0 && MayBeIn(u.Code)));

    /// <summary>Whether the attribute is the library's <c>[Effect]</c> or <c>[Watch]</c>, whichever <paramref name="name"/> says.</summary>
    public bool Is(AttributeSyntax attribute, string name)
    {
        var written = Plain(attribute.Name.ToString());
        var dot = written.IndexOf('.');
        if (dot < 0)
        {
            if (aliases.TryGetValue(written, out var target) || aliases.TryGetValue(written + Suffix, out target))
            {
                return target == Home + "." + name + Suffix;
            }

            return written == name ? !own.Contains(Entry(ns, name)) && !own.Contains(Entry(ns, name + Suffix))
                : written == name + Suffix && !own.Contains(Entry(ns, written));
        }

        var last = written.LastIndexOf('.');
        var type = written.Substring(last + 1);
        if (type != name && type != name + Suffix)
        {
            return false;
        }

        var qualifier = written.Substring(0, last);
        if (aliases.TryGetValue(written.Substring(0, dot), out var first))
        {
            qualifier = first + qualifier.Substring(dot);
        }

        // 'Reactive.Effect' is the library's in a namespace of NetWasm.UI.
        return qualifier == Home || Scopes(ns).Any(scope => scope.Length > 0 && scope + "." + qualifier == Home);
    }

    /// <summary>
    /// For each of <paramref name="namespaces"/>, separated by <c>|</c>, the types called <c>Effect</c> or <c>Watch</c> that
    /// an attribute of that name means there instead of the library's. Those the compilation has: the project's and its
    /// references'.
    /// </summary>
    public static string OwnOf(string namespaces, Compilation compilation, System.Threading.CancellationToken ct)
    {
        var found = new List<string>();
        foreach (var ns in namespaces.Split('|'))
        {
            foreach (var name in new[] { Effect, Effect + Suffix, Watch, Watch + Suffix })
            {
                ct.ThrowIfCancellationRequested();
                foreach (var scope in Scopes(ns))
                {
                    var type = compilation.GetTypeByMetadataName(scope.Length == 0 ? name : scope + "." + name);
                    if (type is null || !IsAttribute(type) || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
                    {
                        continue;
                    }

                    if (scope != Home)
                    {
                        found.Add(Entry(ns, name));
                    }

                    break;
                }
            }
        }

        return string.Join("|", found);
    }

    private static bool IsAttribute(INamedTypeSymbol type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.Name == Suffix && t.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            {
                return true;
            }
        }

        return false;
    }

    private static string Entry(string ns, string name) => ns + ":" + name;

    // A.B.C, A.B, A, and the global namespace.
    private static IEnumerable<string> Scopes(string ns)
    {
        for (var scope = ns; scope.Length > 0; scope = scope.Substring(0, System.Math.Max(0, scope.LastIndexOf('.'))))
        {
            yield return scope;
        }

        yield return string.Empty;
    }

    // Without white space, 'global::' and the '::' after another alias.
    private static string Plain(string name)
    {
        const string global = "global::";
        name = new string(name.Where(static c => !char.IsWhiteSpace(c)).ToArray());
        return (name.StartsWith(global, System.StringComparison.Ordinal) ? name.Substring(global.Length) : name).Replace("::", ".");
    }
}
