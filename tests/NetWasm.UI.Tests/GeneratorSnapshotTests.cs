using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetWasm.UI.Generator;
using Xunit.Abstractions;

namespace NetWasm.UI.Tests;

/// <summary>
/// Runs <see cref="TemplateGenerator"/> over a fixed set of existing templates (the samples, the site, the
/// <c>dotnet new</c> templates, the benchmark, this project's <c>Templates/</c> and a small curated corpus)
/// and compares every generated <c>.nwui.g.cs</c> with a committed snapshot in
/// <c>GeneratorSnapshots/Expected/&lt;corpus&gt;/</c>. Any change to the generated code for these templates
/// must show up as a reviewed diff of the snapshots. See <c>GeneratorSnapshots/README.md</c>.
/// </summary>
public class GeneratorSnapshotTests(ITestOutputHelper output)
{
    /// <summary>Set to <c>1</c> to rewrite the snapshots instead of comparing them (ignored when <c>CI=true</c>).</summary>
    public const string UpdateVariable = "NWUI_UPDATE_SNAPSHOTS";

    private const string SnapshotDir = "tests/NetWasm.UI.Tests/GeneratorSnapshots/Expected";

    /// <summary>
    /// Each corpus is one project as the build sees it: its <c>.nwui</c> files, its own C# sources (they decide
    /// which props are <c>Prop&lt;T&gt;</c>, which components are generic or take injected constructor parameters)
    /// and its <c>RootNamespace</c>. Paths are repository-relative with <c>/</c>.
    /// </summary>
    private static readonly Corpus[] Corpora =
    [
        new("Counter", "samples/Counter", "Counter"),
        new("Fetch", "samples/Fetch", "Fetch"),
        new("Hosted.Client", "samples/Hosted/Hosted.Client", "Hosted.Client"),
        new("Interop", "samples/Interop", "Interop"),
        new("Primitives", "samples/Primitives", "Primitives"),
        new("Tsp", "samples/Tsp", "Tsp"),
        new("Workers", "samples/Workers", "Workers"),
        new("Site", "site/Site.App", "Site"),
        new("NetWasmBench", "benchmarks/NetWasmBench", "NetWasmBench"),
        new("Template.netwasm-ui", "templates/NetWasm.UI.Templates/templates/netwasm-ui", "NwUiApp"),
        new("Template.netwasm-ui-hosted", "templates/NetWasm.UI.Templates/templates/netwasm-ui-hosted/NwUiApp.Client", "NwUiApp.Client"),
        new("Tests", "tests/NetWasm.UI.Tests", "NetWasm.UI.Tests", TemplateDir: "Templates", ExcludeDir: "GeneratorSnapshots"),
        new("Corpus", "tests/NetWasm.UI.Tests/GeneratorSnapshots/Corpus", "Snapshots"),

        // The templates written for model binding (NetWasmUIModelBinding, which their projects set), with the property
        // on. The corpora above run without it and skip the templates that need it, so every other template is checked
        // on the default path.
        new("Primitives.ModelBinding", "samples/Primitives", "Primitives", ModelBinding: true),
        new("Tests.ModelBinding", "tests/NetWasm.UI.Tests", "NetWasm.UI.Tests", TemplateDir: "Templates", ExcludeDir: "GeneratorSnapshots", ModelBinding: true),

        // The hooks packages turn on (docs/templates.md#hooks-for-packages): blocks a package owns (NetWasmUITemplateBlocks)
        // and attributes on every element of one template (NwUiElementAttributes metadata).
        new("Hooks", "tests/NetWasm.UI.Tests/GeneratorSnapshots/Hooks", "Hooks", TemplateBlocks: "docs;style", ElementAttributes: new Dictionary<string, string>
        {
            ["Scoped.nwui"] = "nw-k3x9a0qe",
            ["Tagged.nwui"] = "data-component=\"Tagged\" data-theme=dark",
        }),
    ];

