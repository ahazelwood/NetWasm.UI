using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NetWasm.UI.Tests;

/// <summary>
/// Contracts without a JsonContext: compiles both generated sides with the real writer and reader and sends values from
/// the app's side to the worker's and back.
/// </summary>
public class WorkerDataTests
{
    // The app's side calls the worker's export by reflection, in place of the Web Worker between them.
    private const string Bridge = """
        namespace System.Runtime.InteropServices.JavaScript
        {
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class JSExportAttribute : System.Attribute { public JSExportAttribute(string name) { } }
        }

        namespace NetWasm.UI.Workers
        {
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class WorkerChannel : IDisposable
            {
                public static WorkerChannel Dedicated(string? worker, bool terminateOnCancel) => new();
                public ValueTask<WorkerCall> BeginAsync(CancellationToken cancellationToken) => new(new WorkerCall());
                public async IAsyncEnumerable<T> Stream<T>(Func<WorkerCall, Task> start, Func<T> take, CancellationToken cancellationToken = default)
                {
                    WorkerCalls.Sent.Clear();
                    await start(new WorkerCall());
                    while (WorkerCalls.Sent.Count > 0) yield return take();
                }
                public void Dispose() { }
            }

            public sealed class WorkerCall
            {
                private readonly List<object?> args = new() { 1 };
                public void ArgBytes(byte[]? value) => args.Add(value);
                public void ArgBool(bool value) => args.Add(value);
                public void OnProgress<T>(IProgress<T>? progress, Func<T> take) => WorkerCalls.Reported = () => progress?.Report(take());
                public Task<byte[]?> InvokeBytes(string op) => (Task<byte[]?>)Invoke(op);
                public Task InvokeVoid(string op) => Invoke(op);
                public Task<T> Complete<T>(Task<T> task, CancellationToken cancellationToken) => task;
                public Task Complete(Task task, CancellationToken cancellationToken) => task;
                public static byte[]? TakeBytes() => WorkerCalls.Sent.Dequeue();
                private Task Invoke(string op) => (Task)typeof(WorkerCall).Assembly.GetTypes().Where(t => t.Name.StartsWith("WorkerExports_", StringComparison.Ordinal))
                    .Select(t => t.GetMethod(op)).Single(m => m is not null)!.Invoke(null, args.ToArray())!;
            }

            public static class WorkerCalls
            {
                public static readonly Queue<byte[]?> Sent = new();
                public static Action? Reported;
                public static CancellationToken Begin(int callId) => default;
                public static void End(int callId) { }
                public static void Cancel(int callId) { }
                public static void Credit(int callId, int count) { }
                public static IProgress<T>? Progress<T>(int callId, bool enabled, Action<int, int, T> notify) => enabled ? new Reporter<T>(notify) : null;
                public static async Task Stream<T>(int callId, IAsyncEnumerable<T> items, Action<int, int, T> notify)
                {
                    await foreach (var item in items) notify(callId, 1, item);
                }
                public static void NotifyBytes(int callId, int channel, byte[]? value)
                {
                    Sent.Enqueue(value);
                    if (channel == 0) Reported!();
                }

                private sealed class Reporter<T>(Action<int, int, T> notify) : IProgress<T>
                {
                    public void Report(T value) => notify(1, 0, value);
                }
            }
        }
        """;

    private const string App = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using NetWasm.UI.Workers;

        namespace App;

        public enum Level : byte { Low, High = 200 }

        public class Entity { public long Id { get; set; } }

        public sealed class All : Entity
        {
            public bool Flag { get; set; }
            public sbyte I8 { get; set; }
            public byte U8 { get; set; }
            public short I16 { get; set; }
            public ushort U16 { get; set; }
            public int I32 { get; set; }
            public uint U32 { get; set; }
            public ulong U64 { get; set; }
            public char Letter { get; set; }
            public float F32 { get; set; }
            public double F64 { get; set; }
            public string? Text { get; set; }
            public Level Level { get; set; }
            public Level? Maybe { get; set; }
            public int? None { get; set; }
            public byte[]? Raw { get; set; }
            public int[]? Numbers { get; set; }
            public int[][]? Rows { get; set; }
            public List<int[]>[][]? Deep { get; set; }
            public List<string?>? Names { get; set; }
            public IReadOnlyList<Point>? Points { get; set; }
            public Person? Owner { get; set; }
            public string @class { get; init; } = "";
            public int Computed => I32 * 2;
            [System.Text.Json.Serialization.JsonIgnore] public string Secret { get; set; } = "default";
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Shown { get; set; }
        }

        public readonly struct Point
        {
            public Point(double x, double y) { X = x; Y = y; }
            public double X { get; }
            public double Y { get; }
        }

