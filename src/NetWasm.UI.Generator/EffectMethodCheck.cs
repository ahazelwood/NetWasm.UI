using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>[Effect]</c> and <c>[Watch]</c> on a method of a C# file are an error: only a template's generated <c>Build</c> can
/// start them, and without the error the method would never run.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EffectMethodCheck : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor EffectError = new(
        "NWUI025", "Invalid [Effect] or [Watch] method", "{0}", "NetWasm.UI.Reactive", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        Check(context, "Effect", static name => $"new Effect({name});");
        Check(context, "Watch", static name => $"Watch(() => …, {name});");
    }

    private static void Check(IncrementalGeneratorInitializationContext context, string attribute, System.Func<string, string> instead)
    {
        var methods = context.SyntaxProvider.ForAttributeWithMetadataName(
            "NetWasm.UI.Reactive." + attribute + "Attribute",
            static (node, _) => node is MethodDeclarationSyntax or LocalFunctionStatementSyntax,
            static (ctx, _) => (Name: ctx.TargetSymbol.Name, Location: (ctx.TargetNode is MethodDeclarationSyntax m ? m.Identifier : ((LocalFunctionStatementSyntax)ctx.TargetNode).Identifier).GetLocation()));
        context.RegisterSourceOutput(methods, (spc, m) => spc.ReportDiagnostic(Diagnostic.Create(EffectError, m.Location,
            $"[{attribute}] method '{m.Name}' is in a C# file, where nothing would start it: it works in the @code of a template. Here, write '{instead(m.Name)}' in OnInit or Build.")));
    }
}
