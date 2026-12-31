using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// Whether part of a template uses a variable declared outside it: whether its name stands for that variable anywhere in the
/// C# of its expressions, attributes, handlers, conditions and loops. Markup and text don't count, and neither does a member's
/// name (<c>x.item</c>), a type, or a name that a lambda, loop, pattern or slot in between declares again.
/// </summary>
/// <remarks>Decided from syntax alone. Code with a syntax error is read as far as it can be: C# reports the error.</remarks>
internal static class NameUses
{
    /// <summary>Whether <paramref name="nodes"/> use <paramref name="name"/>, which has no <c>@</c> in front.</summary>
    public static bool In(IEnumerable<TNode> nodes, string name)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); // see TemplateEmitter.EmitNode
        foreach (var node in nodes)
        {
            var uses = node switch
            {
                TExpr e => In(e.Code.Code, name),
                TRender r => In(r.Code.Code, name) || (r.Fallback is { } fallback && In(fallback, name)),
                TElement el => el.Attributes.Exists(a => In(a, name)) || InChildren(el, name),
                TIf branches => In(branches, name),
                TSwitch cases => In(cases, name),
                TForeach loop => In(loop.Collection.Code, name) || (!Declares(loop, name) && In(loop.Body, name)),
                _ => false,
            };
            if (uses)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="code"/>, an expression or the statements of a handler, uses <paramref name="name"/>.</summary>
    public static bool In(string code, string name) => HasText(code, name) && In(Parse(code), name);

    /// <summary>The variables of a loop that takes its items apart: <c>var (key, value)</c>, <c>(string key, int value)</c>, <c>Item? item</c>.</summary>
    public static IEnumerable<string> PartsOf(string parts)
    {
        foreach (var node in SyntaxFactory.ParseStatement(parts + " = x;").DescendantNodes())
        {
            if (node is SingleVariableDesignationSyntax part)
            {
                yield return part.Identifier.ValueText;
            }
            else if (node is VariableDeclaratorSyntax whole)
            {
                yield return whole.Identifier.ValueText;
            }
        }
    }

    private static bool In(TAttribute attribute, string name)
    {
        // These are read as text: an event's name, a date or number format, and a list of keys.
        if (attribute.Code is { } code)
        {
            return attribute.Name is not ("@bind:event" or "@bind:format")
                && !attribute.Name.EndsWith(":keys", System.StringComparison.Ordinal)
                && In(code.Code, name);
        }

        return attribute.Segments.Exists(s => s.IsCode && In(s.Text, name));
    }

    // <template context="row"> and <KeepAlive context="tab"> name a parameter that their content can use. The fallback of an
    // <ErrorBoundary> has one called 'error' without that.
    private static bool InChildren(TElement el, string name)
    {
        if (el.Tag is "template" or "KeepAlive" && ContextOf(el) == name)
        {
            return false;
        }

        return el.Tag == "ErrorBoundary" && name == "error"
            ? In(el.Children.Where(static c => c is not TElement { Tag: "template" } t || ContextOf(t) is not null), name)
            : In(el.Children, name);
    }

    private static string? ContextOf(TElement el) =>
        el.Attributes.Find(static a => a.Name == "context" && a.Segments.Count == 1)?.Segments[0].Text.Trim();

    // A variable of a condition is in scope in its block and in every 'else' after it.
    private static bool In(TIf node, string name)
    {
        foreach (var branch in node.Branches)
        {
            if (branch.Condition is { } condition)
            {
                if (In(condition.Code, name))
                {
                    return true;
                }

                if (TemplateEmitter.VariablesOf(condition).Exists(v => v.Code.TrimStart('@') == name))
                {
                    return false;
                }
            }

            if (In(branch.Body, name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool In(TSwitch node, string name)
    {
        if (In(node.Value.Code, name))
        {
            return true;
        }

        if (TemplateEmitter.VariablesOf(node.Value).Exists(v => v.Code.TrimStart('@') == name))
        {
            return false;
        }

        foreach (var c in node.Cases)
        {
            var declared = false;
            foreach (var label in c.Labels)
            {
                if (!HasText(label.Code, name))
                {
                    continue;
                }

                var parsed = SyntaxFactory.ParseStatement("switch (0) { case " + label.Code + "\n: break; }");
                if (In(parsed, name))
                {
                    return true;
                }

                declared |= parsed.DescendantNodes().Any(n => IsVariable(n, name));
            }

            if (!declared && In(c.Body, name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Declares(TForeach loop, string name) =>
        loop.Parts is { } parts ? PartsOf(parts.Code).Contains(name) : loop.Variable.TrimStart('@') == name;

    // Nearly always false, without a parse.
    private static bool HasText(string code, string name) => code.IndexOf(name, System.StringComparison.Ordinal) >= 0;

    // Handlers can be statements, and 'await' is a keyword only in an async function.
    private static SyntaxNode Parse(string code) =>
        SyntaxFactory.ParseExpression(code + "\n") is { ContainsDiagnostics: false } expression
            ? expression
            : SyntaxFactory.ParseExpression("async () => {" + code + "\n; }");

    private static bool In(SyntaxNode code, string name)
    {
        List<SyntaxNode>? scopes = null;
        foreach (var node in code.DescendantNodesAndSelf())
        {
            if (node is not IdentifierNameSyntax identifier || identifier.Identifier.ValueText != name || !IsVariableName(identifier))
            {
                continue;
            }

            scopes ??= code.DescendantNodesAndSelf().Where(n => IsVariable(n, name)).Select(n => ScopeOf(n, code)).ToList();
            if (!scopes.Exists(scope => scope.Span.Contains(identifier.Span) && !IsSource(scope, identifier)))
            {
                return true;
            }
        }

        return false;
    }

    // Not the name of a member, a parameter or a type. A constant in a pattern is no variable either.
    private static bool IsVariableName(IdentifierNameSyntax name) =>
        !HandlerCode.IsMemberName(name)
        && !SyntaxFacts.IsInTypeOnlyContext(name)
        && name.Parent is not ConstantPatternSyntax
        && !name.Ancestors().Any(a => a is ExpressionColonSyntax path && path.Expression.Span.Contains(name.Span));   // '{ item.Size: > 1 }'

    private static bool IsVariable(SyntaxNode node, string name) => name == node switch
    {
        ParameterSyntax p => p.Identifier.ValueText,
        VariableDeclaratorSyntax v => v.Identifier.ValueText,
        SingleVariableDesignationSyntax d => d.Identifier.ValueText,
        ForEachStatementSyntax f => f.Identifier.ValueText,
        CatchDeclarationSyntax c => c.Identifier.ValueText,
        LocalFunctionStatementSyntax l => l.Identifier.ValueText,
        FromClauseSyntax f => f.Identifier.ValueText,
        LetClauseSyntax l => l.Identifier.ValueText,
        JoinClauseSyntax j => j.Identifier.ValueText,
        JoinIntoClauseSyntax i => i.Identifier.ValueText,
        QueryContinuationSyntax c => c.Identifier.ValueText,
        _ => null,
    };

    // The part of the code where a variable has its name.
    private static SyntaxNode ScopeOf(SyntaxNode variable, SyntaxNode code)
    {
        switch (variable)
        {
            case ForEachStatementSyntax loop:
                return loop.Statement;
            case QueryClauseSyntax or JoinIntoClauseSyntax or QueryContinuationSyntax:
                return variable.FirstAncestorOrSelf<QueryExpressionSyntax>() ?? code;
        }

        foreach (var node in variable.Ancestors())
        {
            if (node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or SwitchExpressionArmSyntax or BlockSyntax
                or SwitchStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax or UsingStatementSyntax or FixedStatementSyntax
                or CatchClauseSyntax or IfStatementSyntax or WhileStatementSyntax or LockStatementSyntax)
            {
                return node;
            }
        }

        return code;
    }

    // 'from item in item.Tags': the list a query starts with is read before the query's own variables exist.
    private static bool IsSource(SyntaxNode scope, SyntaxNode name) =>
        scope is QueryExpressionSyntax query && query.FromClause.Expression.Span.Contains(name.Span);
}