        public sealed record Person(string Name, int Age) { public string? Nick { get; set; } }

        [WorkerContract(Worker = "W")]
        public interface IEcho
        {
            Task<All?> Echo(All? value);
            Task<long> Long(long value);
            Task<string[]> Words(string[] words, IProgress<Person>? progress = null);
            IAsyncEnumerable<Person> People(Person first);
        }

        [WorkerService]
        public sealed class Echoes : IEcho
        {
            public Task<All?> Echo(All? value) => Task.FromResult(value);
            public Task<long> Long(long value) => Task.FromResult(value);
            public Task<string[]> Words(string[] words, IProgress<Person>? progress = null)
            {
                progress?.Report(new Person("half", 50));
                return Task.FromResult(words.Reverse().ToArray());
            }
            public async IAsyncEnumerable<Person> People(Person first)
            {
                yield return first;
                await Task.Yield();
                yield return first with { Age = first.Age + 1 };
            }
        }

        public static class Setup
        {
            public static object Services() => new NetWasm.UI.Services().AddWorker<IEcho>();

            private sealed class Reports : IProgress<Person>
            {
                public readonly List<Person> All = new();
                public void Report(Person value) => All.Add(value);
            }

            public static async Task<string> Calls(IEcho echo)
            {
                var reports = new Reports();
                var words = await echo.Words(new[] { "a", "b" }, reports);
                var people = new List<Person>();
                await foreach (var p in echo.People(new Person("Ada", 36) { Nick = "A" })) people.Add(p);
                return string.Join(",", words) + "|" + string.Join(",", reports.All) + "|" + string.Join(",", people);
            }

            public static async Task<List<long>> Longs(IEcho echo, long[] values)
            {
                var result = new List<long>();
                foreach (var v in values) result.Add(await echo.Long(v));
                return result;
            }

            public static async Task<object?[]> Send(IEcho echo) => new object?[]
            {
                await echo.Echo(null),
                await echo.Echo(new All()),
                await echo.Echo(Full()),
            };

            public static All Full() => new()
            {
                Id = -1, Flag = true, I8 = sbyte.MinValue, U8 = byte.MaxValue, I16 = short.MinValue, U16 = ushort.MaxValue, I32 = int.MinValue,
                U32 = uint.MaxValue, U64 = ulong.MaxValue, Letter = 'å', F32 = float.Epsilon, F64 = double.NaN, Text = "é\0\ud83d", Level = Level.High,
                Maybe = Level.Low, Raw = new byte[] { 0, 255 }, Numbers = Enumerable.Range(-100, 200).ToArray(), Rows = new[] { new[] { 1 }, null!, Array.Empty<int>() },
                Deep = new[] { new[] { new List<int[]> { new[] { 7 } } } }, Names = new() { "", null }, Points = new[] { new Point(1.5, -2) },
                Owner = new Person("Ada", 36) { Nick = "A" }, @class = "keyword", Secret = "kept here", Shown = "seen",
            };
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(Compile);

