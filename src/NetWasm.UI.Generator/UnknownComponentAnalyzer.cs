using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>NWUI005</c>: a capitalized tag in a <c>.nwui</c> template names no component, and the tag looks like a case
/// mistake (<c>&lt;Div&gt;</c>, <c>&lt;Navlink&gt;</c>) or a typo (<c>&lt;Stpper&gt;</c>). Reported at the tag, with
/// the fix, next to the C# error that already fails the build. <c>NWUI007</c>, a warning: a lower-case tag is no element,
/// and a component the template sees has that name (<c>&lt;stepper&gt;</c>). The browser shows an unknown element for it.
/// </summary>
/// <remarks>
/// <c>NWUI005</c> looks only at component tags whose type C# could not resolve, so it never fires on a build that compiles. And it
/// stays silent if any type or using alias of that name exists anywhere (this project, generated code or any referenced
/// assembly, in any namespace, nested or generic): then a <c>@using</c> or a namespace is what's missing, and the C#
/// error says so.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnknownComponentAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor UnknownComponent = new(
        "NWUI005", "Unknown component", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor LowerCaseComponent = new(
        "NWUI007", "Lower-case component tag", "{0}", "NetWasm.UI.Templates", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    /// <summary>Starts a comment that names a lower-case tag that is no element (see <c>TemplateEmitter.AppendUnknownTags</c>).</summary>
    internal const string TagComment = "//NWUI007:";

    /// <summary>Tags the template emitter handles itself, plus built-in components.</summary>
    private static readonly string[] BuiltIns = { "Link", "NavLink", "ErrorBoundary", "Suspense", "DynamicComponent" };

    /// <summary>Tags that are built in only with a certain attribute, so <c>NWUI005</c> doesn't suggest them.</summary>
    private static readonly string[] AlsoBuiltIn = { "KeepAlive", "Lazy" };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(UnknownComponent, LowerCaseComponent);

    public override void Initialize(AnalysisContext context)
    {
        // Template code is generated (*.nwui.g.cs), so generated code must be analyzed.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // Built only when a component tag fails to resolve, so a build that compiles never walks the references.
            var names = new System.Lazy<KnownNames>(() => KnownNames.Of(start.Compilation));
            start.RegisterSemanticModelAction(m => Analyze(m, names));
        });
    }

    private static void Analyze(SemanticModelAnalysisContext context, System.Lazy<KnownNames> names)
    {
        var tree = context.SemanticModel.SyntaxTree;
        if (!tree.FilePath.EndsWith(".nwui.g.cs", System.StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var root = tree.GetRoot(context.CancellationToken);
        AnalyzeLowerCase(context, tree, root);
        foreach (var node in root.DescendantNodes())
        {
            // The emitter writes a component tag as `new Tag { … }` right after a span #line that maps the type name to
            // the tag; user C# is mapped with plain #line directives instead.
            if (node is not ObjectCreationExpressionSyntax creation
                || !creation.NewKeyword.LeadingTrivia.Any(static t => t.IsKind(SyntaxKind.LineSpanDirectiveTrivia)))
            {
                continue;
            }

            var info = context.SemanticModel.GetSymbolInfo(creation.Type, context.CancellationToken);
            // A candidate that isn't a type doesn't count: templates import `using static NetWasm.UI.Html`, so <Div>
            // finds the Html.Div method, and C# still reports that no type 'Div' exists.
            if (info.Symbol is not null || info.CandidateSymbols.Any(static s => s is ITypeSymbol))
            {
                continue;
            }

            var tag = TagName(creation.Type);
            var simple = tag.Substring(tag.LastIndexOf('.') + 1);
            if (simple.Length == 0 || names.Value.Exists(simple))
            {
                continue;
            }

            var message = Message(tag, simple, names.Value);
            if (message is null)
            {
                continue;
            }

            var location = TagLocation(context, tree, creation.Type.SpanStart, tag.Length);
            if (location is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(UnknownComponent, location, message));
            }
        }
    }

    /// <summary>Reports <c>NWUI007</c> for the tags listed at the end of the file; a template without any costs nothing.</summary>
    private static void AnalyzeLowerCase(SemanticModelAnalysisContext context, SyntaxTree tree, SyntaxNode root)
    {
        ILookup<string, string>? visible = null;
        foreach (var trivia in root.GetLastToken(includeZeroWidth: true).LeadingTrivia)
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.ToString() is not { } comment
                || !comment.StartsWith(TagComment, System.StringComparison.Ordinal))
            {
                continue;
            }

            var tag = comment.Substring(TagComment.Length);
            visible ??= VisibleComponents(context.SemanticModel, root).ToLookup(static n => n, System.StringComparer.OrdinalIgnoreCase);
            var names = visible[tag].Distinct().OrderBy(static n => n, System.StringComparer.Ordinal).ToList();
            if (names.Count > 0 && TagLocation(context, tree, trivia.SpanStart, tag.Length) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    LowerCaseComponent, location,
                    $"<{tag}> is not an HTML, SVG or MathML element, so the browser shows an unknown element. Did you mean {Either(names)}? A component's tag starts with an upper-case letter."));
            }
        }
    }

    /// <summary>The components a tag in the template can name without a namespace: C#'s own lookup, inside its class.</summary>
    private static IEnumerable<string> VisibleComponents(SemanticModel model, SyntaxNode root)
    {
        var type = root.DescendantNodes(static n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<TypeDeclarationSyntax>().First();
        return model.LookupNamespacesAndTypes(type.OpenBraceToken.Span.End)
            .Where(static s => (s is IAliasSymbol alias ? alias.Target : s) is INamedTypeSymbol t && KnownNames.IsComponent(t))
            .Select(static s => s.Name)
            .Concat(BuiltIns)
            .Concat(AlsoBuiltIn);
    }

    /// <summary>
    /// The message, or null when there is nothing to suggest: then the C# error at the tag says all there is to say.
    /// </summary>
    internal static string? Message(string tag, string simple, KnownNames names)
    {
        // A dotted tag (<Ui.Card>) names a namespace too; which one was meant is for the C# error to say.
        if (tag.Length != simple.Length)
        {
            return null;
        }

        var sameName = names.Components.Where(c => string.Equals(c, simple, System.StringComparison.OrdinalIgnoreCase)).ToList();
        string? element = null;
        string? kind = null;
        if (ElementNames.TryFind(tag, out var e, out var k))
        {
            element = e;
            kind = k;
        }

        if (sameName.Count > 0 || element is not null)
        {
            var text = $"<{tag}> is a component, because it starts with an upper-case letter, but no component named '{tag}' exists.";
            if (sameName.Count > 0)
            {
                text += $" Did you mean {Either(sameName)}?";
            }

            if (element is not null)
            {
                text += $" For the {kind} element, write <{element}>.";
            }

            return text;
        }

        var near = Nearest(simple, names.Components);
        return near.Count == 0 ? null : $"No component named '{tag}' exists. Did you mean {Either(near)}?";
    }

    /// <summary>Components within a small edit distance of <paramref name="name"/> (2 for five letters or more), nearest first.</summary>
    private static List<string> Nearest(string name, IEnumerable<string> components)
    {
        var limit = name.Length >= 5 ? 2 : name.Length >= 3 ? 1 : 0;
        var best = limit + 1;
        var result = new List<string>();
        foreach (var c in components)
        {
            if (System.Math.Abs(c.Length - name.Length) > limit)
            {
                continue;
            }

            var d = Distance(name, c);
            if (d > limit)
            {
                continue;
            }

            if (d < best)
            {
                best = d;
                result.Clear();
            }

            if (d == best)
            {
                result.Add(c);
            }
        }

        return result;
    }

    /// <summary>Optimal string alignment distance (insertions, deletions, substitutions and adjacent swaps), ignoring case.</summary>
    private static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = System.Math.Min(System.Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = System.Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }

    private static string Either(List<string> names)
    {
        var shown = names.Take(3).Select(n => "<" + n + ">").ToList();
        return shown.Count == 1 ? shown[0] : string.Join(", ", shown.Take(shown.Count - 1)) + " or " + shown[shown.Count - 1];
    }

    /// <summary>The tag as written: the type name without the type arguments the emitter added.</summary>
    private static string TagName(TypeSyntax type) => type switch
    {
        GenericNameSyntax g => g.Identifier.ValueText,
        QualifiedNameSyntax q => TagName(q.Left) + "." + TagName(q.Right),
        AliasQualifiedNameSyntax a => a.Alias.Identifier.ValueText + "::" + TagName(a.Name),
        _ => type.ToString(),
    };

    /// <summary>The tag name in the <c>.nwui</c> file, through the span <c>#line</c> in front of it.</summary>
    private static Location? TagLocation(SemanticModelAnalysisContext context, SyntaxTree tree, int start, int length)
    {
        var mapped = tree.GetMappedLineSpan(new TextSpan(start, length), context.CancellationToken);
        if (!mapped.HasMappedPath || !mapped.Path.EndsWith(".nwui", System.StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var span = default(TextSpan);
        foreach (var file in context.Options.AdditionalFiles)
        {
            if (string.Equals(file.Path, mapped.Path, System.StringComparison.Ordinal)
                && file.GetText(context.CancellationToken) is { } text
                && mapped.StartLinePosition.Line < text.Lines.Count)
            {
                var at = text.Lines[mapped.StartLinePosition.Line].Start + mapped.StartLinePosition.Character;
                span = new TextSpan(System.Math.Min(at, text.Length), System.Math.Max(0, System.Math.Min(length, text.Length - at)));
                break;
            }
        }

        return Location.Create(mapped.Path, span, mapped.Span);
    }

    /// <summary>Every type and using-alias name in a compilation, and which of them are components.</summary>
    internal sealed class KnownNames
    {
        private readonly HashSet<string> types;
        private readonly HashSet<string> aliases;

        public KnownNames(HashSet<string> types, HashSet<string> aliases, SortedSet<string> components)
        {
            this.types = types;
            this.aliases = aliases;
            Components = components;
        }

        /// <summary>Simple names of <c>NetWasm.UI.Component</c> subclasses, plus the built-in tags.</summary>
        public SortedSet<string> Components { get; }

        /// <summary>Whether any type (any namespace, nested, generic) or using alias has this simple name.</summary>
        public bool Exists(string name) => types.Contains(name) || aliases.Contains(name);

        /// <summary>
        /// Scans of referenced assemblies. Their symbols are shared by the compilations of an IDE session while the
        /// reference doesn't change, so each one is read once rather than on every edit.
        /// </summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, Scan> References = new();

        public static KnownNames Of(Compilation compilation)
        {
            var types = new HashSet<string>(System.StringComparer.Ordinal);
            var components = new SortedSet<string>(BuiltIns, System.StringComparer.Ordinal);
            var own = Scan.Of(compilation.Assembly);
            types.UnionWith(own.Types);
            components.UnionWith(own.PublicComponents);
            components.UnionWith(own.InternalComponents);
            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                var scan = References.GetValue(assembly, Scan.Of);
                types.UnionWith(scan.Types);
                components.UnionWith(scan.PublicComponents);
                if (assembly.GivesAccessTo(compilation.Assembly))
                {
                    components.UnionWith(scan.InternalComponents);
                }
            }

            var aliases = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var tree in compilation.SyntaxTrees)
            {
                foreach (var u in tree.GetRoot().DescendantNodes(static n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>())
                {
                    if (u.Alias is not null)
                    {
                        aliases.Add(u.Alias.Name.Identifier.ValueText);
                    }
                }
            }

            return new KnownNames(types, aliases, components);
        }

        /// <summary>The type names of one assembly, and its components by how far they are visible.</summary>
        private sealed class Scan
        {
            /// <summary>Every type, whatever its accessibility: all of them count for "a type of that name exists".</summary>
            public HashSet<string> Types { get; } = new(System.StringComparer.Ordinal);

            public List<string> PublicComponents { get; } = new();

            /// <summary>Components usable only from the assembly itself or a friend assembly.</summary>
            public List<string> InternalComponents { get; } = new();

            public static Scan Of(IAssemblySymbol assembly)
            {
                var scan = new Scan();
                scan.Walk(assembly.GlobalNamespace);
                return scan;
            }

            private void Walk(INamespaceSymbol ns)
            {
                foreach (var member in ns.GetMembers())
                {
                    if (member is INamespaceSymbol child)
                    {
                        Walk(child);
                    }
                    else if (member is INamedTypeSymbol type)
                    {
                        Walk(type, Visibility.Public);
                    }
                }
            }

            private void Walk(INamedTypeSymbol type, Visibility outer)
            {
                Types.Add(type.Name);
                var own = type.DeclaredAccessibility switch
                {
                    Accessibility.Public => Visibility.Public,
                    Accessibility.Internal or Accessibility.ProtectedOrInternal => Visibility.Internal,
                    _ => Visibility.None,
                };
                var visibility = own < outer ? own : outer;
                if (visibility != Visibility.None && IsComponent(type))
                {
                    (visibility == Visibility.Public ? PublicComponents : InternalComponents).Add(type.Name);
                }

                foreach (var nested in type.GetTypeMembers())
                {
                    Walk(nested, visibility);
                }
            }
        }

        private enum Visibility
        {
            None,
            Internal,
            Public,
        }

        internal static bool IsComponent(INamedTypeSymbol type)
        {
            if (type.IsAbstract || type.IsStatic)
            {
                return false;
            }

            for (var b = type.BaseType; b is not null; b = b.BaseType)
            {
                if (b.Name == "Component" && b.ContainingNamespace?.ToDisplayString() == "NetWasm.UI")
                {
                    return true;
                }
            }

            return false;
        }
    }
}
