using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Tests;

/// <summary>
/// The <c>SignalList</c> overloads of <c>Each</c> and <c>Rows</c> next to the older ones, compiled at C# 11, 12 and the
/// newest version: every call compiles with no ambiguity (CS0121), and each binds to the overload written after it.
/// A list, an array, a method group returning one, or a signal keeps the overload it had before; a SignalList, given
/// directly, by a lambda or by a method group, gets the new one.
/// </summary>
public class SignalListOverloadTests
{
    private const string Calls = """
        using System;
        using System.Collections.Generic;
        using NetWasm.UI;
        using NetWasm.UI.Reactive;
        using static NetWasm.UI.Html;

        static class Calls
        {
            static readonly SignalList<int> signalList = new();
            static readonly List<int> list = new();
            static readonly int[] array = new int[0];
            static readonly IReadOnlyList<int> readOnly = list;
            static readonly Signal<IReadOnlyList<int>> signal = new(new int[0]);
            static readonly Template template = null!;
            static SignalList<int> GetSignalList() => signalList;
            static List<int> GetList() => list;
            static Node Row(int i) => null!;

            static void HtmlCalls()
            {
                Each(signalList, i => i, Row); // SignalList<T>
                Each(() => signalList, i => i, Row); // Func<SignalList<T>>
                Each(GetSignalList, i => i, Row); // Func<SignalList<T>>
                Each(() => list, i => i, Row); // Func<IReadOnlyList<T>>
                Each(GetList, i => i, Row); // Func<IReadOnlyList<T>>
                Each(() => array, i => i, Row); // Func<IReadOnlyList<T>>
                Each(() => readOnly, i => i, Row); // Func<IReadOnlyList<T>>
                Each(signal, i => i, Row); // IReadOnlySignal<IReadOnlyList<T>>
            }

            static void TemplateCalls()
            {
                TemplateRuntime.Each(() => signalList, i => i, Row); // Func<SignalList<T>>
                TemplateRuntime.Each(GetSignalList, i => i, Row); // Func<SignalList<T>>
                TemplateRuntime.Each(() => list, i => i, Row); // Func<IReadOnlyList<T>>
                TemplateRuntime.Each(GetList, i => i, Row); // Func<IReadOnlyList<T>>
                TemplateRuntime.Each(() => array, i => i, Row); // Func<IReadOnlyList<T>>
                TemplateRuntime.Each(() => signal, i => i, Row); // Func<IReadOnlySignal<IReadOnlyList<T>>>
                TemplateRuntime.Each(() => signalList, Row); // Func<SignalList<T>>
                TemplateRuntime.Each(GetSignalList, Row); // Func<SignalList<T>>
                TemplateRuntime.Each(() => list, Row); // Func<IReadOnlyList<T>>
                TemplateRuntime.Each(() => array, Row); // Func<IReadOnlyList<T>>
                TemplateRuntime.Each(() => signal, Row); // Func<IReadOnlySignal<IReadOnlyList<T>>>
                TemplateRuntime.Rows(() => signalList, i => i, template, 1, null, null); // Func<SignalList<T>>
                TemplateRuntime.Rows(GetSignalList, i => i, template, 1, null, null); // Func<SignalList<T>>
                TemplateRuntime.Rows(() => list, i => i, template, 1, null, null); // Func<IReadOnlyList<T>>
                TemplateRuntime.Rows(() => array, i => i, template, 1, null, null); // Func<IReadOnlyList<T>>
                TemplateRuntime.Rows(() => signal, i => i, template, 1, null, null); // Func<IReadOnlySignal<IReadOnlyList<T>>>
                TemplateRuntime.Rows(() => signalList, template, 1, null, null); // Func<SignalList<T>>
                TemplateRuntime.Rows(GetSignalList, template, 1, null, null); // Func<SignalList<T>>
                TemplateRuntime.Rows(() => list, template, 1, null, null); // Func<IReadOnlyList<T>>
                TemplateRuntime.Rows(() => array, template, 1, null, null); // Func<IReadOnlyList<T>>
                TemplateRuntime.Rows(() => signal, template, 1, null, null); // Func<IReadOnlySignal<IReadOnlyList<T>>>
            }
        }
        """;

    // An IList<T> that is not also an IReadOnlyList<T> has no overload, before these overloads as after: each call is an
    // error, and none of them an ambiguity.
    private const string IListCalls = """
        using System.Collections.Generic;
        using NetWasm.UI;
        using static NetWasm.UI.Html;

        static class IListCalls
        {
            static readonly IList<int> list = new List<int>();
            static Node Row(int i) => null!;

            static void Calls()
            {
                Each(() => list, i => i, Row);
                TemplateRuntime.Each(() => list, Row);
                TemplateRuntime.Rows(() => list, i => i, (Template)null!, 1, null, null);
            }
        }
        """;

    private static CSharpCompilation Compile(string code, string version)
    {
        Assert.True(LanguageVersionFacts.TryParse(version, out var languageVersion), version);
        var framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var ui = typeof(Component).Assembly.Location;
        var references = framework
            .Where(path => !string.Equals(Path.GetFileName(path), Path.GetFileName(ui), StringComparison.OrdinalIgnoreCase))
            .Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(ui));
        return CSharpCompilation.Create(
            "OverloadCheck",
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(languageVersion))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    [Theory]
    [InlineData("11")]
    [InlineData("12")]
    [InlineData("latest")]
    public void Each_and_rows_bind_without_ambiguity_to_the_overload_for_their_argument(string version)
    {
        var compilation = Compile(Calls, version);

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var tree = compilation.SyntaxTrees[0];
        var model = compilation.GetSemanticModel(tree);
        var calls = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(c => c.Parent is ExpressionStatementSyntax)
            .ToList();
        Assert.Equal(29, calls.Count);
        foreach (var call in calls)
        {
            var expected = call.Parent!.GetTrailingTrivia().Single(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia)).ToString()[3..];
            var method = Assert.IsAssignableFrom<IMethodSymbol>(model.GetSymbolInfo(call).Symbol);
            var bound = method.OriginalDefinition.Parameters[0].Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            Assert.True(expected == bound, $"C# {version}: {call} bound to {bound}, not {expected}");
        }
    }

    [Theory]
    [InlineData("11")]
    [InlineData("12")]
    [InlineData("latest")]
    public void An_IList_that_is_no_read_only_list_finds_no_overload_and_no_ambiguity(string version)
    {
        var errors = Compile(IListCalls, version).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.DoesNotContain(errors, d => d.Id == "CS0121");
        // One error at least per call, on its line.
        var lines = errors.Select(d => d.Location.GetLineSpan().StartLinePosition.Line).Distinct().Count();
        Assert.True(lines == 3, string.Join("\n", errors));
    }
}
