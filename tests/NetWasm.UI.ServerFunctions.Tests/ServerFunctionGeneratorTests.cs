using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.ServerFunctions.Generator;

namespace NetWasm.UI.ServerFunctions.Tests;

public sealed class ServerFunctionGeneratorTests
{
    private static readonly CSharpParseOptions Parse = CSharpParseOptions.Default
        .WithLanguageVersion(LanguageVersion.Preview)
        .WithFeatures([new("InterceptorsNamespaces", "NetWasm.UI.Generated")]);

    private const string Usings = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json.Serialization;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using NetWasm.UI;
        using NetWasm.UI.ServerFunctions;

        public sealed record Item(int Id, string Name);

        [JsonSerializable(typeof(Item))]
        [JsonSerializable(typeof(Item[]))]
        [JsonSerializable(typeof(string))]
        internal sealed partial class ItemJson : JsonSerializerContext;

        """;

    private const string ValidContract = """
        [ServerContract(typeof(ItemJson))]
        public interface IItemsApi
        {
            [Query("items.list.v1", Transfer = true)]
            Task<Item[]> ListAsync([Required, StringLength(20)] string filter, [Range(1, 100)] int take, bool? archived, CancellationToken ct);

            [Query("items.get.v1", Path = "/api/items/{id}")]
            Task<Item?> GetAsync(long id, string? fields, CancellationToken ct);
        }

        public sealed class ItemsApi : IItemsApi
        {
            public Task<Item[]> ListAsync(string filter, int take, bool? archived, CancellationToken ct) => Task.FromResult(new Item[0]);
            public Task<Item?> GetAsync(long id, string? fields, CancellationToken ct) => Task.FromResult<Item?>(null);
        }

