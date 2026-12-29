using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>@bind="Draft"</c> on a <c>[Reactive]</c> property: the template binds the signal behind it, as
/// <c>@bind="DraftSignal"</c> does, so a template never needs that name. Without model binding, such a bind was a C#
/// error, since the binders take a signal and not its value.
/// </summary>
/// <remarks>
/// A property declared in the template's own <c>@code</c> is found from the text (<see cref="InFile"/>), so the
/// template stays cached while C# code changes. Anything else (<c>item.Done</c>, a property in a C# file, a component's
/// <c>@bind-Value</c>) needs types, and then the template compiles again on each C# edit. So only a template that binds
/// a name some partial property has is compiled that way (<see cref="NeedsTypes"/>).
/// </remarks>
internal static class ReactiveBinds
{
    private const string Prefix = "class __C {";

    /// <summary>
    /// The start offsets of the <c>@bind</c> attributes on elements that name a <c>[Reactive]</c> property of the
    /// template's own <c>@code</c> (<c>Draft</c> or <c>this.Draft</c>); null when there are none.
    /// </summary>
    public static HashSet<int>? InFile(TemplateFile file)
    {
        var binds = new List<(TAttribute Attribute, string Name, bool Component)>();
        var locals = new HashSet<string>(System.StringComparer.Ordinal);
        Collect(file.Nodes, binds, locals);
        return InFile(file, binds, locals);
    }

    /// <summary>
    /// Whether the template binds a name in <paramref name="names"/> (separated by <c>|</c>) that <see cref="InFile"/>
    /// can't settle, so that the types decide. False for a template that doesn't parse: its error is reported without them.
    /// </summary>
    public static bool NeedsTypes(string text, string? templateBlocks, string names)
    {
        if (names.Length == 0 || !MayBind(text))
        {
            return false;
        }

        try
        {
            var file = TemplateParser.Parse(text, templateBlocks);
            var binds = new List<(TAttribute Attribute, string Name, bool Component)>();
            var locals = new HashSet<string>(System.StringComparer.Ordinal);
            Collect(file.Nodes, binds, locals);
            var known = new HashSet<string>(names.Split('|'), System.StringComparer.Ordinal);
            var settled = InFile(file, binds, locals);
            foreach (var (attribute, name, _) in binds)
            {
                if (known.Contains(name) && settled?.Contains(attribute.Start) != true)
                {
                    return true;
                }
            }

            return false;
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            return false;
        }
    }

    /// <summary>A cheap text check: no template without it is parsed for its binds.</summary>
    public static bool MayBind(string text) => text.IndexOf("@bind", System.StringComparison.Ordinal) >= 0;

    /// <summary>The names of the properties in <c>@code</c> that may be reactive (see <see cref="MayBeReactive"/>), nested classes included.</summary>
    public static IEnumerable<string> NamesOf(string text, string? templateBlocks)
    {
        var found = new List<string>();
        if (text.IndexOf("Reactive", System.StringComparison.Ordinal) < 0)
        {
            return found;
        }

        try
        {
            foreach (var block in TemplateParser.Parse(text, templateBlocks).CodeBlocks)
            {
                foreach (var node in CSharpSyntaxTree.ParseText(Prefix + block.Code + "\n}").GetRoot().DescendantNodes())
                {
                    if (MayBeReactive(node))
                    {
                        found.Add(((PropertyDeclarationSyntax)node).Identifier.ValueText);
                    }
                }
            }
        }
        catch (System.Exception ex) when (ex is TemplateException or System.InsufficientExecutionStackException)
        {
            // Compile reports the error for this file.
        }

        return found;
    }