    /// <summary>
    /// The templates (paths from the project directory) written for model binding: a <see cref="Corpus.ModelBinding"/>
    /// corpus snapshots only them. A corpus without model binding skips the ones that need it
    /// (<see cref="ModelBindingTemplate.Needed"/>) and snapshots the others as usual.
    /// </summary>
    private static readonly Dictionary<string, ModelBindingTemplate[]> ModelBindingTemplates = new(StringComparer.Ordinal)
    {
        ["samples/Primitives"] = [new("TypedBindDemo.nwui")],
        ["tests/NetWasm.UI.Tests"] =
        [
            new("Templates/BindNames.nwui", Needed: false),
            new("Templates/CallbackHost.nwui"),
            new("Templates/EmailInput.nwui", Needed: false),
            new("Templates/EmailInputs.nwui", Needed: false),
            new("Templates/FieldIds.nwui", Needed: false),
            new("Templates/FileNameBinds.nwui"),
            new("Templates/GenericModelBinds.nwui"),
            new("Templates/InputBinds.nwui"),
            new("Templates/SwitchBinds.nwui", Needed: false),
            new("Templates/ModelBinds.nwui"),
            new("Templates/ModelForward.nwui", Needed: false),
            new("Templates/TypedBinds.nwui"),
        ],
    };

