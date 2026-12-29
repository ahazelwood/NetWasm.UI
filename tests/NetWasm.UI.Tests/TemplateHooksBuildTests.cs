using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// The template hooks as packages use them, through MSBuild and the <c>.editorconfig</c> the compiler reads its settings
/// from (where <c>;</c> and <c>#</c> start a comment). Two stand-in packages extend the same project: one adds block tags
/// in its props and an attribute at evaluation, the other adds a tag and an attribute from a target listed in
/// <c>NwUiPrepareTemplatesDependsOn</c>. MSBuild writes the real <c>.editorconfig</c>; Roslyn's own parser reads it, and
/// the generator runs with exactly those options.
/// </summary>
public class TemplateHooksBuildTests
{
    private const string Card = "<div class=\"card\">\n  <p>@Title</p>\n</div>\n\n<style>.card { color: red; }</style>\n<docs>Shows @( a title { </docs>\n<i18n>{\"title\": \"@\"}</i18n>\n\n@prop string Title = \"\";\n";

    private const string Plain = "<p class=\"plain\">Plain</p>\n";

    [Fact]
    public void Two_packages_extend_the_same_templates_through_the_build()
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-hooks-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "Card.nwui"), Card);
            File.WriteAllText(Path.Combine(dir, "Plain.nwui"), Plain);
            Directory.CreateDirectory(Path.Combine(dir, "pkg"));

            // Package B: everything at evaluation.
            File.WriteAllText(Path.Combine(dir, "pkg", "B.props"), """
                <Project>
                  <PropertyGroup><NetWasmUITemplateBlocks>$(NetWasmUITemplateBlocks);docs;i18n</NetWasmUITemplateBlocks></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(dir, "pkg", "B.targets"), """
                <Project>
                  <ItemGroup>
                    <!-- As docs/templates.md shows it. -->
                    <AdditionalFiles Update="**/*.nwui"
                                     NwUiElementAttributes="%(NwUiElementAttributes) data-component=&quot;%(Filename)&quot;" />
                  </ItemGroup>
                </Project>
                """);

            // Package A: from a target, as a package that first computes something (a hash, say) would.
            File.WriteAllText(Path.Combine(dir, "pkg", "A.targets"), """
                <Project>
                  <PropertyGroup><NwUiPrepareTemplatesDependsOn>$(NwUiPrepareTemplatesDependsOn);_PkgAPrepare</NwUiPrepareTemplatesDependsOn></PropertyGroup>
                  <Target Name="_PkgAPrepare">
                    <PropertyGroup><NetWasmUITemplateBlocks>$(NetWasmUITemplateBlocks);style</NetWasmUITemplateBlocks></PropertyGroup>
                    <ItemGroup>
                      <AdditionalFiles Condition="'%(Filename)%(Extension)' == 'Card.nwui'">
                        <NwUiElementAttributes>%(NwUiElementAttributes) nw-k3x9a0qe</NwUiElementAttributes>
                      </AdditionalFiles>
                    </ItemGroup>
                  </Target>
                </Project>
                """);

            var build = Path.Combine(root, "src", "NetWasm.UI", "build");
            File.WriteAllText(Path.Combine(dir, "App.csproj"), $$"""
                <Project>
                  <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
                  <Import Project="{{build}}/NetWasm.UI.props" />
                  <Import Project="pkg/B.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <RootNamespace>App</RootNamespace>
                  </PropertyGroup>
                  <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
                  <Import Project="{{build}}/NetWasm.UI.targets" />
                  <Import Project="pkg/A.targets" />
                  <Import Project="pkg/B.targets" />
                </Project>
                """);

            MSBuild(dir, "App.csproj", "-restore", "-t:GenerateMSBuildEditorConfigFile");
            var editorConfig = Directory.GetFiles(Path.Combine(dir, "obj"), "App.GeneratedMSBuildEditorConfig.editorconfig", SearchOption.AllDirectories).Single();
            var set = AnalyzerConfigSet.Create(ImmutableArray.Create(AnalyzerConfig.Parse(File.ReadAllText(editorConfig), editorConfig)));

            // Both packages' tags, the one added from a target included, with nothing cut off at a ';'.
            Assert.Equal(",docs,i18n,style", set.GlobalConfigOptions.AnalyzerOptions["build_property._netwasmuitemplateblocks"]);
            var card = Path.Combine(dir, "Card.nwui");
            var plain = Path.Combine(dir, "Plain.nwui");
            Assert.Equal("data-component=\"Card\" nw-k3x9a0qe", set.GetOptionsForSourcePath(card).AnalyzerOptions["build_metadata.additionalfiles.nwuielementattributes"]);

            var generated = Generate(set, dir, (card, Card), (plain, Plain));

            Assert.Contains("new(\"<div data-component=\\\"Card\\\" nw-k3x9a0qe class=\\\"card\\\"><p data-component=\\\"Card\\\" nw-k3x9a0qe><!--$--></p></div>\", \"div,$\")", generated["Card.nwui.g.cs"], StringComparison.Ordinal);
            Assert.DoesNotContain("color: red", generated["Card.nwui.g.cs"], StringComparison.Ordinal);
            Assert.Contains("new(\"<p data-component=\\\"Plain\\\" class=\\\"plain\\\">Plain</p>\", \"p\")", generated["Plain.nwui.g.cs"], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Runs the generator with the options of <paramref name="set"/>, as the compiler would; fails on any diagnostic.</summary>
    private static Dictionary<string, string> Generate(AnalyzerConfigSet set, string dir, params (string Path, string Text)[] templates)
    {
        var global = set.GlobalConfigOptions.AnalyzerOptions.ToDictionary(p => p.Key, p => p.Value);
        global["build_property.projectdir"] = dir + Path.DirectorySeparatorChar;
        var files = templates.ToDictionary(t => t.Path, t => set.GetOptionsForSourcePath(t.Path).AnalyzerOptions.ToDictionary(p => p.Key, p => p.Value));
        var compilation = CSharpCompilation.Create(
            "App",
            [],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location), MetadataReference.CreateFromFile(typeof(Component).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            [new TemplateGenerator().AsSourceGenerator()],
            templates.Select(t => (AdditionalText)new InMemoryText(t.Path, t.Text)),
            new CSharpParseOptions(LanguageVersion.Preview),
            new Options(global, files));
        var result = driver.RunGenerators(compilation).GetRunResult().Results.Single();

        Assert.Null(result.Exception);
        Assert.True(result.Diagnostics.IsEmpty, string.Join("\n", result.Diagnostics));
        return result.GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText.ToString());
    }

    private static void MSBuild(string dir, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add("-nologo");
        start.ArgumentList.Add("-nodeReuse:false");
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
        process.BeginOutputReadLine();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"dotnet msbuild failed ({process.ExitCode}):\n{output}\n{error}");
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NetWasm.UI.slnx not found above " + AppContext.BaseDirectory);
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class Options(Dictionary<string, string> global, Dictionary<string, Dictionary<string, string>> files) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values(new());

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Values(files.TryGetValue(textFile.Path, out var values) ? values : new());
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value) || values.TryGetValue(key.ToLowerInvariant(), out value);
    }
}
