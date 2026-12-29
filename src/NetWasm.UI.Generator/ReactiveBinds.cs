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
/// A member the template itself declares is found from the text (<see cref="Members"/>), so the template stays cached
/// while C# code changes. Anything else (<c>item.Done</c>, a property in a C# file, a component's <c>@bind-Value</c> on a
/// reactive property) needs types, and then the template compiles again on each C# edit. So only a template that binds a
/// name some partial property has is compiled that way (<see cref="NeedsTypes"/>).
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
        if (!file.CodeBlocks.Any(static b => b.Code.IndexOf("Reactive", System.StringComparison.Ordinal) >= 0))
        {
            return null;
        }

        var binds = new List<(TAttribute Attribute, ExpressionSyntax Bound, string Name, bool Component)>();
        var locals = new HashSet<string>(System.StringComparer.Ordinal);
        Collect(file.Nodes, binds, locals);
        HashSet<int>? found = null;
        Dictionary<string, bool>? members = null;
        foreach (var bind in binds)
        {
            // A component's property may take the value and not the signal, which its type tells.
            if (!bind.Component && NamesMember(bind.Bound, bind.Name, locals)
                && (members ??= Members(file)).TryGetValue(bind.Name, out var signal) && signal)
            {
                (found ??= new HashSet<int>()).Add(bind.Attribute.Start);
            }
        }

        return found;
    }

    /// <summary>
    /// Whether the template binds a name in <paramref name="names"/> (separated by <c>|</c>, see <see cref="NameOf"/>) that
    /// its text can't settle, so that the types decide. False for a template that doesn't parse: its error is reported
    /// without them.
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
            var binds = new List<(TAttribute Attribute, ExpressionSyntax Bound, string Name, bool Component)>();
            var locals = new HashSet<string>(System.StringComparer.Ordinal);
            Collect(file.Nodes, binds, locals);
            var known = new HashSet<string>(names.Split('|'), System.StringComparer.Ordinal);
            Dictionary<string, bool>? members = null;
            foreach (var (_, bound, name, component) in binds)
            {
                if (!known.Contains(name))
                {
                    continue;
                }

                // Settled: a member of the template without a signal behind it (a Signal<T> itself, say), bound as it is,
                // or one with a signal, unless the type of a component's property decides whether it takes the signal.
                if (!NamesMember(bound, name, locals)
                    || !(members ??= Members(file, known)).TryGetValue(name, out var signal)
                    || (signal && component))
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
    /// maybe others. It only picks the templates to look at; <see cref="SignalProperty"/> decides.
    /// </summary>
    public static bool MayBeReactive(SyntaxNode node) =>
        node is PropertyDeclarationSyntax { AccessorList.Accessors.Count: 2 } p && p.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>
    /// The property <paramref name="bound"/> names, when it is one of this project that <see cref="ReactiveGenerator"/>,
    /// <see cref="ReactiveClassGenerator"/> or the template compiler puts a <c>NameSignal</c> next to; otherwise null. Decided
    /// from the declaration, since the compilation a generator sees doesn't hold the signal.
    /// </summary>
    /// <param name="limited">An accessor with a modifier, as written (<c>private set</c>): the signal is read-only then.</param>
    public static IPropertySymbol? SignalProperty(ExpressionSyntax bound, SemanticModel model, out string? limited, CancellationToken ct)
    {
        limited = null;
        if (BoundName(bound) is not { } name
            || model.GetSymbolInfo(name, ct).Symbol is not IPropertySymbol property
            // An editor can give a referenced project as source, where a build gives its dll: neither counts, so both agree.
            || !SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, model.Compilation.Assembly)
            || property.DeclaringSyntaxReferences.Length == 0
            || property.DeclaringSyntaxReferences[0].GetSyntax(ct) is not PropertyDeclarationSyntax declaration
            || ReactiveMember.CheckShape(declaration) is not null
            || ReactiveCollections.Classify(property.Type).Kind is CollectionKind.List or CollectionKind.Dictionary)
        {
            return null;
        }

        var accessor = declaration.AccessorList!.Accessors.FirstOrDefault(static a => a.Modifiers.Count > 0);
        limited = accessor is null ? null : accessor.Modifiers.ToString() + " " + accessor.Keyword.ValueText;

        // On the property itself, or on its class for each partial property not marked otherwise.
        var reactive = model.Compilation.GetTypeByMetadataName(ReactiveClassGenerator.ReactiveName);
        return ReactiveClassGenerator.Has(property, reactive)
            || (ReactiveClassGenerator.Has(property.ContainingType, reactive)
                && !ReactiveClassGenerator.Has(property, model.Compilation.GetTypeByMetadataName(ReactiveClassGenerator.NotReactiveName)))
                ? property
                : null;
    }

    // A signal the binders can write: an accessor with a modifier ('private set') makes NameSignal read-only.
    private static bool HasWritableSignal(PropertyDeclarationSyntax p) =>
        ReactiveMember.CheckShape(p) is null && p.AccessorList!.Accessors.All(static a => a.Modifiers.Count == 0);

    /// <summary>
    /// What a node gives <see cref="NeedsTypes"/> to know: the name of a property that may be reactive, or <c>=SS</c> for a
    /// <c>global using SS = Signal&lt;string&gt;;</c>, since a property of that type holds a signal itself. Null for any other node.
    /// </summary>
    public static string? NameOf(SyntaxNode node) =>
        MayBeReactive(node) ? ((PropertyDeclarationSyntax)node).Identifier.ValueText
        : node is UsingDirectiveSyntax { Alias: { } alias } u && u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && IsBindable(u.Name) ? "=" + alias.Name.Identifier.ValueText
        : null;

    // Whether a bound expression is Name or this.Name, and Name can only be a member. A variable or slot argument of that
    // name hides the member somewhere in the template, and the types tell where.
    private static bool NamesMember(ExpressionSyntax bound, string name, HashSet<string> locals) =>
        Unwrapped(bound) is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } && !locals.Contains(name);

    // The members the template declares, which hide inherited ones: true for a property with a writable signal behind it.
    // Left out are those the text can't settle: a partial property without [Reactive], whose class or other part may have
    // it, one with a 'private set', bound without its signal, and one whose type is an alias in 'known' (the names of
    // NeedsTypes).
    private static Dictionary<string, bool> Members(TemplateFile file, HashSet<string>? known = null)
    {
        var members = new Dictionary<string, bool>(System.StringComparer.Ordinal);
        foreach (var p in file.Props)
        {
            members[p.Name.Code] = false;
        }

        foreach (var i in file.Injects)
        {
            members[i.Name.Code] = false;
        }

        var aliases = SignalAliases(file);
        foreach (var block in file.CodeBlocks)
        {
            var root = (ClassDeclarationSyntax)((CompilationUnitSyntax)CSharpSyntaxTree.ParseText(Prefix + block.Code + "\n}").GetRoot()).Members[0];
            foreach (var member in root.Members)
            {
                if (member is FieldDeclarationSyntax field)
                {
                    foreach (var variable in field.Declaration.Variables)
                    {
                        members[variable.Identifier.ValueText] = false;
                    }
                }
                else if (member is PropertyDeclarationSyntax p)
                {
                    var reactive = ReactiveMember.Find(p) is not null;
                    var alias = ((p.Type as NullableTypeSyntax)?.ElementType ?? p.Type) is IdentifierNameSyntax id ? id.Identifier.ValueText : null;
                    if (p.Modifiers.Any(SyntaxKind.PartialKeyword) && !(reactive && HasWritableSignal(p)))
                    {
                        continue;
                    }

                    var signal = reactive && p.Modifiers.Any(SyntaxKind.PartialKeyword) && !IsBindable(p.Type) && (alias is null || !aliases.Contains(alias))
                        && TemplateReactive.Classify(p.Type).Kind is not (CollectionKind.List or CollectionKind.Dictionary);
                    if (!signal || alias is null || known?.Contains("=" + alias) != true)
                    {
                        members[p.Identifier.ValueText] = signal;
                    }
                }
            }
        }

        return members;
    }

    // The names the template's @using gives to a signal, field or model type: @using SS = Signal<string>.
    private static HashSet<string> SignalAliases(TemplateFile file)
    {
        var aliases = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var u in file.Usings)
        {
            if (u.Code.IndexOf('=') >= 0
                && SyntaxFactory.ParseCompilationUnit("using " + u.Code + ";").Usings.FirstOrDefault() is { Alias: { } alias } directive
                && IsBindable(directive.Name))
            {
                aliases.Add(alias.Name.Identifier.ValueText);
            }
        }

        return aliases;
    }

    // A property that holds a signal, field or model: @bind binds that one, as it always did.
    private static bool IsBindable(TypeSyntax? type)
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

    /// <summary>
    /// The property a bound expression ends in, that <c>NameSignal</c> can take the place of: <c>Name</c>, <c>a.b.Name</c>
    /// or <c>item?.Name</c>, also in parentheses or with a <c>!</c>. Null for any other expression.
    /// </summary>
    public static IdentifierNameSyntax? BoundName(ExpressionSyntax bound) => Unwrapped(bound) switch
    {
        IdentifierNameSyntax id => id,
        MemberAccessExpressionSyntax { Name: IdentifierNameSyntax member } access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression) => member,
        MemberBindingExpressionSyntax { Name: IdentifierNameSyntax member } => member,
        ConditionalAccessExpressionSyntax conditional => BoundName(conditional.WhenNotNull),
        _ => null,
    };

    /// <summary>Without the parentheses and <c>!</c> around it: neither changes what is bound.</summary>
    public static ExpressionSyntax Unwrapped(ExpressionSyntax bound) => bound switch
    {
        ParenthesizedExpressionSyntax inner => Unwrapped(inner.Expression),
        PostfixUnaryExpressionSyntax notNull when notNull.IsKind(SyntaxKind.SuppressNullableWarningExpression) => Unwrapped(notNull.Operand),
        _ => bound,
    };

    /// <summary>The bound code with the name of the property's signal: <c>(item.Name)!</c> gives <c>(item.NameSignal)!</c>.</summary>
    public static string WithSignal(string code) =>
        code.Insert(BoundName(SyntaxFactory.ParseExpression(code))!.Identifier.Span.End, "Signal");

    /// <summary>
    /// What the bound code assigns: the code without parentheses and <c>!</c>, which C# doesn't allow left of a <c>=</c>, and
    /// for <c>item?.Name</c> also the object that may be null, <c>item</c>. Both with their place in the code.
    /// </summary>
    public static ((int Start, int Length) Assigned, (int Start, int Length)? MayBeNull) Target(string code)
    {
        var bound = Unwrapped(SyntaxFactory.ParseExpression(code));
        (int Start, int Length)? mayBeNull = null;
        if (bound is ConditionalAccessExpressionSyntax && BoundName(bound) is { } name)
        {
            // Up to the '.' or '?.' before the name.
            var dot = name.GetFirstToken().GetPreviousToken();
            var end = dot.GetPreviousToken() is { Parent: ConditionalAccessExpressionSyntax } question && question.IsKind(SyntaxKind.QuestionToken) ? question : dot;
            mayBeNull = (bound.SpanStart, end.SpanStart - bound.SpanStart);
        }

        return ((bound.SpanStart, bound.Span.Length), mayBeNull);
    }

    // Every @bind and @bind-Prop with the name its expression ends in, and the names of the template's variables: of loops,
    // slot arguments, 'case' patterns and '@if' conditions.
    private static void Collect(IEnumerable<TNode> nodes, List<(TAttribute Attribute, ExpressionSyntax Bound, string Name, bool Component)> binds, HashSet<string> locals)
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
                            locals.Add(a.Segments[0].Text.Trim().TrimStart('@'));
                        }
                        else if (a.Code is not null && (a.Name == "@bind" || a.Name.StartsWith("@bind-", System.StringComparison.Ordinal))
                            && SyntaxFactory.ParseExpression(a.Code.Code) is { ContainsDiagnostics: false } bound
                            && BoundName(bound) is { } name)
                        {
                            binds.Add((a, bound, name.Identifier.ValueText, el.IsComponent));
                        }
                    }

                    Collect(el.Children, binds, locals);
                    break;
                case TIf branches:
                    foreach (var branch in branches.Branches)
                    {
                        if (branch.Condition is { } condition)
                        {
                            foreach (var variable in TemplateEmitter.VariablesOf(condition))
                            {
                                locals.Add(variable.Code.TrimStart('@'));
                            }
                        }

                        Collect(branch.Body, binds, locals);
                    }

                    break;
                case TSwitch cases:
                    AddVariables(cases.Value.Code + "\n) { default: break; }", locals);
                    foreach (var c in cases.Cases)
                    {
                        foreach (var label in c.Labels)
                        {
                            AddVariables("0) { case " + label.Code + "\n: break; }", locals);
                        }

                        Collect(c.Body, binds, locals);
                    }

                    break;
                case TForeach { Parts: { } parts } loop:
                    AddParts(parts.Code, locals);
                    Collect(loop.Body, binds, locals);
                    break;
                case TForeach loop:
                    locals.Add(loop.Variable.TrimStart('@'));   // '@Draft' declares 'Draft'
                    Collect(loop.Body, binds, locals);
                    break;
                case TRender { Fallback: { } fallback }:
                    Collect(fallback, binds, locals);
                    break;
            }
        }
    }

    // The variables of a loop that takes its items apart: 'var (key, value)', '(string key, int value)', 'Item? item'.
    private static void AddParts(string parts, HashSet<string> locals)
    {
        foreach (var node in SyntaxFactory.ParseStatement(parts + " = x;").DescendantNodes())
        {
            if (node is SingleVariableDesignationSyntax part)
            {
                locals.Add(part.Identifier.ValueText);
            }
            else if (node is VariableDeclaratorSyntax whole)
            {
                locals.Add(whole.Identifier.ValueText);
            }
        }
    }

    // The variables the value or a label of an '@switch' declares: 'case Signal<string> Draft', '{ Key: var k }', 'when x is T y'.
    private static void AddVariables(string afterSwitch, HashSet<string> locals)
    {
        foreach (var variable in SyntaxFactory.ParseStatement("switch (" + afterSwitch).DescendantNodes().OfType<SingleVariableDesignationSyntax>())
        {
            locals.Add(variable.Identifier.ValueText);
        }
    }
}
