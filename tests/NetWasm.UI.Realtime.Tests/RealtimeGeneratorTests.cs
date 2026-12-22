using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.ServerFunctions.Generator;

namespace NetWasm.UI.Realtime.Tests;

public sealed class RealtimeGeneratorTests
{
    private static readonly CSharpParseOptions Parse = CSharpParseOptions.Default
        .WithLanguageVersion(LanguageVersion.Preview)
        .WithFeatures([new("InterceptorsNamespaces", "NetWasm.UI.Generated")]);

    private const string Usings = """
        using System;
        using NetWasm.UI;
        using NetWasm.UI.Realtime;
        using Microsoft.Extensions.DependencyInjection;

        """;

    private const string Events = """
        namespace App;
        public sealed record OrderUpdated(int Id, string Status) : IRealtimeEvent;
        [RealtimeEvent("chat.message")]
        public sealed record ChatMessage(string Room, string Text) : IRealtimeEvent;

        """;

    [Fact]
    public void Valid_registrations_report_nothing_and_the_client_gets_only_its_format()
    {
        var (generated, diagnostics) = Run(Events + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices s) => s.AddRealtime(o => o.UseMessagePack().Receive<ChatMessage>());
                public static void Server(IServiceCollection s) => s.AddRealtime(o => o.AllowAnonymous());
            }
            """);

        Assert.Empty(diagnostics);
        var client = Section(generated, "RealtimeClientRegistrations");
        Assert.Contains("chat.message", client, StringComparison.Ordinal);
        Assert.DoesNotContain("App.OrderUpdated", client, StringComparison.Ordinal);
        Assert.Contains("App.OrderUpdated", Section(generated, "RealtimeServerRegistrations"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("s.AddRealtime(Configure)")]
    [InlineData("s.AddRealtime(o => { if (Flag) o.UseJson(); })")]
    [InlineData("s.AddRealtime(o => o.UseJson().UseMessagePack())")]
    [InlineData("s.AddRealtime(o => Helper(o))")]
    public void Options_the_generator_cannot_read_report_NWUI213(string call)
    {
        var (_, diagnostics) = Run(Events + $$"""
            public static class Setup
            {
                static bool Flag;
                static void Configure(RealtimeOptions o) { }
                static void Helper(RealtimeOptions o) { }
                public static void Client(NetWasmAppServices s) => {{call}};
            }
            """);

        Assert.Contains(diagnostics, static d => d.Id == "NWUI213");
    }

    [Fact]
    public void A_duplicate_Receive_reports_NWUI214()
    {
        var (_, diagnostics) = Run(Events + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices s) => s.AddRealtime(o => o.Receive<ChatMessage>().Receive<ChatMessage>());
            }
            """);

        Assert.Contains(diagnostics, static d => d.Id == "NWUI214");
    }

    [Fact]
    public void Duplicate_event_ids_report_NWUI215()
    {
        var (_, diagnostics) = Run(Events + """
            [RealtimeEvent("chat.message")]
            public sealed record Other(int N) : IRealtimeEvent;
            public static class Setup
            {
                public static void Client(NetWasmAppServices s) => s.AddRealtime(o => o.UseJson());
            }
            """);

        Assert.Contains(diagnostics, static d => d.Id == "NWUI215");
    }

    [Theory]
    [InlineData("public abstract record Base(int N) : IRealtimeEvent;")]
    [InlineData("public sealed record Box<T>(T Value) : IRealtimeEvent;")]
    [InlineData("[RealtimeEvent(\"has space\")] public sealed record Spaced(int N) : IRealtimeEvent;")]
    public void Invalid_event_types_report_NWUI216(string type)
    {
        var (_, diagnostics) = Run(Events + type + """

            public static class Setup
            {
                public static void Client(NetWasmAppServices s) => s.AddRealtime(o => o.UseJson());
            }
            """);

        Assert.Contains(diagnostics, static d => d.Id == "NWUI216");
    }

    [Fact]
    public void An_unsupported_member_type_reports_NWUI207()
    {
        var (_, diagnostics) = Run(Events + """
            public sealed record Bad(System.IO.Stream Body) : IRealtimeEvent;
            public static class Setup
            {
                public static void Client(NetWasmAppServices s) => s.AddRealtime(o => o.UseJson());
            }
            """);

        Assert.Contains(diagnostics, static d => d.Id == "NWUI207");
    }

    private static string Section(string generated, string marker)
    {
        var start = generated.IndexOf("class " + marker, StringComparison.Ordinal);
        Assert.True(start >= 0, marker + " was not generated.");
        var end = generated.IndexOf("class Realtime", start + 10, StringComparison.Ordinal);
        return end < 0 ? generated[start..] : generated[start..end];
    }

    private static (string Generated, IReadOnlyList<Diagnostic> Diagnostics) Run(string source)
    {
        var refs = new List<MetadataReference>();
        // Not this assembly: its own event types would be discovered as references.
        var self = typeof(RealtimeGeneratorTests).Assembly.Location;
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            if (!string.Equals(path, self, StringComparison.OrdinalIgnoreCase))
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        foreach (var assembly in new[] { typeof(Component).Assembly, typeof(NetWasm.UI.ServerFunctions.ServerOperation).Assembly, typeof(RealtimeClient).Assembly, typeof(RealtimeServerOptions).Assembly })
        {
            if (!refs.OfType<PortableExecutableReference>().Any(r => string.Equals(r.FilePath, assembly.Location, StringComparison.OrdinalIgnoreCase)))
            {
                refs.Add(MetadataReference.CreateFromFile(assembly.Location));
            }
        }

        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(Usings + source, Parse, path: "C:\\p\\App.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new RealtimeGenerator().AsSourceGenerator()], parseOptions: Parse);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        var errors = output.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .Where(d => !generatorDiagnostics.Any(g => g.Location == d.Location));
        var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(static t => t.ToString()));
        return (generated, [.. generatorDiagnostics.Where(static d => d.Id.StartsWith("NWUI", StringComparison.Ordinal)), .. errors]);
    }
}