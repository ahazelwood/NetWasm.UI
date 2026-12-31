using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// The value of an <c>@on…</c> attribute that is code to run rather than a handler: <c>Flip(post)</c>,
/// <c>count.Value++</c>, <c>await Save(); Close();</c>. It is emitted as the body of a lambda:
/// <see cref="Prefix"/>, the code as written, <see cref="Suffix"/>.
/// </summary>
/// <remarks>
/// Decided from syntax alone. A method name, a lambda, a conditional and every other expression C# does not allow as a
/// statement is a handler already, and <see cref="Of"/> returns null for it.
/// </remarks>
internal sealed class HandlerCode
{
    /// <summary>The name code to run can use for the event, as in <c>OnKey(e, post)</c>.</summary>
    public const string EventVariable = "e";

    private HandlerCode(string prefix, string suffix, bool mayReturnHandler, bool takesEvent = false)
    {
        Prefix = prefix;
        Suffix = suffix;
        MayReturnHandler = mayReturnHandler;
        TakesEvent = takesEvent;
    }

    public string Prefix { get; }

    public string Suffix { get; }

    /// <summary>
    /// A call or an assignment: its value can be a delegate, which then is the handler (<c>MakeHandler(x)</c>). Only its
    /// type tells, so C# overload resolution decides. With <see cref="TakesEvent"/> such a value is an error: the event is
    /// known only when it fires, too late to make its handler.
    /// </summary>
    public bool MayReturnHandler { get; }

    /// <summary>Whether it is a lambda with the event as its parameter (<see cref="WithEvent"/>): the handler itself.</summary>
    public bool TakesEvent { get; }

    /// <summary>
    /// The lambda <c>e =&gt; code</c> when the code uses a name <c>e</c> that it doesn't declare itself; null otherwise.
    /// The caller knows whether that name already means something in the template.
    /// </summary>
    public HandlerCode? WithEvent(string code)
    {
        // Most code has no such word, and needs no second parse.
        if (!HasWord(code) || Body(Prefix + code + "\n" + Suffix) is not { } lambda || !UsesEvent(lambda))
        {
            return null;
        }

        return new HandlerCode(Prefix.Replace("()", EventVariable), Suffix, MayReturnHandler, takesEvent: true);
    }

    /// <summary>Whether <paramref name="code"/> has <see cref="EventVariable"/> as a word, in any role.</summary>
    public static bool HasWord(string code)
    {
        for (var i = code.IndexOf(EventVariable, System.StringComparison.Ordinal); i >= 0; i = code.IndexOf(EventVariable, i + 1, System.StringComparison.Ordinal))
        {
            if ((i == 0 || !IsWordPart(code[i - 1])) && (i + 1 == code.Length || !IsWordPart(code[i + 1])))
            {
                return true;
            }
        }

        return false;

        static bool IsWordPart(char c) => c == '_' || char.IsLetterOrDigit(c);
    }

    private static bool UsesEvent(ParenthesizedLambdaExpressionSyntax lambda)
    {
        var uses = false;
        foreach (var node in lambda.Body.DescendantNodesAndSelf())
        {
            var declared = node switch
            {
                ParameterSyntax p => p.Identifier,
                VariableDeclaratorSyntax v => v.Identifier,
                SingleVariableDesignationSyntax d => d.Identifier,
                ForEachStatementSyntax f => f.Identifier,
                CatchDeclarationSyntax c => c.Identifier,
                LocalFunctionStatementSyntax l => l.Identifier,
                _ => default,
            };
            if (declared.ValueText == EventVariable)
            {
                return false;
            }

            uses |= node is IdentifierNameSyntax { Identifier.ValueText: EventVariable } name && !IsMemberName(name);
        }

        return uses;
    }

