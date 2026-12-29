using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Tests;

/// <summary>Reads the static templates (<c>__nwT0</c>, …) out of generated code.</summary>
internal static class TemplateHoles
{
    /// <summary>Checks each template's hole list against a scan of its markup, and returns how many there were.</summary>
    public static int AssertMatchTheMarkup(string generatedCode)
    {
        var count = 0;
        foreach (var field in CSharpSyntaxTree.ParseText(generatedCode).GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (!field.Identifier.Text.StartsWith("__nwT", StringComparison.Ordinal) || field.Initializer is null)
            {
                continue;
            }

            // new(html, holes) or Template.Svg(html, holes), perhaps with .Listen(...) calls after it.
            var arguments = field.Initializer.DescendantNodes().OfType<ArgumentListSyntax>()
                .Single(a => a.Parent is BaseObjectCreationExpressionSyntax
                    || a.Parent is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Svg" } })
                .Arguments.Select(a => ((LiteralExpressionSyntax)a.Expression).Token.ValueText).ToArray();
            Assert.Equal(2, arguments.Length);
            Assert.Equal(List(new Template(arguments[0])), arguments[1]);
            Assert.Equal(arguments[1], List(new Template(arguments[0], arguments[1])));
            count++;
        }

        return count;
    }

    /// <summary>A template's holes as the constructor takes them.</summary>
    public static string List(Template template)
    {
        var holes = template.InstanceAt(1);
        return string.Join(",", Enumerable.Range(0, template.HoleCount).Select(i => template.KindOf(i) switch
        {
            Template.TextHole => "$",
            Template.AnchorHole => "@",
            _ => holes.Element(i).Tag,
        }));
    }
}
