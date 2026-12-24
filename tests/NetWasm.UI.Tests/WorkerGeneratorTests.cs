using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Workers.Generator;

namespace NetWasm.UI.Tests;

public class WorkerGeneratorTests
{
    private static readonly CSharpParseOptions Parse = CSharpParseOptions.Default
        .WithFeatures(new[] { new KeyValuePair<string, string>("InterceptorsNamespaces", "NetWasm.UI.Generated") });

    // The runtime targets net10.0-netwasm, so the tests declare the shapes the generator looks for.
    internal const string Stubs = """
        namespace NetWasm.UI.Workers
        {
            [System.AttributeUsage(System.AttributeTargets.Interface)]
            public sealed class WorkerContractAttribute : System.Attribute
            {
                public string? Worker { get; set; }
                public System.Type? JsonContext { get; set; }
            }

            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class WorkerServiceAttribute : System.Attribute { }

            public static class WorkerServices
            {
                public static NetWasm.UI.Services AddWorker<T>(this NetWasm.UI.Services services, string? worker = null, bool terminateOnCancel = false) where T : class => services;
                public static NetWasm.UI.Services AddWorkerPool<T>(this NetWasm.UI.Services services, int size = 0, string? worker = null, bool terminateOnCancel = false) where T : class => services;
                public static NetWasm.UI.NetWasmAppServices AddWorker<T>(this NetWasm.UI.NetWasmAppServices services, string? worker = null, bool terminateOnCancel = false) where T : class => services;
                public static NetWasm.UI.NetWasmAppServices AddWorkerPool<T>(this NetWasm.UI.NetWasmAppServices services, int size = 0, string? worker = null, bool terminateOnCancel = false) where T : class => services;
            }
        }
        """;

    internal const string Contract = """
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using NetWasm.UI.Workers;

        namespace App;

        [WorkerContract(Worker = "App.Worker")]
        public interface ICalc
        {
            Task<int> AddAsync(int a, int b, CancellationToken ct = default);
            Task<string> EchoAsync(string text, System.IProgress<int>? progress = null);
            IAsyncEnumerable<int> CountAsync(int from, CancellationToken ct = default);
            Task ResetAsync();
        }
        """;