    // The 'e' of 'x.e', 'x?.e', 'F(e: 1)' and 'new P { e = 1 }' is a member's or a parameter's name.
    internal static bool IsMemberName(IdentifierNameSyntax name) => name.Parent switch
    {
        MemberAccessExpressionSyntax m => m.Name == name,
        MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax => true,
        QualifiedNameSyntax q => q.Right == name,
        AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } a => a.Left == name,
        _ => false,
    };

    public static HandlerCode? Of(string code)
    {
        // The usual value besides a lambda, a method name, needs no parse.
        if (IsName(code))
        {
            return null;
        }

        // 'async' makes 'await' a keyword in the body. Whether the lambda needs it is known after the parse.
        if (Body("async () => " + code + "\n") is { ExpressionBody: { } expression } lambda)
        {
            if (expression is AwaitExpressionSyntax || (IsStatement(expression) && Awaits(lambda)))
            {
                return new HandlerCode("async () => ", string.Empty, mayReturnHandler: false);
            }

            return expression switch
            {
                PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax when IsStatement(expression) => new HandlerCode("() => ", string.Empty, mayReturnHandler: false),
                ThrowExpressionSyntax => new HandlerCode("() => ", string.Empty, mayReturnHandler: false),

                // 'saved = null' has the type of 'saved'. When that is a delegate it would count as a call that returns a
                // handler: it would run while the element is built, and there is no handler in it.
                AssignmentExpressionSyntax { Right: LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression } }
                    => new HandlerCode("() => ", string.Empty, mayReturnHandler: false),
                _ when IsStatement(expression) => new HandlerCode("() => ", string.Empty, mayReturnHandler: true),
                _ => null,
            };
        }

        // The last ';' is optional, as it is for a single expression.
        foreach (var end in new[] { " }", "; }" })
        {
            if (Body("async () => {" + code + "\n" + end) is { Block: { } body } block)
            {
                return body.Statements.Any(DoesSomething)
                    ? new HandlerCode(Awaits(block) ? "async () => {" : "() => {", end, mayReturnHandler: false)
                    : null;
            }
        }

        // Statements with a syntax error: as a block, C# reports the error itself, not that a value was expected.
        return LooksLikeStatements(code) ? new HandlerCode("() => {", " }", mayReturnHandler: false) : null;
    }

    private static bool IsName(string code)
    {
        foreach (var c in code)
        {
            if (c != '.' && c != '_' && !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        // 'throw x' and 'await x' have a space between two words.
        return code.Trim().IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) < 0;
    }

    // The lambda, when all of the text is one without syntax errors.
    private static ParenthesizedLambdaExpressionSyntax? Body(string text) =>
        SyntaxFactory.ParseExpression(text) is ParenthesizedLambdaExpressionSyntax lambda && !lambda.ContainsDiagnostics
        && IsBlank(text, lambda.FullSpan.Length)
            ? lambda
            : null;

    // Only white space and comments from there on: the parser leaves what follows the lambda's last line break out of it.
    private static bool IsBlank(string text, int start)
    {
        if (start == text.Length)
        {
            return true;
        }

        var trivia = SyntaxFactory.ParseLeadingTrivia(text.Substring(start));
        return trivia.FullSpan.Length == text.Length - start && trivia.All(static t => !t.IsDirective && !t.ContainsDiagnostics);
    }

    // A value that is only a comment, ';' or '{ }' has no code: as a handler that does nothing, it would hide a mistake.
    private static bool DoesSomething(StatementSyntax statement) =>
        statement is not (EmptyStatementSyntax or BlockSyntax { Statements.Count: 0 });

    // The expressions C# allows as a statement, but 'new': 'new Action(Save)' is a handler.
    private static bool IsStatement(ExpressionSyntax expression) => expression switch
    {
        InvocationExpressionSyntax or AssignmentExpressionSyntax or AwaitExpressionSyntax => true,
        ConditionalAccessExpressionSyntax c => IsStatement(c.WhenNotNull),
        PostfixUnaryExpressionSyntax p => p.IsKind(SyntaxKind.PostIncrementExpression) || p.IsKind(SyntaxKind.PostDecrementExpression),
        PrefixUnaryExpressionSyntax p => p.IsKind(SyntaxKind.PreIncrementExpression) || p.IsKind(SyntaxKind.PreDecrementExpression),
        _ => false,
    };

    // An 'await' of the lambda itself, not of a function inside it.
    private static bool Awaits(ParenthesizedLambdaExpressionSyntax lambda) =>
        lambda.Body.DescendantNodesAndSelf(static n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .Any(static n => n switch
            {
                AwaitExpressionSyntax => true,
                CommonForEachStatementSyntax f => f.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword),
                UsingStatementSyntax u => u.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword),
                LocalDeclarationStatementSyntax d => d.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword),
                _ => false,
            });

    private static bool LooksLikeStatements(string code)
    {
        var tokens = SyntaxFactory.ParseTokens(code);
        if (tokens.First().Kind() is SyntaxKind.OpenBraceToken or SyntaxKind.IfKeyword or SyntaxKind.ForKeyword or SyntaxKind.ForEachKeyword
            or SyntaxKind.WhileKeyword or SyntaxKind.DoKeyword or SyntaxKind.TryKeyword or SyntaxKind.UsingKeyword or SyntaxKind.ReturnKeyword)
        {
            return true;
        }

        var depth = 0;
        foreach (var token in tokens)
        {
            switch (token.Kind())
            {
                case SyntaxKind.SemicolonToken when depth == 0:
                    return true;
                case SyntaxKind.OpenBraceToken or SyntaxKind.OpenParenToken or SyntaxKind.OpenBracketToken:
                    depth++;
                    break;
                case SyntaxKind.CloseBraceToken or SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken:
                    depth--;
                    break;
            }
        }

        return false;
    }
}