    /// <summary>
    /// Whether a node declares a partial property with a getter and a setter: every property with a signal behind it, and
    /// maybe others. It only picks the templates to look at; <see cref="HasSignal"/> decides.
    /// </summary>
    public static bool MayBeReactive(SyntaxNode node) =>
        node is PropertyDeclarationSyntax { AccessorList.Accessors.Count: 2 } p && p.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>
    /// Whether <paramref name="bound"/> names a property of this project that <see cref="ReactiveGenerator"/>,
    /// <see cref="ReactiveClassGenerator"/> or the template compiler puts a writable <c>NameSignal</c> next to. Decided
    /// from the declaration, since the compilation a generator sees doesn't hold the signal.
    /// </summary>
    public static bool HasSignal(ExpressionSyntax bound, SemanticModel model, CancellationToken ct)
    {
        if (BoundName(bound) is null
            || bound.GetTrailingTrivia().Any(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia))   // "Signal" goes right after the name
            || model.GetSymbolInfo(bound, ct).Symbol is not IPropertySymbol property
            // An editor can give a referenced project as source, where a build gives its dll: neither counts, so both agree.
            || !SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, model.Compilation.Assembly)
            || property.DeclaringSyntaxReferences.Length == 0
            || property.DeclaringSyntaxReferences[0].GetSyntax(ct) is not PropertyDeclarationSyntax declaration
            || !HasWritableSignal(declaration)
            || ReactiveCollections.Classify(property.Type).Kind is CollectionKind.List or CollectionKind.Dictionary)
        {
            return false;
        }

        // On the property itself, or on its class for each partial property not marked otherwise.
        var reactive = model.Compilation.GetTypeByMetadataName(ReactiveClassGenerator.ReactiveName);
        return ReactiveClassGenerator.Has(property, reactive)
            || (ReactiveClassGenerator.Has(property.ContainingType, reactive)
                && !ReactiveClassGenerator.Has(property, model.Compilation.GetTypeByMetadataName(ReactiveClassGenerator.NotReactiveName)));
    }

    // A signal the binders can write: an accessor with a modifier ('private set') makes NameSignal read-only.
    private static bool HasWritableSignal(PropertyDeclarationSyntax p) =>
        ReactiveMember.CheckShape(p) is null && p.AccessorList!.Accessors.All(static a => a.Modifiers.Count == 0);

    private static HashSet<int>? InFile(TemplateFile file, List<(TAttribute Attribute, string Name, bool Component)> binds, HashSet<string> locals)
    {
        HashSet<string>? names = null;
        HashSet<int>? found = null;
        foreach (var (attribute, name, component) in binds)
        {
            // A component's property may take the value and not the signal, which its type tells. A loop variable or slot
            // argument of the same name hides the property somewhere in the template, and the types tell where.
            var code = attribute.Code!.Code.Trim();
            if (component || locals.Contains(name) || (code != name && code != "this." + name))
            {
                continue;
            }

            names ??= Declared(file);
            if (names.Contains(name))
            {
                (found ??= new HashSet<int>()).Add(attribute.Start);
            }
        }

        return found;
    }

    // The [Reactive] properties the component itself declares in @code.
    private static HashSet<string> Declared(TemplateFile file)
    {
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var block in file.CodeBlocks)
        {
            if (block.Code.IndexOf("Reactive", System.StringComparison.Ordinal) < 0)
            {
                continue;
            }

            var root = (ClassDeclarationSyntax)((CompilationUnitSyntax)CSharpSyntaxTree.ParseText(Prefix + block.Code + "\n}").GetRoot()).Members[0];
            foreach (var member in root.Members)
            {
                if (member is PropertyDeclarationSyntax p && ReactiveMember.Find(p) is not null && HasWritableSignal(p) && !IsBindable(p.Type)
                    && TemplateReactive.Classify(p.Type).Kind is not (CollectionKind.List or CollectionKind.Dictionary))
                {
                    names.Add(p.Identifier.ValueText);
                }
            }
        }

        return names;
    }

    // A property that holds a signal, field or model: @bind binds that one, as it always did.
    private static bool IsBindable(TypeSyntax type)
    {
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }

        var name = type switch
        {
            QualifiedNameSyntax q => q.Right,
            AliasQualifiedNameSyntax a => a.Name,
            _ => type as SimpleNameSyntax,
        };
        return name is GenericNameSyntax { Identifier.ValueText: "Signal" or "Field" or "Model" };
    }

    // The name at the end of an expression NameSignal can take the place of: Name or a.b.Name.
    private static string? BoundName(ExpressionSyntax bound) => bound switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        MemberAccessExpressionSyntax { Name: IdentifierNameSyntax member } access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression) => member.Identifier.ValueText,
        _ => null,
    };

    // Every @bind and @bind-Prop with the name its expression ends in, and the names of loop variables and slot arguments.
    private static void Collect(IEnumerable<TNode> nodes, List<(TAttribute Attribute, string Name, bool Component)> binds, HashSet<string> locals)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); // see TemplateEmitter.EmitNode
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TElement el:
                    foreach (var a in el.Attributes)
                    {
                        if (a.Name == "context" && a.Segments.Count == 1)
                        {
                            locals.Add(a.Segments[0].Text.Trim());
                        }
                        else if (a.Code is not null && (a.Name == "@bind" || a.Name.StartsWith("@bind-", System.StringComparison.Ordinal))
                            && BoundName(SyntaxFactory.ParseExpression(a.Code.Code)) is { } name)
                        {
                            binds.Add((a, name, el.IsComponent));
                        }
                    }

                    Collect(el.Children, binds, locals);
                    break;
                case TIf branches:
                    foreach (var branch in branches.Branches)
                    {
                        Collect(branch.Body, binds, locals);
                    }

                    break;
                case TSwitch cases:
                    foreach (var c in cases.Cases)
                    {
                        Collect(c.Body, binds, locals);
                    }

                    break;
                case TForeach loop:
                    locals.Add(loop.Variable);
                    Collect(loop.Body, binds, locals);
                    break;
                case TRender { Fallback: { } fallback }:
                    Collect(fallback, binds, locals);
                    break;
            }
        }
    }
}
