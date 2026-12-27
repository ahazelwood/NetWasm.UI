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
        public interface IItemsApi : IServerContract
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
        var codec = ((IServerCodecSource)ClientApp.Resolve<IWeatherApi>(static s => s.AddServerClient<IWeatherApi>(), "http://localhost/")).GetCodec(ops)!;
        Assert.Equal(WeatherApi.Forecast, codec.FromTransfer(codec.ToTransfer(WeatherApi.Forecast)));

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
    public void Generated_codecs_cover_collections_dictionaries_nullable_values_and_generic_records_in_both_formats()
    {
        var (generated, diagnostics) = Run("""
            public sealed record Row(int Id);
            public sealed record Page<T>(T[] Rows);
            public static class Outer<T> { public sealed record Inner(T Value); }
            public interface IRowsApi : IServerContract
            {
                [Query("rows.list.v1")] Task<System.Collections.Generic.List<Row>> ListAsync(CancellationToken ct);
                [Query("rows.map.v1")] Task<System.Collections.Generic.Dictionary<string, Row>> MapAsync(CancellationToken ct);
                [Query("rows.count.v1")] Task<int?> CountAsync(CancellationToken ct);
                [Query("rows.jagged.v1")] Task<Row[][]> JaggedAsync(CancellationToken ct);
                [Query("rows.page.v1")] Task<Page<Row>> PageAsync(CancellationToken ct);
                [Query("rows.inner.v1")] Task<Outer<long>.Inner> InnerAsync(CancellationToken ct);
                [Query("rows.get.v1")] Task<Row?> GetAsync(int id, CancellationToken ct);
            }
            public sealed class RowsApi : IRowsApi
            {
                public Task<System.Collections.Generic.List<Row>> ListAsync(CancellationToken ct) => null!;
                public Task<System.Collections.Generic.Dictionary<string, Row>> MapAsync(CancellationToken ct) => null!;
                public Task<int?> CountAsync(CancellationToken ct) => null!;
                public Task<Row[][]> JaggedAsync(CancellationToken ct) => null!;
                public Task<Page<Row>> PageAsync(CancellationToken ct) => null!;
                public Task<Outer<long>.Inner> InnerAsync(CancellationToken ct) => null!;
                public Task<Row?> GetAsync(int id, CancellationToken ct) => null!;
            }
            public static class Setup
            {
                public static void Json(NetWasmAppServices services) => services.AddServerClient<IRowsApi>();
                public static void MessagePack(NetWasmAppServices services) => services.AddServerClient<IRowsApi>(o => o.UseMessagePack());
                public static void Server(IServiceCollection services) => services.AddServerService<IRowsApi, RowsApi>(o => o.AllowAnonymous());
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("__NwuiJsonCodec", generated);
        Assert.Contains("__NwuiMessagePackCodec", generated);
        Assert.Contains("ServerFormat.MessagePack", generated);
        Assert.DoesNotContain("JsonSerializerContext", generated);
    }

    [Fact]
    public void A_JSON_context_replaces_the_generated_codecs()
    {
        var (generated, diagnostics) = Run(ValidContract + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IItemsApi>(o => o.UseJson(ItemJson.Default));
                public static void Server(IServiceCollection services) =>
                    services.AddServerService<IItemsApi, ItemsApi>(o => o.AllowAnonymous().UseJson(ItemJson.Default));
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("ServerCodec.Json<", generated);
        Assert.Contains("ListAsync, null, null, static", generated);
        Assert.DoesNotContain("__NwuiJsonCodec", generated);
    }

    [Theory]
    [InlineData("System.Collections.Generic.HashSet<Item>")]
    [InlineData("System.Collections.Generic.Dictionary<int, Item>")]
    [InlineData("Item[,]")]
    [InlineData("object")]
    [InlineData("Holder")]
    public void A_result_the_codecs_cannot_write_is_reported_at_the_registration_unless_a_JSON_context_writes_it(string result)
    {
        var contract = $$"""
            public sealed class Holder { public System.IDisposable? Value { get; set; } }
            public interface IOddApi : IServerContract
            {
                [Query("odd.get.v1")] Task<{{result}}> GetAsync(CancellationToken ct);
            }
            """;

        var (_, diagnostics) = Run(contract + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IOddApi>();
            }
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("NWUI207", diagnostic.Id);
        Assert.Contains("UseJson(MyJsonContext.Default)", diagnostic.GetMessage());

        (_, diagnostics) = Run(contract + """
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IOddApi>(o => o.UseJson(ItemJson.Default));
            }
            """);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("o => o.UseJson().UseMessagePack()")]
    [InlineData("o => { if (System.Environment.ProcessorCount > 1) o.UseMessagePack(); }")]
    [InlineData("o => Configure(o)")]
    [InlineData("Configure")]
    public void The_client_format_must_be_written_in_the_options_lambda(string options)
    {
        var (_, diagnostics) = Run(ValidContract + $$"""
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IItemsApi>({{options}});
                private static void Configure(ServerClientOptions o) => o.UseMessagePack();
            }
            """);

        Assert.Equal("NWUI208", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("o => o.AddFilter(Make())")]
    [InlineData("o => o.UseMessagePack().UseRetries(new ServerRetryFilter { MaxRetries = 4 }).AddFilter(Make())")]
    [InlineData("o => o.UseRetries(null)")]
    public void Filters_made_by_helpers_that_never_see_the_options_are_allowed(string options)
    {
        var (generated, diagnostics) = Run(ValidContract + $$"""
            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IItemsApi>({{options}});
                private static IServerClientFilter Make() => new ServerRetryFilter();
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("ServerClient.Register", generated);
    }

    [Fact]
    public void Retries_and_idempotency_are_part_of_the_operation()
    {
        var (generated, diagnostics) = Run("""
            public interface IRetryApi : IServerContract
            {
                [Query(Retries = 0)] Task<Item> GetAsync(CancellationToken ct);
                [Query(Retries = 5)] Task<Item> OtherAsync(CancellationToken ct);
                [Command(Method = ServerMethod.Put, Retries = 1)] Task SaveAsync(int id, CancellationToken ct);
                [Command(Idempotent = true, Retries = 0)] Task SendAsync(int id, CancellationToken ct);
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("{ Idempotent = true, Retries = 0 };", generated);
        Assert.Contains("Retries = 5 };", generated);
        Assert.Contains("Retries = 1 };", generated);
    }

    [Theory]
    [InlineData("[Command] Task SendAsync(int id, CancellationToken ct);", false, false)]
    [InlineData("[Command(Idempotent = true, Retries = 0)] Task SendAsync(int id, CancellationToken ct);", false, true)]
    [InlineData("[Command(Method = ServerMethod.Put)] Task SendAsync(int id, CancellationToken ct);", true, true)]
    [InlineData("[Query] Task<Item> SendAsync(CancellationToken ct);", true, false)]
    public void The_retry_filter_and_idempotency_keys_are_only_referenced_when_used(string operation, bool retried, bool keyed)
    {
        var (generated, diagnostics) = Run($$"""
            public interface IRetryApi : IServerContract
            {
                {{operation}}
            }

            public static class Setup
            {
                public static void Client(NetWasmAppServices services) => services.AddServerClient<IRetryApi>();
                public static void Configured(NetWasmAppServices services) => services.AddServerClient<IRetryApi>(o => o.UseJson());
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Equal(retried, generated.Contains("ServerRetryFilter.Default", StringComparison.Ordinal));
        Assert.Equal(!retried, generated.Contains("Array.Empty<global::NetWasm.UI.ServerFunctions.IServerClientFilter>()", StringComparison.Ordinal));
        Assert.Equal(!retried, generated.Contains("ServerFormat.Json, false, null);", StringComparison.Ordinal));
        Assert.Equal(keyed, generated.Contains("ServerClient.NewIdempotencyKey()", StringComparison.Ordinal));
    }

    [Fact]
    public void Server_options_the_generator_cannot_read_still_get_both_formats_codecs()
    {
        var (generated, diagnostics) = Run(ValidContract + """
            public static class Setup
            {
                public static void Server(IServiceCollection services) => services.AddServerService<IItemsApi, ItemsApi>(Configure);
                private static void Configure(ServerServiceOptions o) => o.AllowAnonymous().UseMessagePack();
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("__NwuiMessagePackCodec", generated);
        Assert.Contains("__NwuiJsonCodec", generated);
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
            public interface IRowsApi : IServerContract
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
    [InlineData("[Query(\"items..get\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI203")]
    [InlineData("[Query] Task<Item> GetAsync(CancellationToken ct); [Command(\"bad-api.get\")] Task SaveAsync(CancellationToken ct);", "NWUI203")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(CancellationToken ct); [Query(\"items.get.v1\")] Task<Item> OtherAsync(CancellationToken ct);", "NWUI203")]
    [InlineData("[Query(\"items.get.v1\", Path = \"api/items\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\", Path = \"/api/items/{id}\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\", Path = \"/api/items/{name}\")] Task<Item> GetAsync(string name, CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\", Path = \"/api/items?x=1\")] Task<Item> GetAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Query(\"items.get.v1\")] Item Get(CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(int id);", "NWUI202")]
    [InlineData("[Query] Task<Item> GetAsync(int[] ids, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query] Task<Item> GetAsync(Outer filter, CancellationToken ct);", "NWUI202")]
    [InlineData("[Command(Method = ServerMethod.Delete)] Task DeleteAsync(int[] ids, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query] Task GetAsync(CancellationToken ct);", "NWUI202")]
    [InlineData("Task SaveAsync([Url] string to, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(Path = \"/api/items\")] Task<Item> GetAsync(CancellationToken ct); [Query(Path = \"/api/items\")] Task<Item> OtherAsync(CancellationToken ct);", "NWUI204")]
    [InlineData("[Invalidates(\"Nope\")] Task SaveAsync(CancellationToken ct);", "NWUI209")]
    [InlineData("Task<Item> GetAsync(CancellationToken ct); [Invalidates(nameof(GetAsync))] Task SaveAsync(CancellationToken ct);", "NWUI209")]
    [InlineData("[Invalidates(typeof(Item))] Task SaveAsync(CancellationToken ct);", "NWUI209")]
    [InlineData("[Query(Retries = -2)] Task<Item> GetAsync(CancellationToken ct);", "NWUI210")]
    [InlineData("[Command(Retries = 1)] Task SaveAsync(CancellationToken ct);", "NWUI210")]
    [InlineData("[Command(Method = ServerMethod.Patch, Retries = 3)] Task SaveAsync(CancellationToken ct);", "NWUI210")]
    [InlineData("[Command] System.Collections.Generic.IAsyncEnumerable<Item> TailAsync(CancellationToken ct);", "NWUI211")]
    [InlineData("[Query(Transfer = true)] System.Collections.Generic.IAsyncEnumerable<Item> TailAsync(CancellationToken ct);", "NWUI211")]
    [InlineData("[Query] System.Collections.Generic.IAsyncEnumerable<Item> TailAsync(int id);", "NWUI202")]
    [InlineData("[Query(StaleTime = -1)] Task<Item> GetAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query(CacheTime = -5)] Task<Item> GetAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query(MaxAge = 60)] Task<Item> GetAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query(HttpCache = HttpCacheMode.Private, MaxAge = -1)] Task<Item> GetAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query(HttpCache = (HttpCacheMode)7)] Task<Item> GetAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query(CacheTime = 60)] System.Collections.Generic.IAsyncEnumerable<Item> TailAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query(HttpCache = HttpCacheMode.Public)] System.Collections.Generic.IAsyncEnumerable<Item> TailAsync(CancellationToken ct);", "NWUI212")]
    [InlineData("[Query] System.Collections.Generic.IAsyncEnumerable<Item> TailAsync(CancellationToken ct); [Invalidates(nameof(TailAsync))] Task SaveAsync(CancellationToken ct);", "NWUI209")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(ref int id, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync<T>(CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync([EmailAddress] string to, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync([StringLength(5)] int id, CancellationToken ct);", "NWUI202")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(CancellationToken ct); string Name { get; }", "NWUI201")]
    [InlineData("[Query(\"items.get.v1\")] Task<Item> GetAsync(CancellationToken ct); [Query(\"items.get.v2\")] Task<Item> GetAsync(int id, CancellationToken ct);", "NWUI201")]
    public void An_invalid_operation_is_reported_on_the_contract(string members, string id)
    {
        var (_, diagnostics) = Run($$"""
            public sealed record Outer(Item Inner);
            public interface IBadApi : IServerContract
            {
                {{members}}
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData("public interface IBase : IServerContract { } public interface IBadApi : IBase { }", "NWUI201")]
    [InlineData("public interface IBase { } public interface IBadApi : IBase, IServerContract { }", "NWUI201")]
    [InlineData("public static class Outer { public interface IBadApi : IServerContract { } }", "NWUI201")]
    [InlineData("public interface IBadApi<T> : IServerContract { }", "NWUI201")]
    public void An_invalid_contract_declaration_is_reported(string source, string id)
    {
        var (_, diagnostics) = Run(source);

        Assert.Equal(id, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void A_nullable_result_uses_the_metadata_of_its_type()
    {
        var (_, diagnostics) = Run("""
            public interface IOkApi : IServerContract
            {
                [Query("items.get.v1")] Task<Item?> GetAsync(CancellationToken ct);
                [Query("items.name.v1")] Task<string?> NameAsync(CancellationToken ct);
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("services.AddServerClient<ItemsApi>()")]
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

            public interface IClashApi : IServerContract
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
    public void Client_cache_times_are_emitted_only_for_queries_that_set_them()
    {
        var (generated, diagnostics) = Run("""
            public interface ICachedApi : IServerContract
            {
                [Query(StaleTime = 30, CacheTime = 300)] Task<Item> GetAsync(int id, CancellationToken ct);
                [Query] Task<Item> PlainAsync(CancellationToken ct);
            }
            """, data: true);

        Assert.Empty(diagnostics);
        Assert.Contains("QueryCache __GetAsyncCache = new() { StaleTime = new global::System.TimeSpan(300000000L), CacheTime = new global::System.TimeSpan(3000000000L) };", generated);
        Assert.Contains("Cache = __GetAsyncCache,", generated);
        Assert.DoesNotContain("__PlainAsyncCache", generated);
    }

    [Theory]
    [InlineData("o => o.RequireAuthorization()", true)]
    [InlineData("o => o.AllowAnonymous().RequireAuthorization(\"staff\")", true)]
    [InlineData("o => o.UseMessagePack()", true)]
    [InlineData("o => o.AllowAnonymous()", false)]
    [InlineData("o => o.AllowAnonymous().UseMessagePack()", false)]
    [InlineData("Options.Configure", false)]
    public void Public_HTTP_caching_on_a_contract_for_signed_in_callers_is_reported(string options, bool reported)
    {
        var (generated, diagnostics) = Run($$"""
            public interface ICachedApi : IServerContract
            {
                [Query(HttpCache = HttpCacheMode.Public, MaxAge = 60)] Task<Item> GetAsync(int id, CancellationToken ct);
            }

            public sealed class CachedApi : ICachedApi
            {
                public Task<Item> GetAsync(int id, CancellationToken ct) => Task.FromResult(new Item(id, ""));
            }

            public static class Options
            {
                public static void Configure(ServerServiceOptions o) => o.AllowAnonymous();
            }

            public static class Setup
            {
                public static void Server(IServiceCollection services) => services.AddServerService<ICachedApi, CachedApi>({{options}});
            }
            """);

        if (reported)
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("NWUI212", diagnostic.Id);
            Assert.Contains("ICachedApi.GetAsync", diagnostic.GetMessage());
        }
        else
        {
            Assert.Empty(diagnostics);
            Assert.Contains("global::NetWasm.UI.ServerFunctions.HttpCacheMode.Public, 60, ", generated);
        }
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
        Assert.Contains("__NwuiTransfer(api, ", generated);
        Assert.DoesNotContain("__GetAsyncTransfer", generated);
    }

    [Fact]
    public void ServerFunctionHost_registrations_are_intercepted_with_or_without_a_factory()
    {
        var (generated, diagnostics) = Run(ValidContract + """
            public static class Setup
            {
                public static ServerFunctionHost Host() => new ServerFunctionHost()
                    .Add<IItemsApi, ItemsApi>(o => o.Authorize(call => IsAdmin(call)).UseMessagePack());

                public static ServerFunctionHost Factory(string name) => new ServerFunctionHost()
                    .Add<IItemsApi, ItemsApi>(() => new ItemsApi(), o => o.AllowAnonymous());

                private static bool IsAdmin(ServerCallContext call) => call.User?.IsInRole("admin") == true;
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("ServerFunctionHost Add0(this global::NetWasm.UI.ServerFunctions.ServerFunctionHost host, global::System.Action", generated);
        Assert.Contains("global::System.Func<global::ItemsApi> factory", generated);
        Assert.Contains("new global::ItemsApi(), r, origin)", generated);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(generated, "file sealed class ServerGuard_"));
        Assert.Contains("__NwuiMessagePackCodec", generated);
        Assert.DoesNotContain("IServiceCollection", generated);
    }

    [Fact]
    public void A_contract_may_be_added_to_several_ServerFunctionHosts()
    {
        var (_, diagnostics) = Run(ValidContract + """
            public static class Setup
            {
                public static void Hosts()
                {
                    new ServerFunctionHost().Add<IItemsApi, ItemsApi>(o => o.AllowAnonymous());
                    new ServerFunctionHost().Add<IItemsApi, ItemsApi>(o => o.AllowAnonymous());
                }
            }
            """);

        Assert.Empty(diagnostics);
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
        refs.Add(MetadataReference.CreateFromFile(typeof(ServerFunctionHost).Assembly.Location));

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
        return (generated, [.. generatorDiagnostics.Where(static d => d.Id.StartsWith("NWUI", StringComparison.Ordinal) || d.Id is "CS8784" or "CS8785"), .. errors]);
    }

    private static readonly Lazy<ISourceGenerator> JsonGenerator = new(static () =>
    {
        var assembly = System.Reflection.Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generators", "System.Text.Json.SourceGeneration.dll"));
        var generator = (IIncrementalGenerator)Activator.CreateInstance(assembly.GetType("System.Text.Json.SourceGeneration.JsonSourceGenerator", throwOnError: true)!)!;
        return generator.AsSourceGenerator();
    });
}