    public static TheoryData<string> CorpusNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in Corpora)
        {
            data.Add(c.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CorpusNames))]
    public void Generated_code_matches_the_snapshots(string name)
    {
        var corpus = Corpora.Single(c => c.Name == name);
        var root = RepoRoot();
        var generated = Generate(root, corpus);
        Assert.NotEmpty(generated);

        var dir = Path.Combine(root, SnapshotDir, corpus.Name);
        var expected = Directory.Exists(dir)
            ? Directory.GetFiles(dir).ToDictionary(f => Path.GetFileName(f), f => Normalize(File.ReadAllText(f)), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        var changed = new List<string>();
        var report = new StringBuilder();
        foreach (var (hint, source) in generated)
        {
            if (!expected.TryGetValue(hint, out var old))
            {
                changed.Add(hint);
                report.Append("\n+++ new, no snapshot yet: ").Append(hint).Append('\n');
                AppendHead(report, source);
            }
            else if (old != source)
            {
                changed.Add(hint);
                report.Append("\n--- ").Append(hint).Append(" (snapshot)\n+++ ").Append(hint).Append(" (generated now)\n");
                AppendDiff(report, old, source);
            }
        }

        var removed = expected.Keys.Where(k => !generated.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        foreach (var hint in removed)
        {
            report.Append("\n--- removed, snapshot without generated code: ").Append(hint).Append('\n');
        }

        if (changed.Count == 0 && removed.Count == 0)
        {
            return;
        }

        if (UpdateRequested())
        {
            Directory.CreateDirectory(dir);
            foreach (var hint in changed)
            {
                File.WriteAllText(Path.Combine(dir, hint), generated[hint], new UTF8Encoding(false));
            }

            foreach (var hint in removed)
            {
                File.Delete(Path.Combine(dir, hint));
            }

            output.WriteLine($"Updated {changed.Count + removed.Count} snapshot(s) in {SnapshotDir}/{corpus.Name}:{report}");
            return;
        }

        Assert.Fail(
            $"The generated code for {changed.Count + removed.Count} template(s) of '{corpus.Name}' ({corpus.ProjectDir}) differs from " +
            $"the snapshots in {SnapshotDir}/{corpus.Name}.\n\n" +
            "Templates that do not use a new feature must generate the same code byte for byte; new template features must be " +
            "opt-in. If this change is intended, update the snapshots and explain the change in the pull request:\n\n" +
            $"    {UpdateVariable}=1 dotnet test tests/NetWasm.UI.Tests --filter GeneratorSnapshotTests\n" +
            $"    PowerShell: $env:{UpdateVariable}=1; dotnet test tests/NetWasm.UI.Tests --filter GeneratorSnapshotTests; Remove-Item env:{UpdateVariable}\n" +
            report);
    }

    /// <summary>
    /// With the hooks turned on but not used (block tags listed, no template has such a block, and blank
    /// <c>NwUiElementAttributes</c> metadata on every file), every corpus generates exactly its snapshots: a package
    /// that lists a tag or leaves the metadata empty changes nothing for other templates.
    /// </summary>
    [Theory]
    [MemberData(nameof(CorpusNames))]
    public void Hooks_that_a_template_does_not_use_change_nothing(string name)
    {
        var corpus = Corpora.Single(c => c.Name == name);
        if (corpus.TemplateBlocks is not null || corpus.ElementAttributes is not null)
        {
            return;
        }

        var root = RepoRoot();
        var generated = Generate(root, corpus with { TemplateBlocks = "style;docs;i18n", ElementAttributes = new Dictionary<string, string> { ["*"] = " " } });
        var dir = Path.Combine(root, SnapshotDir, corpus.Name);
        var differ = generated
            .Where(g => !File.Exists(Path.Combine(dir, g.Key)) || Normalize(File.ReadAllText(Path.Combine(dir, g.Key))) != g.Value)
            .Select(g => g.Key)
            .ToList();

        Assert.True(differ.Count == 0, $"Unused hooks changed the generated code of '{corpus.Name}': {string.Join(", ", differ)}");
    }

    /// <summary>
    /// The hole list the generator writes next to a template's markup is the one the runtime's scanner (and the host)
    /// finds in it, for every generated template.
    /// </summary>
    [Theory]
    [MemberData(nameof(CorpusNames))]
    public void Generated_hole_lists_match_the_markup(string name)
    {
        var generated = Generate(RepoRoot(), Corpora.Single(c => c.Name == name));
        var count = generated.Sum(g => TemplateHoles.AssertMatchTheMarkup(g.Value));

        Assert.True(count > 0, $"No template found in the generated code of '{name}'.");
    }

    [Fact]
    public void Every_snapshot_folder_belongs_to_a_corpus()
    {
        var dir = Path.Combine(RepoRoot(), SnapshotDir);
        var unknown = Directory.GetDirectories(dir)
            .Select(Path.GetFileName)
            .Where(d => Corpora.All(c => c.Name != d))
            .ToList();

        Assert.True(unknown.Count == 0, $"Snapshot folders without a corpus in {nameof(GeneratorSnapshotTests)}: {string.Join(", ", unknown)}. Delete them.");
    }

    [Fact]
    public void Diff_shows_the_changed_lines_with_context()
    {
        var report = new StringBuilder();
        AppendDiff(report, "a\nb\nc\nd\ne\nf\ng\nh\n", "a\nb\nc\nd\nX\nf\ng\nh\ni\n");

        Assert.Equal("@@ -2,7 +2,8 @@\n b\n c\n d\n-e\n+X\n f\n g\n h\n+i\n", report.ToString());
    }

    /// <summary>Generated sources by hint name, with <c>\n</c> line endings.</summary>
    private static SortedDictionary<string, string> Generate(string root, Corpus corpus)
    {
        var projectDir = Path.Combine(root, corpus.ProjectDir);
        var templateDir = corpus.TemplateDir is null ? projectDir : Path.Combine(projectDir, corpus.TemplateDir);
        var templates = Files(templateDir, "*.nwui", corpus.ExcludeDir)
            .Select(f => (AdditionalText)new InMemoryText(VirtualPath(root, f), Normalize(File.ReadAllText(f))))
            .ToArray();
        Assert.NotEmpty(templates);

        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var sources = Files(projectDir, "*.cs", corpus.ExcludeDir)
            .Select(f => CSharpSyntaxTree.ParseText(Normalize(File.ReadAllText(f)), parse, VirtualPath(root, f)))
            .ToArray();
        var compilation = CSharpCompilation.Create(
            corpus.Name,
            sources,
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // The same properties the build makes visible (CompilerVisibleProperty): no other options, so every
        // opt-in feature is off, except model binding in a ModelBinding corpus.
        var properties = new Dictionary<string, string>
        {
            ["build_property.RootNamespace"] = corpus.RootNamespace,
            ["build_property.ProjectDir"] = "/_/" + corpus.ProjectDir + "/",
        };
        if (corpus.ModelBinding)
        {
            properties["build_property.NetWasmUIModelBinding"] = "true";
        }

        if (corpus.TemplateBlocks is not null)
        {
            // As NetWasm.UI.targets passes it: ',' for ';', which starts a comment in the compiler's .editorconfig.
            properties["build_property._NetWasmUITemplateBlocks"] = corpus.TemplateBlocks.Replace(';', ',');
        }

        // NwUiElementAttributes metadata by file, as the build passes it (CompilerVisibleItemMetadata); "*" for every file.
        var metadata = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (file, value) in corpus.ElementAttributes ?? new Dictionary<string, string>())
        {
            var paths = file == "*" ? templates.Select(t => t.Path) : [$"/_/{corpus.ProjectDir}/{file}"];
            foreach (var path in paths)
            {
                Assert.Contains(templates, t => t.Path == path);
                metadata[path] = new() { ["build_metadata.AdditionalFiles.NwUiElementAttributes"] = value };
            }
        }

        var options = new Options(properties, metadata);
        var driver = CSharpGeneratorDriver.Create(
            new[] { new TemplateGenerator().AsSourceGenerator() },
            templates,
            parse,
            options);
        var result = driver.RunGenerators(compilation).GetRunResult().Results.Single();

        // Templates outside this corpus (see ModelBindingTemplates), by virtual path and by the hint name of their code.
        var listed = ModelBindingTemplates.TryGetValue(corpus.ProjectDir, out var list) ? list : [];
        Assert.True(!corpus.ModelBinding || listed.Length > 0, $"'{corpus.Name}' turns model binding on but lists no template.");
        var missing = listed.Where(o => templates.All(t => t.Path != PathOf(o))).Select(o => o.Path).ToList();
        Assert.True(missing.Count == 0, $"{nameof(ModelBindingTemplates)} lists templates that '{corpus.Name}' doesn't have: {string.Join(", ", missing)}");
        var skipped = corpus.ModelBinding
            ? templates.Select(t => t.Path).Where(p => listed.All(o => p != PathOf(o))).ToHashSet(StringComparer.Ordinal)
            : listed.Where(o => o.Needed).Select(PathOf).ToHashSet(StringComparer.Ordinal);
        string PathOf(ModelBindingTemplate t) => $"/_/{corpus.ProjectDir}/{t.Path}";
        var skippedHints = skipped
            .Select(p => p[$"/_/{corpus.ProjectDir}/".Length..].Replace('/', '.') + ".g.cs")
            .ToHashSet(StringComparer.Ordinal);

        Assert.Null(result.Exception);
        var diagnostics = result.Diagnostics.Where(d => !skipped.Contains(d.Location.GetLineSpan().Path)).ToList();
        Assert.True(
            diagnostics.Count == 0,
            $"The generator reported diagnostics for '{corpus.Name}':\n{string.Join("\n", diagnostics)}");

        var generated = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in result.GeneratedSources)
        {
            if (!skippedHints.Contains(s.HintName))
            {
                generated.Add(s.HintName, Normalize(s.SourceText.ToString()));
            }
        }

        return generated;
    }

    /// <summary>
    /// A fixed, repository-relative path (<c>/_/samples/Counter/Page.nwui</c>) in place of the checkout's, so
    /// <c>#line</c> directives and namespaces are the same on every machine.
    /// </summary>
    private static string VirtualPath(string root, string file) =>
        "/_/" + Path.GetRelativePath(root, file).Replace('\\', '/');

    private static IEnumerable<string> Files(string dir, string pattern, string? excludeDir)
    {
        return Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split('/', '\\').Any(IsExcluded))
            .OrderBy(f => f.Replace('\\', '/'), StringComparer.Ordinal);

        bool IsExcluded(string part) => part is "bin" or "obj" or "node_modules" || part == excludeDir;
    }

    /// <summary>The generator only needs to recognise <c>Component</c> subclasses, so the references are minimal and fixed.</summary>
    private static List<MetadataReference> References()
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(NetWasm.UI.Primitives.Accordion).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(global::Primitives.Theme.Expander).Assembly.Location));
        return refs;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private static bool UpdateRequested() =>
        Environment.GetEnvironmentVariable(UpdateVariable) == "1" &&
        !string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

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

    private const int MaxReportLines = 80;

    private static void AppendHead(StringBuilder report, string text)
    {
        var lines = text.Split('\n');
        foreach (var line in lines.Take(MaxReportLines))
        {
            report.Append('+').Append(line).Append('\n');
        }

        if (lines.Length > MaxReportLines)
        {
            report.Append($"… {lines.Length - MaxReportLines} more line(s)\n");
        }
    }

    /// <summary>A unified diff (3 lines of context) of two texts, at most <see cref="MaxReportLines"/> lines.</summary>
    private static void AppendDiff(StringBuilder report, string before, string after)
    {
        var a = before.Split('\n');
        var b = after.Split('\n');
        if (a.Length > 0 && a[^1].Length == 0 && b.Length > 0 && b[^1].Length == 0)
        {
            a = a[..^1];
            b = b[..^1];
        }

        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)])
        {
            suffix++;
        }

        var ops = Edits(a[prefix..^suffix], b[prefix..^suffix]);
        if (ops is null)
        {
            report.Append($"(too many changed lines to diff: {a.Length - prefix - suffix} before, {b.Length - prefix - suffix} after)\n");
            return;
        }

        // Line-level script for the whole text: ' ' kept, '-' removed, '+' added.
        var script = new List<(char Op, string Line, int A, int B)>();
        for (var i = 0; i < prefix; i++)
        {
            script.Add((' ', a[i], i, i));
        }

        int ai = prefix, bi = prefix;
        foreach (var op in ops)
        {
            script.Add(op switch
            {
                ' ' => (' ', a[ai], ai++, bi++),
                '-' => ('-', a[ai], ai++, bi),
                _ => ('+', b[bi], ai, bi++),
            });
        }

        for (var i = 0; i < suffix; i++)
        {
            script.Add((' ', a[ai], ai++, bi++));
        }

        const int context = 3;
        var written = 0;
        var k = 0;
        while (k < script.Count)
        {
            if (script[k].Op == ' ')
            {
                k++;
                continue;
            }

            var start = Math.Max(0, k - context);
            var end = k;
            for (var j = k; j < script.Count; j++)
            {
                if (script[j].Op != ' ')
                {
                    end = j;
                }
                else if (j - end > 2 * context)
                {
                    break;
                }
            }

            end = Math.Min(script.Count - 1, end + context);
            var aCount = 0;
            var bCount = 0;
            for (var j = start; j <= end; j++)
            {
                aCount += script[j].Op != '+' ? 1 : 0;
                bCount += script[j].Op != '-' ? 1 : 0;
            }

            report.Append($"@@ -{script[start].A + 1},{aCount} +{script[start].B + 1},{bCount} @@\n");
            for (var j = start; j <= end; j++)
            {
                if (written++ == MaxReportLines)
                {
                    report.Append("… (diff truncated; update the snapshots locally and use git diff to see all of it)\n");
                    return;
                }

                report.Append(script[j].Op).Append(script[j].Line).Append('\n');
            }

            k = end + 1;
        }
    }

    /// <summary>Longest-common-subsequence edit script; null when the changed region is too large to diff cheaply.</summary>
    private static List<char>? Edits(string[] a, string[] b)
    {
        if ((long)a.Length * b.Length > 4_000_000)
        {
            return null;
        }

        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var ops = new List<char>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                ops.Add(' ');
                x++;
                y++;
            }
            else if (x < a.Length && (y == b.Length || lcs[x + 1, y] >= lcs[x, y + 1]))
            {
                ops.Add('-');
                x++;
            }
            else
            {
                ops.Add('+');
                y++;
            }
        }

        return ops;
    }

    /// <param name="TemplateBlocks">The <c>NetWasmUITemplateBlocks</c> property; unset when null.</param>
    /// <param name="ElementAttributes">
    /// <c>NwUiElementAttributes</c> metadata by template path (from the project directory, or <c>*</c> for all); none when null.
    /// </param>
    private sealed record Corpus(string Name, string ProjectDir, string RootNamespace, string? TemplateDir = null, string? ExcludeDir = null, bool ModelBinding = false, string? TemplateBlocks = null, Dictionary<string, string>? ElementAttributes = null);

    /// <summary>A template written for model binding; <paramref name="Needed"/> when it doesn't compile without it.</summary>
    private sealed record ModelBindingTemplate(string Path, bool Needed = true);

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
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