    [Fact]
    public async Task Every_supported_type_comes_back_as_it_was_sent()
    {
        var results = await (Task<object?[]>)Setup("Send", Proxy())!;

        Assert.Null(results[0]);
        Assert.Equal(Describe(Activator.CreateInstance(results[1]!.GetType())), Describe(results[1]));
        var expected = Setup("Full")!;
        expected.GetType().GetProperty("Secret")!.SetValue(expected, "default"); // [JsonIgnore]: stays on its side
        Assert.Equal(Describe(expected), Describe(results[2]));
        Assert.Contains("é\0\ud83d", Describe(results[2]), StringComparison.Ordinal);
        Assert.Contains("keyword", Describe(results[2]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Integers_of_every_length_come_back()
    {
        var values = Enumerable.Range(0, 63).SelectMany(static b => new[] { (1L << b) - 1, 1L << b, -(1L << b), -(1L << b) - 1 }).Append(long.MinValue).Append(long.MaxValue).ToArray();

        Assert.Equal(values, await (Task<List<long>>)Setup("Longs", Proxy(), values)!);
    }

    [Fact]
    public async Task Results_progress_and_stream_items_use_the_generated_code()
    {
        var text = await (Task<string>)Setup("Calls", Proxy())!;

        Assert.Equal("b,a|Person { Name = half, Age = 50, Nick =  }|Person { Name = Ada, Age = 36, Nick = A },Person { Name = Ada, Age = 37, Nick = A }", text);
    }

    [Fact]
    public void Data_of_another_version_of_the_contract_is_refused()
    {
        var reader = Compiled.Value.GetType("NetWasm.UI.Workers.WorkerReader")!;
        var writer = Compiled.Value.GetType("NetWasm.UI.Workers.WorkerWriter")!;
        var data = writer.GetMethod("ToArray")!.Invoke(Activator.CreateInstance(writer, 1), null);

        Assert.NotNull(Activator.CreateInstance(reader, data, 1));
        foreach (var bad in new[] { new[] { data, 2 }, new object?[] { null, 1 }, new object?[] { new byte[3], 1 } })
        {
            var e = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(reader, bad));
            Assert.Contains("different versions", e.InnerException!.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("public class Bad { public Bad? Next { get; set; } }", "contains itself")]
    [InlineData("public class Bad { public System.DateTime When { get; set; } }", "'System.DateTime' does not cross")]
    [InlineData("public class Bad { public System.Collections.Generic.Dictionary<string, int>? Map { get; set; } }", "does not cross")]
    [InlineData("public class Bad { public int[,]? Grid { get; set; } }", "does not cross")]
    [InlineData("public abstract class Bad { }", "'Bad' does not cross")]
    [InlineData("public class Bad { public Bad(int other) { } }", "needs a public constructor")]
    [InlineData("public class Bad { public required int X { get; init; } public required int Y { get; internal set; } }", "NWUI")]
    public void A_type_that_cannot_be_sent_names_the_reason_and_the_JsonContext(string type, string reason)
    {
        var (_, _, diagnostics) = WorkerGeneratorTests.Generate(
            "[NetWasm.UI.Workers.WorkerContract(Worker = \"W\")] public interface IBad { System.Threading.Tasks.Task<Bad> Get(); }\n" + type +
            "\npublic static class Setup { public static object Create() => NetWasm.UI.Workers.WorkerServices.AddWorker<IBad>(new NetWasm.UI.Services()); }",
            WorkerGeneratorTests.Stubs);

        var d = Assert.Single(diagnostics);
        Assert.Equal("NWUI101", d.Id);
        Assert.Contains(reason, d.Id + d.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("JsonContext", d.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_contract_with_a_JsonContext_still_uses_it()
    {
        var (_, generated, diagnostics) = WorkerGeneratorTests.Generate(
            "[NetWasm.UI.Workers.WorkerContract(Worker = \"W\", JsonContext = typeof(Ctx))] public interface IJson { System.Threading.Tasks.Task<Dto> Get(Dto d); }\n" +
            "public class Dto { public int X { get; set; } }\npublic class Ctx { }\n" +
            "public static class Setup { public static object Create() => NetWasm.UI.Workers.WorkerServices.AddWorker<IJson>(new NetWasm.UI.Services()); }",
            WorkerGeneratorTests.Stubs);

        Assert.Empty(diagnostics);
        var source = string.Join("\n", generated);
        Assert.Contains("WorkerJson.Serialize<global::Dto>(d, global::NetWasm.UI.Workers.WorkerJson.Info<global::Dto>(global::Ctx.Default))", source, StringComparison.Ordinal);
        Assert.DoesNotContain("WorkerWriter", source, StringComparison.Ordinal);
    }

    private static object? Setup(string method, params object[] args) => Compiled.Value.GetType("App.Setup")!.GetMethod(method)!.Invoke(null, args);

    private static object Proxy()
    {
        var type = Compiled.Value.GetTypes().Single(static t => t.Name.EndsWith("WorkerProxy_App_IEcho", StringComparison.Ordinal));
        return Activator.CreateInstance(type, Compiled.Value.GetType("NetWasm.UI.Workers.WorkerChannel")!.GetMethod("Dedicated")!.Invoke(null, new object?[] { "W", false }))!;
    }

    // All public properties, all the way down, as text.
    private static string Describe(object? value) => value switch
    {
        null => "null",
        string s => "\"" + s + "\"",
        IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Describe)) + "]",
        _ when value.GetType().Assembly == Compiled.Value && !value.GetType().IsEnum =>
            "{" + string.Join(",", value.GetType().GetProperties().Select(p => p.Name + "=" + Describe(p.GetValue(value)))) + "}",
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    private static Assembly Compile()
    {
        using var file = new StreamReader(typeof(WorkerDataTests).Assembly.GetManifestResourceStream("WorkerData.cs")!);
        var (output, _, diagnostics) = WorkerGeneratorTests.Generate(App, WorkerGeneratorTests.Stubs + Bridge);
        Assert.Empty(diagnostics);
        output = output.AddSyntaxTrees(CSharpSyntaxTree.ParseText(file.ReadToEnd(), (CSharpParseOptions)output.SyntaxTrees.First().Options));
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        return new AssemblyLoadContext("WorkerDataTests", isCollectible: true).LoadFromStream(pe);
    }
}