        """;

    [Fact]
    public void A_valid_contract_with_a_client_and_a_server_registration_compiles_without_diagnostics()
    {
        var (generated, diagnostics) = Run(ValidContract + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IItemsApi>();
                public static void Server(IServiceCollection services) => services.AddServerService<IItemsApi, ItemsApi>(o => o.AllowAnonymous());
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("public static class ItemsApiOperations", generated);
        Assert.Contains("\"/api/fn/items.list.v1\"", generated);
        Assert.Contains("\"/api/items/{id}\"", generated);
        Assert.Contains("file sealed class ServerClientProxy_", generated);
        Assert.Contains("file sealed class ServerGuard_", generated);
    }

    [Fact]
    public void Operations_carry_the_ID_route_transfer_policy_parameters_and_codec_for_query_helpers()
    {
        var ops = WeatherApiOperations.GetForecastAsync;
        Assert.Equal("weather.forecast.v1", ops.Id);
        Assert.Equal("/api/weatherforecast", ops.Route);
        Assert.True(ops.Transfer);
        Assert.Empty(ops.Parameters);
        Assert.StartsWith("weather.forecast.v1@", ops.Signature);
        Assert.Equal(WeatherApi.Forecast, ops.Deserialize(ops.Serialize(WeatherApi.Forecast)));

        var search = OrdersApiOperations.SearchAsync;
        Assert.False(search.Transfer);
        Assert.Equal("/api/fn/orders.search.v1", search.Route);
        Assert.Equal(["customer", "take", "minTotal", "paid", "note"], search.Parameters.Select(static p => p.Name));
        Assert.Equal(
            [ServerParameterType.String, ServerParameterType.Int32, ServerParameterType.Int64, ServerParameterType.Boolean, ServerParameterType.String],
            search.Parameters.Select(static p => p.Type));
        Assert.Equal([false, false, true, true, true], search.Parameters.Select(static p => p.IsNullable));
        Assert.True(search.Parameters[0].Required);
        Assert.Equal((2, 40), (search.Parameters[0].MinLength, search.Parameters[0].MaxLength));
        Assert.Equal((1L, 50L), (search.Parameters[1].Minimum!.Value, search.Parameters[1].Maximum!.Value));
        Assert.True(OrdersApiOperations.GetAsync.Parameters[0].InPath);
        Assert.True(OrdersApiOperations.GetAsync.ResultNullable);
    }

    [Fact]
    public void Operations_use_the_JSON_contexts_typed_property_for_each_result_type()
    {
        var (generated, diagnostics) = Run("""
            public sealed record Row(int Id);
            public sealed record Page<T>(T[] Rows);
            public static class Outer<T> { public sealed record Inner(T Value); }
            [JsonSerializable(typeof(System.Collections.Generic.List<Row>))]
            [JsonSerializable(typeof(System.Collections.Generic.Dictionary<string, Row>))]
            [JsonSerializable(typeof(int?))]
            [JsonSerializable(typeof(Row[,]))]
            [JsonSerializable(typeof(Row[][]))]
            [JsonSerializable(typeof(Page<Row>))]
            [JsonSerializable(typeof(Outer<long>.Inner))]
            [JsonSerializable(typeof(Row), TypeInfoPropertyName = "SingleRow")]
            internal sealed partial class RowJson : JsonSerializerContext;
            [ServerContract(typeof(RowJson))]
            public interface IRowsApi
            {
                [Query("rows.list.v1")] Task<System.Collections.Generic.List<Row>> ListAsync(CancellationToken ct);
                [Query("rows.map.v1")] Task<System.Collections.Generic.Dictionary<string, Row>> MapAsync(CancellationToken ct);
                [Query("rows.count.v1")] Task<int?> CountAsync(CancellationToken ct);
                [Query("rows.grid.v1")] Task<Row[,]> GridAsync(CancellationToken ct);
                [Query("rows.jagged.v1")] Task<Row[][]> JaggedAsync(CancellationToken ct);
                [Query("rows.page.v1")] Task<Page<Row>> PageAsync(CancellationToken ct);
                [Query("rows.inner.v1")] Task<Outer<long>.Inner> InnerAsync(CancellationToken ct);
                [Query("rows.get.v1")] Task<Row?> GetAsync(int id, CancellationToken ct);
            }
            """);

        Assert.Empty(diagnostics);
        foreach (var property in new[] { "ListRow", "DictionaryStringRow", "NullableInt32", "RowArray2D", "RowArrayArray", "PageRow", "InnerInt64", "SingleRow" })
        {
            Assert.Contains("RowJson.Default." + property + ",", generated);
        }

        Assert.DoesNotContain("GetTypeInfo", generated);
    }

    [Fact]
    public void The_signature_is_stable_and_changes_with_the_result_shape_the_route_or_the_arguments()
    {
        static string Signature(string contract)
        {
            var (generated, diagnostics) = Run(contract);
            Assert.Empty(diagnostics);
            var start = generated.IndexOf("\"items.get.v1@", StringComparison.Ordinal);
            return generated.Substring(start, generated.IndexOf('"', start + 1) - start + 1);
        }

        const string contract = """
            public sealed record Row(int Id, string Name);
            [JsonSerializable(typeof(Row))] internal sealed partial class RowJson : JsonSerializerContext;
            [ServerContract(typeof(RowJson))]
            public interface IRowsApi
            {
                [Query("items.get.v1")]
                Task<Row> GetAsync(int id, CancellationToken ct);
            }
            """;

        var original = Signature(contract);
        Assert.Equal(original, Signature(contract));
        Assert.Equal(original, Signature(contract.Replace("CancellationToken ct", "CancellationToken cancellationToken")));
        Assert.NotEqual(original, Signature(contract.Replace("Row(int Id, string Name)", "Row(int Id, string Name, int Stock)")));
        Assert.NotEqual(original, Signature(contract.Replace("Row(int Id, string Name)", "Row(long Id, string Name)")));
        Assert.NotEqual(original, Signature(contract.Replace("int id,", "long id,")));
        Assert.NotEqual(original, Signature(contract.Replace("[Query(\"items.get.v1\")]", "[Query(\"items.get.v1\", Path = \"/api/rows\")]")));
    }

    [Theory]
    [InlineData("[Query(\"Items.Get\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI203")]
    [InlineData("[Query(\"items.get\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI203")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(CancellationToken ct); [Query(\"items.get.v1\")] Task<Item> OtherAsync(CancellationToken ct);", "NWUI203")]
    [InlineData("[Query(\"items.get.v1\", Path = \"api/items\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\", Path = \"/api/items/{id}\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\", Path = \"/api/items/{name}\")] Task<Item> GetAsync(string name, CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\", Path = \"/api/items?x=1\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\")] Item Get(CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(int id);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(Item filter, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(System.DateTime at, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(ref int id, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync<T>(CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync([EmailAddress] string to, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync([StringLength(5)] int id, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<System.Collections.Generic.List<Item>> GetAsync(CancellationToken ct);", "NWUI205")]
    [InlineData("Task<Item> GetAsync(CancellationToken ct);", "NWUI201")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(CancellationToken ct); string Name { get; }", "NWUI201")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(CancellationToken ct); [Query(\"items.get.v2\")] Task<Item> GetAsync(int id, CancellationToken ct);", "NWUI201")]
    public void An_invalid_operation_is_reported_on_the_contract(string members, string id)
    {
        var (_, diagnostics) = Run($$"""
            [ServerContract(typeof(ItemJson))]
            public interface IBadApi
            {
                {{members}}
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData("[ServerContract(typeof(string))] public interface IBadApi { }", "NWUI205")]
    [InlineData("public interface IBase { } [ServerContract(typeof(ItemJson))] public interface IBadApi : IBase { }", "NWUI201")]
    [InlineData("public static class Outer { [ServerContract(typeof(ItemJson))] public interface IBadApi { } }", "NWUI201")]
    [InlineData("[ServerContract(typeof(ItemJson))] public interface IBadApi<T> { }", "NWUI201")]
    public void An_invalid_contract_declaration_is_reported(string source, string id)
    {
        var (_, diagnostics) = Run(source);

        Assert.Equal(id, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void A_nullable_result_uses_the_metadata_of_its_type()
    {
        var (_, diagnostics) = Run("""
            [ServerContract(typeof(ItemJson))]
            public interface IOkApi
            {
                [Query("items.get.v1")] Task<Item?> GetAsync(CancellationToken ct);
                [Query("items.name.v1")] Task<string?> NameAsync(CancellationToken ct);
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("services.AddServerClient<ItemsApi>()")]
    [InlineData("services.AddServerClient<System.IDisposable>()")]
    public void Registering_a_type_that_is_not_a_contract_is_an_error(string call)
    {
        var (_, diagnostics) = Run(ValidContract + $$"""
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => {{call}};
            }
            """);

        Assert.Equal("NWUI206", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void A_contract_has_one_server_implementation_and_shares_no_ID_or_route_with_another()
    {
        var (_, diagnostics) = Run(ValidContract + """
            public sealed class OtherItemsApi : IItemsApi
            {
                public Task<Item[]> ListAsync(string filter, int take, bool? archived, CancellationToken ct) => Task.FromResult(new Item[0]);
                public Task<Item?> GetAsync(long id, string? fields, CancellationToken ct) => Task.FromResult<Item?>(null);
            }

            [ServerContract(typeof(ItemJson))]
            public interface IClashApi
            {
                [Query("items.clash.v1", Path = "/API/Items/{id}")] Task<Item> GetAsync(int id, CancellationToken ct);
            }

            public sealed class ClashApi : IClashApi
            {
                public Task<Item> GetAsync(int id, CancellationToken ct) => Task.FromResult(new Item(id, ""));
            }

            public static class Setup
            {
                public static void Server(IServiceCollection services)
                {
                    services.AddServerService<IItemsApi, ItemsApi>(o => o.AllowAnonymous());
                    services.AddServerService<IItemsApi, ItemsApi>(o => o.AllowAnonymous());
                    services.AddServerService<IItemsApi, OtherItemsApi>(o => o.AllowAnonymous());
                    services.AddServerService<IClashApi, ClashApi>(o => o.AllowAnonymous());
                }
            }
            """);

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static d => Assert.Equal("NWUI206", d.Id));
        Assert.Contains("already registered", diagnostics[0].GetMessage());
        Assert.Contains("/API/Items/{id}", diagnostics[1].GetMessage());
    }

    [Fact]
    public void Query_helpers_are_generated_only_when_the_project_references_NwUi_Data()
    {
        Assert.DoesNotContain("ItemsApiQueries", Run(ValidContract).Generated);

        var (generated, diagnostics) = Run(ValidContract + """
            public static class Pages
            {
                public static object Read(IItemsApi api, System.Func<string> filter) =>
                    (NetWasm.UI.Data.Query.Create(() => api.ListRequest(filter(), 10, null)), api.ListQuery("a", 1, false), api.GetQuery(7, null), api.GetRequest(7, "x"));
            }
            """, data: true);

        Assert.Empty(diagnostics);
        Assert.Contains("public static class ItemsApiQueries", generated);
        Assert.Contains("__ListAsyncKey.With(filter).With(take).With(archived)", generated);
        Assert.Contains("ItemsApiOperations.ListAsync.Signature", generated);
        Assert.DoesNotContain("__GetAsyncTransfer", generated);
    }

    private static (string Generated, IReadOnlyList<Diagnostic> Diagnostics) Run(string source, bool data = false)
    {
        var refs = new List<MetadataReference>();
        var dataPath = typeof(NetWasm.UI.Data.Query).Assembly.Location;
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            if (data || !string.Equals(path, dataPath, StringComparison.OrdinalIgnoreCase))
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(ServerOperation).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(ServerServices).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(Usings + source, Parse, path: "C:\\p\\Api.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([JsonGenerator.Value, new ServerFunctionGenerator().AsSourceGenerator()], parseOptions: Parse);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        // Generator diagnostics, plus compiler errors in the generated code or the source it rewrote.
        var errors = output.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error || (d.Severity == DiagnosticSeverity.Warning && d.Id.StartsWith("CS86", StringComparison.Ordinal)))
            .Where(d => !generatorDiagnostics.Any(g => g.Location == d.Location));
        var generated = string.Join("\n", output.SyntaxTrees.Skip(1)
            .Where(static t => t.FilePath.Contains("ServerFunctionGenerator", StringComparison.Ordinal))
            .Select(static t => t.ToString()));
        return (generated, [.. generatorDiagnostics.Where(static d => d.Id.StartsWith("NWUI", StringComparison.Ordinal)), .. errors]);
    }

    private static readonly Lazy<ISourceGenerator> JsonGenerator = new(static () =>
    {
        var assembly = System.Reflection.Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generators", "System.Text.Json.SourceGeneration.dll"));
        var generator = (IIncrementalGenerator)Activator.CreateInstance(assembly.GetType("System.Text.Json.SourceGeneration.JsonSourceGenerator", throwOnError: true)!)!;
        return generator.AsSourceGenerator();
    });
}