    [Fact]
    public void AddWorker_is_intercepted_with_a_proxy_for_the_contract()
    {
        var (generated, diagnostics) = Run(Contract + """

            public static class Setup
            {
                public static NetWasm.UI.Services Create() => new NetWasm.UI.Services().AddWorker<ICalc>();
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("[global::System.Runtime.CompilerServices.InterceptsLocationAttribute(1, ", generated);
        Assert.Contains("class WorkerProxy_App_ICalc : global::App.ICalc, global::System.IDisposable", generated);
        Assert.Contains("\"App.Worker\"", generated);
        Assert.Contains("CountAsync", generated);
    }

    [Fact]
    public void Builder_AddWorker_and_AddWorkerPool_register_app_singletons_with_the_same_proxy()
    {
        var (generated, diagnostics) = Run(Contract + """

            public static class Setup
            {
                public static void App(NetWasm.UI.NetWasmAppBuilder builder) =>
                    builder.Services.AddWorker<ICalc>().AddWorkerPool<ICalc>(size: 4, terminateOnCancel: true);

                public static NetWasm.UI.Services Old() => new NetWasm.UI.Services().AddWorker<ICalc>().AddWorkerPool<ICalc>(size: 4);
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("(this global::NetWasm.UI.NetWasmAppServices services, string? worker = null, bool terminateOnCancel = false) =>\n" +
            "            services.AddSingleton<global::App.ICalc>(() => new WorkerProxy_App_ICalc(global::NetWasm.UI.Workers.WorkerChannel.Dedicated(worker ?? \"App.Worker\", terminateOnCancel)));", generated);
        Assert.Contains("(this global::NetWasm.UI.NetWasmAppServices services, int size = 0, string? worker = null, bool terminateOnCancel = false) =>\n" +
            "            services.AddSingleton<global::App.ICalc>(() => new WorkerProxy_App_ICalc(global::NetWasm.UI.Workers.WorkerChannel.Pool(worker ?? \"App.Worker\", size, terminateOnCancel)));", generated);

        // The old registrations are unchanged, and all four share one proxy class.
        Assert.Contains("(this global::NetWasm.UI.Services services, string? worker = null, bool terminateOnCancel = false) =>\n" +
            "            services.AddLazy<global::App.ICalc>(() => new WorkerProxy_App_ICalc(global::NetWasm.UI.Workers.WorkerChannel.Dedicated(worker ?? \"App.Worker\", terminateOnCancel)));", generated);
        Assert.Contains("(this global::NetWasm.UI.Services services, int size = 0, string? worker = null, bool terminateOnCancel = false) =>\n" +
            "            services.AddLazy<global::App.ICalc>(() => new WorkerProxy_App_ICalc(global::NetWasm.UI.Workers.WorkerChannel.Pool(worker ?? \"App.Worker\", size, terminateOnCancel)));", generated);
        Assert.Equal(4, Count(generated, "InterceptsLocationAttribute(1, "));
        Assert.Equal(1, Count(generated, "class WorkerProxy_App_ICalc "));
    }

    [Fact]
    public void An_unrelated_edit_reuses_the_builder_and_services_registrations()
    {
        var compilation = Compile(Contract + """

            public static class Setup
            {
                public static void App(NetWasm.UI.NetWasmAppBuilder builder) => builder.Services.AddWorker<ICalc>();

                public static NetWasm.UI.Services Old() => new NetWasm.UI.Services().AddWorker<ICalc>();
            }
            """, Stubs);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { new WorkerGenerator().AsSourceGenerator() },
            parseOptions: Parse,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        var first = driver.GetRunResult().Results.Single().GeneratedSources.Select(s => s.SourceText.ToString()).ToArray();
        Assert.Contains(first, s => s.Contains("services.AddSingleton<global::App.ICalc>(", StringComparison.Ordinal));

        // A new file changes the compilation, so both calls are analyzed again. Their registrations compare equal,
        // the builder's included, so nothing is generated again.
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Other { public static class Unrelated { } }", Parse, path: "C:\\p\\Other.cs")));
        var next = driver.GetRunResult().Results.Single();

        Assert.Equal(first, next.GeneratedSources.Select(s => s.SourceText.ToString()).ToArray());
        var outputs = next.TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs).ToList();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, o => Assert.Contains(o.Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged }));
    }

    [Fact]
    public void A_registration_equals_only_one_with_the_same_receiver_kind_contract_and_call()
    {
        // The pipeline compares registrations to skip work, so a builder call must never equal a Services call.
        // Registration is private to the generator; reflection keeps this test compiling against older generators.
        var type = typeof(WorkerGenerator).GetNestedType("Registration", BindingFlags.NonPublic)!;
        var ctor = Assert.Single(type.GetConstructors(), c => c.GetParameters().Length == 10);
        var equals = type.GetMethod("Equals", new[] { type })!;
        object Make(string attribute = "A", bool pool = false, bool app = true, string contract = "C", string? worker = "W", string proxySource = "S", string? error = null, Location? location = null) =>
            ctor.Invoke(new object?[] { attribute, pool, app, contract, worker, "P", proxySource, null, error, location });

        var one = Make();
        Assert.True((bool)equals.Invoke(one, new[] { Make() })!);
        foreach (var other in new object?[] { null, Make(attribute: "B"), Make(pool: true), Make(app: false), Make(contract: "D"), Make(worker: null), Make(proxySource: "T"), Make(error: "E"), Make(location: Location.None) })
        {
            Assert.False((bool)equals.Invoke(one, new[] { other })!);
        }
    }

    [Fact]
    public void Repeated_builder_calls_share_one_interceptor_and_a_static_call_is_intercepted_too()
    {
        var (generated, diagnostics) = Run(Contract + """

            public static class Setup
            {
                public static void A(NetWasm.UI.NetWasmAppServices services) => services.AddWorker<ICalc>();
                public static void B(NetWasm.UI.NetWasmAppServices services) => services.AddWorker<ICalc>(worker: "Other");
                public static void C(NetWasm.UI.NetWasmAppServices services) => WorkerServices.AddWorker<ICalc>(services);
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Equal(3, Count(generated, "InterceptsLocationAttribute(1, "));
        Assert.Equal(1, Count(generated, "this global::NetWasm.UI.NetWasmAppServices services"));
        Assert.DoesNotContain("this global::NetWasm.UI.Services services", generated);
    }

    [Fact]
    public void A_worker_service_gets_a_JSExport_per_contract_method()
    {
        var (generated, diagnostics) = Run(Contract + """

            [WorkerService]
            public sealed class Calc : ICalc
            {
                public Task<int> AddAsync(int a, int b, CancellationToken ct = default) => Task.FromResult(a + b);
                public Task<string> EchoAsync(string text, System.IProgress<int>? progress = null) => Task.FromResult(text);
                public async IAsyncEnumerable<int> CountAsync(int from, CancellationToken ct = default) { yield return from; await Task.Yield(); }
                public Task ResetAsync() => Task.CompletedTask;
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("[global::System.Runtime.InteropServices.JavaScript.JSExport(\"App_ICalc_AddAsync\")]", generated);
        Assert.Contains("[global::System.Runtime.InteropServices.JavaScript.JSExport(\"App_ICalc_ResetAsync\")]", generated);
        Assert.Contains("__nwui_cancel", generated);
    }

    [Theory]
    [InlineData("Task<int> A(int x); Task<int> A(string x);", "overload", "new NetWasm.UI.Services()")]
    [InlineData("int Sync();", "must return Task", "new NetWasm.UI.Services()")]
    [InlineData("Task Out(out int x);", "ref", "new NetWasm.UI.Services()")]
    [InlineData("Task<System.DateTimeOffset> When();", "JsonContext", "new NetWasm.UI.Services()")]
    [InlineData("Task<int> A(int x); Task<int> A(string x);", "overload", "new NetWasm.UI.NetWasmAppBuilder(\"http://localhost/\").Services")]
    [InlineData("int Sync();", "must return Task", "new NetWasm.UI.NetWasmAppBuilder(\"http://localhost/\").Services")]
    public void Invalid_contracts_report_NWUI101(string members, string message, string services)
    {
        var (_, diagnostics) = Run($$"""
            using System.Threading.Tasks;
            using NetWasm.UI.Workers;

            [WorkerContract(Worker = "W")]
            public interface IBad { {{members}} }

            public static class Setup
            {
                public static object Create() => {{services}}.AddWorker<IBad>();
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal("NWUI101", d.Id);
        Assert.Contains(message, d.GetMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_contract_without_a_worker_name_reports_NWUI102_unless_one_is_passed()
    {
        const string Source = """
            using System.Threading.Tasks;
            using NetWasm.UI.Workers;

            [WorkerContract]
            public interface INoName { Task Run(); }

            public static class Setup
            {
                public static NetWasm.UI.Services A() => new NetWasm.UI.Services().AddWorker<INoName>();
                public static NetWasm.UI.Services B() => new NetWasm.UI.Services().AddWorkerPool<INoName>(worker: "W");
                public static NetWasm.UI.NetWasmAppServices C(NetWasm.UI.NetWasmAppServices s) => s.AddWorkerPool<INoName>();
                public static NetWasm.UI.NetWasmAppServices D(NetWasm.UI.NetWasmAppServices s) => s.AddWorker<INoName>("W", true);
            }
            """;

        var lines = Run(Source).Diagnostics.Select(static d => (d.Id, d.Location.GetLineSpan().StartLinePosition.Line));
        Assert.Equal(new[] { ("NWUI102", 8), ("NWUI102", 10) }, lines.OrderBy(static x => x.Line));
    }

    [Fact]
    public void A_worker_service_without_a_contract_reports_NWUI103()
    {
        var (_, diagnostics) = Run("""
            [NetWasm.UI.Workers.WorkerService]
            public sealed class Lonely { }
            """);

        Assert.Equal("NWUI103", Assert.Single(diagnostics).Id);
    }

    private static int Count(string text, string value)
    {
        var n = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            n++;
        }

        return n;
    }

    private static (string Generated, IReadOnlyList<Diagnostic> Diagnostics) Run(string source)
    {
        var (_, generated, diagnostics) = Generate(source, Stubs);
        return (string.Join("\n", generated.Select(t => t.ToString())), diagnostics);
    }

    /// <summary>Runs the generator on <paramref name="source"/> and <paramref name="stubs"/>; returns the compilation with the generated trees.</summary>
    internal static (Compilation Output, IReadOnlyList<SyntaxTree> Generated, IReadOnlyList<Diagnostic> Diagnostics) Generate(string source, string stubs)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { new WorkerGenerator().AsSourceGenerator() }, parseOptions: Parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(Compile(source, stubs), out var output, out _);
        var run = driver.GetRunResult();
        return (output, run.GeneratedTrees, run.Diagnostics);
    }

    private static CSharpCompilation Compile(string source, string stubs)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        return CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(source, Parse, path: "C:\\p\\Setup.cs"), CSharpSyntaxTree.ParseText(stubs, Parse, path: "C:\\p\\Stubs.cs") },
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }
}
