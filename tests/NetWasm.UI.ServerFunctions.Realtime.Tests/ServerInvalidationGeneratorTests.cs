using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.ServerFunctions.Generator;

namespace NetWasm.UI.ServerFunctions.Realtime.Tests;

public sealed class ServerInvalidationGeneratorTests
{
    private static readonly CSharpParseOptions Parse = CSharpParseOptions.Default
        .WithLanguageVersion(LanguageVersion.Preview)
        .WithFeatures([new("InterceptorsNamespaces", "NetWasm.UI.Generated")]);

    private const string Source = """
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using NetWasm.UI;
        using NetWasm.UI.Realtime;
        using NetWasm.UI.ServerFunctions;
        using NetWasm.UI.ServerFunctions.Realtime;

        namespace App;

        public sealed record Chat(string Text) : IRealtimeEvent;

        public interface IOrdersApi : IServerContract
        {
            [Query]
            Task<string[]> ListAsync(string? filter, int page, CancellationToken ct);

            [Invalidates(nameof(ListAsync))]
            Task SaveAsync(int id, CancellationToken ct);

            [Invalidates(nameof(ListAsync))]
            [BroadcastInvalidations(InvalidationAudience.User)]
            Task StarAsync(int id, CancellationToken ct);

            [Invalidates(nameof(ListAsync))]
            [BroadcastInvalidations(InvalidationAudience.None)]
            Task TouchAsync(CancellationToken ct);
        }

        public sealed class OrdersApi : IOrdersApi
        {
            public Task<string[]> ListAsync(string? filter, int page, CancellationToken ct) => Task.FromResult(new string[0]);
            public Task SaveAsync(int id, CancellationToken ct) => Task.CompletedTask;
            public Task StarAsync(int id, CancellationToken ct) => Task.CompletedTask;
            public Task TouchAsync(CancellationToken ct) => Task.CompletedTask;
        }

        """;

    [Fact]
    public void The_client_filter_names_the_connection_the_server_registers_audiences_and_keys_have_a_helper()
    {
        var (generated, diagnostics) = Run(Source + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices s)
                {
                    s.AddServerClient<IOrdersApi>();
                    s.AddRealtime(o => o.Receive<Chat>());
                }

                public static void Server(IServiceCollection s) => s.AddServerService<IOrdersApi, OrdersApi>(o => o.AllowAnonymous());

                public static NetWasm.UI.Data.QueryKey Key() => OrdersApiQueries.ListKey("a", 2);
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("ServerInvalidation.CreateClientFilter()", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("class InvalidateFilter", generated, StringComparison.Ordinal);
        Assert.Contains("SetBroadcast(services, \"orders-api.star\", global::NetWasm.UI.ServerFunctions.Realtime.InvalidationAudience.User)", generated, StringComparison.Ordinal);
        Assert.Contains("SetBroadcast(services, \"orders-api.touch\", global::NetWasm.UI.ServerFunctions.Realtime.InvalidationAudience.None)", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("\"orders-api.save\", global", generated, StringComparison.Ordinal);
        Assert.Contains("QueryKey ListKey(string? filter, int page)", generated, StringComparison.Ordinal);

        // Receive<T>() lists the app's events; the invalidation event joins them without being named.
        Assert.Contains("\"nwui.invalidate\"", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""
        [Query]
        [BroadcastInvalidations(InvalidationAudience.User)]
        Task<string[]> FindAsync(CancellationToken ct);
        """, "only a command that invalidates queries")]
    [InlineData("""
        [Command]
        [BroadcastInvalidations(InvalidationAudience.User)]
        Task PingAsync(CancellationToken ct);
        """, "invalidates no queries")]
    [InlineData("""
        [Invalidates(typeof(IOrdersApi))]
        [BroadcastInvalidations((InvalidationAudience)7)]
        Task OddAsync(CancellationToken ct);
        """, "must name InvalidationAudience")]
    public void A_misplaced_or_invalid_BroadcastInvalidations_reports_NWUI217(string member, string message)
    {
        var (_, diagnostics) = Run(Source.Replace("public sealed class OrdersApi", "public interface IOtherApi : IServerContract\n{\n" + member + "\n}\n\npublic sealed class OrdersApi", StringComparison.Ordinal) + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices s) => s.AddServerClient<IOtherApi>();
            }
            """);

        var d = Assert.Single(diagnostics, static d => d.Id == "NWUI217");
        Assert.Contains(message, d.GetMessage(), StringComparison.Ordinal);
    }

    private static (string Generated, IReadOnlyList<Diagnostic> Diagnostics) Run(string source)
    {
        var refs = new List<MetadataReference>();
        // Not this assembly: its own contracts and events would be discovered as references.
        var self = typeof(ServerInvalidationGeneratorTests).Assembly.Location;
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            if (!string.Equals(path, self, StringComparison.OrdinalIgnoreCase))
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        foreach (var assembly in new[]
        {
            typeof(Component).Assembly, typeof(ServerOperation).Assembly, typeof(NetWasm.UI.Data.QueryKey).Assembly,
            typeof(NetWasm.UI.Realtime.RealtimeClient).Assembly, typeof(ServerInvalidated).Assembly, typeof(IServerInvalidator).Assembly,
        })
        {
            if (!refs.OfType<PortableExecutableReference>().Any(r => string.Equals(r.FilePath, assembly.Location, StringComparison.OrdinalIgnoreCase)))
            {
                refs.Add(MetadataReference.CreateFromFile(assembly.Location));
            }
        }

        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(source.Replace("\r\n", "\n", StringComparison.Ordinal), Parse, path: "C:\\p\\App.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([JsonGenerator.Value, new ServerFunctionGenerator().AsSourceGenerator(), new RealtimeGenerator().AsSourceGenerator()], parseOptions: Parse);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        var errors = output.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .Where(d => !generatorDiagnostics.Any(g => g.Location == d.Location));
        var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(static t => t.ToString()));
        return (generated, [.. generatorDiagnostics.Where(static d => d.Id.StartsWith("NWUI", StringComparison.Ordinal)), .. errors]);
    }

    private static readonly Lazy<ISourceGenerator> JsonGenerator = new(static () =>
    {
        var assembly = System.Reflection.Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generators", "System.Text.Json.SourceGeneration.dll"));
        var generator = (IIncrementalGenerator)Activator.CreateInstance(assembly.GetType("System.Text.Json.SourceGeneration.JsonSourceGenerator", throwOnError: true)!)!;
        return generator.AsSourceGenerator();
    });
}
