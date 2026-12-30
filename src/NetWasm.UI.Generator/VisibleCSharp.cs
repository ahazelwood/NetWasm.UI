using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// What a template can see of a project's C#, compared by value: its types and their members, but not what is inside a
/// method, a comment, or a private member of a class that isn't partial (a template is a part of its own class). Most
/// edits change none of it, and the types that <see cref="TemplateCompiler.ReadTypes"/> found hold for as long as it stays
/// equal.
/// </summary>
/// <remarks>
/// It errs towards "changed": what isn't known to be invisible counts. A file is read once, and again when it is edited.
/// </remarks>
internal sealed class VisibleCSharp : System.IEquatable<VisibleCSharp>
{
    // By the parsed file, which an edit elsewhere leaves as it is.
    private static readonly ConditionalWeakTable<SyntaxTree, string> OfTree = new();

    private readonly System.Collections.Immutable.ImmutableArray<MetadataReference> references;
    private readonly CompilationOptions options;
    private readonly ParseOptions? parseOptions;
    private readonly string? assembly;
    private readonly string[] files;

    public VisibleCSharp(Compilation compilation, CancellationToken ct)
    {
        references = compilation.ExternalReferences;
        options = compilation.Options;
        assembly = compilation.AssemblyName;
        parseOptions = compilation.SyntaxTrees.FirstOrDefault()?.Options;
        files = compilation.SyntaxTrees.Select(tree => Of(tree, ct)).ToArray();
    }

    /// <summary>The types read last with this C#, for these components, by template path; replaced as one reference.</summary>
    public System.Tuple<TemplateComponents?, System.Collections.Generic.Dictionary<string, (TypeProbe Probe, BindSettings Types)>>? TypesRead { get; set; }

    public bool Equals(VisibleCSharp? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (assembly == other.assembly
                && Equals(parseOptions, other.parseOptions)
                && options.Equals(other.options)
                && references.Length == other.references.Length
                && references.Zip(other.references, ReferenceEquals).All(static same => same)
                && files.SequenceEqual(other.files)));

    public override bool Equals(object? obj) => Equals(obj as VisibleCSharp);

    public override int GetHashCode() => (references.Length * 397) ^ files.Length;

    /// <summary>A hash of what a template can see of one file.</summary>
    internal static string Of(SyntaxTree tree, CancellationToken ct)
    {
        if (!OfTree.TryGetValue(tree, out var hash))
        {
            var text = new StringBuilder();
            Append(tree.GetRoot(ct), text);
            using var sha = SHA256.Create();
            hash = System.Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())));
            hash = OfTree.GetValue(tree, _ => hash);
        }

        return hash;
    }

    // Recurses over namespaces and types only, whose nesting is that of the file; the rest is walked without recursion.
    private static void Append(SyntaxNode node, StringBuilder text)
    {
        foreach (var child in node.ChildNodesAndTokens())
        {
            if (child.AsNode() is not { } part)
            {
                Append(child.AsToken(), text);
            }
            else if (part is BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
            {
                Append(part, text);
            }
            else if (part is not GlobalStatementSyntax && !IsPrivate(part))
            {
                foreach (var inner in part.DescendantNodesAndTokensAndSelf(static n => !IsInside(n)))
                {
                    if (inner.IsToken)
                    {
                        Append(inner.AsToken(), text);
                    }
                    else if (IsInside(inner.AsNode()!))
                    {
                        // That there is a body says whether a partial property is one a generator writes.
                        text.Append((int)inner.Kind()).Append('\n');
                    }
                }
            }
        }
    }

    private static void Append(SyntaxToken token, StringBuilder text)
    {
        if (token.ContainsDirectives)
        {
            // '#nullable' changes the types after it.
            foreach (var trivia in token.LeadingTrivia)
            {
                if (trivia.IsDirective)
                {
                    text.Append(trivia.ToFullString()).Append('\n');
                }
            }
        }

        text.Append(token.Text).Append('\n');
    }

    // The code of a member, and the first value of a field or property. The value of a constant can decide which conversions
    // it has. Code with a directive in it counts, for a '#nullable' that goes on after it.
    private static bool IsInside(SyntaxNode node) => !node.ContainsDirectives && node switch
    {
        BlockSyntax or ArrowExpressionClauseSyntax => true,
        EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax } => true,
        EqualsValueClauseSyntax { Parent.Parent.Parent: FieldDeclarationSyntax field } => !field.Modifiers.Any(SyntaxKind.ConstKeyword),
        _ => false,
    };

    private static bool IsPrivate(SyntaxNode member) =>
        member is BaseFieldDeclarationSyntax or MethodDeclarationSyntax or BasePropertyDeclarationSyntax
        && member.Parent is TypeDeclarationSyntax type and not InterfaceDeclarationSyntax
        && !member.ContainsDirectives
        && !type.Modifiers.Any(SyntaxKind.PartialKeyword)
        && !((MemberDeclarationSyntax)member).Modifiers.Any(static m => m.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword);
}
