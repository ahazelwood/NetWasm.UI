using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using NetWasm.UI.Workers;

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
            public decimal Price { get; set; }
            public decimal? NoPrice { get; set; }
            public DateTime Date { get; set; }
            public DateTimeOffset Moment { get; set; }
            public TimeSpan Length { get; set; }
            public DateOnly Day { get; set; }
            public TimeOnly? Time { get; set; }
            public Guid Key { get; set; }
            public Dictionary<string, Person?>? People { get; set; }
            public IDictionary<Guid, decimal>? Prices { get; set; }
            public IReadOnlyDictionary<Level, List<DateTime>>[]? Days { get; set; }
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
                Owner = new Person("Ada", 36) { Nick = "A" }, Price = -1.10m, Date = new DateTime(638000000000000001, DateTimeKind.Local),
                Moment = new DateTimeOffset(2024, 2, 29, 1, 2, 3, TimeSpan.FromMinutes(-570)), Length = TimeSpan.MinValue, Day = new DateOnly(2024, 2, 29), Time = new TimeOnly(23, 59, 59, 999), Key = new Guid("00112233-4455-6677-8899-aabbccddeeff"),
                People = new() { ["b"] = new Person("Bo", 1), ["a"] = null, [""] = null }, Prices = new Dictionary<Guid, decimal> { [Guid.Empty] = decimal.MaxValue },
                Days = new[] { new Dictionary<Level, List<DateTime>> { [Level.High] = new() { DateTime.MaxValue } }, null! }, @class = "keyword", Secret = "kept here", Shown = "seen",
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
    public void Data_of_another_contract_is_refused()
    {
        var data = new WorkerWriter(1).ToArray();

        new WorkerReader(data, 1).End();
        Assert.Contains("different builds", Assert.Throws<WorkerException>(() => new WorkerReader(data, 2)).Message, StringComparison.Ordinal);
        Assert.Throws<WorkerException>(() => new WorkerReader(null, 1));
        Assert.Throws<WorkerException>(() => new WorkerReader(data[..3], 1));
    }

    [Fact]
    public void Data_cut_off_anywhere_or_with_bytes_left_over_is_refused()
    {
        var (send, receive) = Codec();
        var data = send(Setup("Full"));

        Assert.Equal(data, send(receive(data)));
        for (var length = 0; length < data.Length; length++)
        {
            Assert.Throws<WorkerException>(() => receive(data[..length]));
        }

        Assert.Throws<WorkerException>(() => receive([.. data, 0]));
    }

    [Fact]
    public void Damaged_data_gives_a_value_or_a_WorkerException_and_allocates_little()
    {
        var (send, receive) = Codec();
        var data = send(Setup("Full"));
        var refused = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var at = 0; at < data.Length; at++)
        {
            foreach (var value in new byte[] { 0, 1, 2, 127, 128, 254, 255 })
            {
                var bad = (byte[])data.Clone();
                bad[at] = value;
                try
                {
                    receive(bad);
                }
                catch (WorkerException)
                {
                    refused++;
                }
            }
        }

        Assert.True(refused > 100, $"{refused} refused");

        // An exception takes some KB itself; one count of 2 GB that was believed would be far over this.
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < data.Length * 7 * 100_000L);
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(int.MaxValue)]
    [InlineData((1L << 32) + 1)]
    [InlineData(5)]
    [InlineData(-2)]
    [InlineData(long.MinValue)]
    public void A_count_the_data_cannot_hold_is_refused(long count)
    {
        var writer = new WorkerWriter(1);
        writer.Int(count);
        writer.Single(0); // four bytes
        var data = writer.ToArray();

        Assert.Throws<WorkerException>(() => new WorkerReader(data, 1).Count());
        Assert.Throws<WorkerException>(() => new WorkerReader(data, 1).String());
        Assert.Throws<WorkerException>(() => new WorkerReader(data, 1).Bytes());
    }

    public static TheoryData<decimal> Decimals => [0m, -0.0m, 1.10m, 0.0000000000000000000000000001m, decimal.MaxValue, decimal.MinValue];

    [Theory]
    [MemberData(nameof(Decimals))]
    public void A_decimal_keeps_its_scale_and_sign(decimal value) =>
        Assert.Equal(decimal.GetBits(value), decimal.GetBits(Read(w => w.Decimal(value), static r => r.Decimal())));

    [Fact]
    public void Dates_keep_their_ticks_kind_and_offset()
    {
        foreach (var kind in new[] { DateTimeKind.Unspecified, DateTimeKind.Utc, DateTimeKind.Local })
        {
            foreach (var ticks in new[] { 0, 1, DateTime.MaxValue.Ticks })
            {
                var date = Read(w => w.DateTime(new DateTime(ticks, kind)), static r => r.DateTime());
                Assert.Equal((ticks, kind), (date.Ticks, date.Kind));
            }
        }

        var clock = new DateTime(2024, 1, 1);
        foreach (var moment in new[] { DateTimeOffset.MinValue, DateTimeOffset.MaxValue, new DateTimeOffset(clock, TimeSpan.FromHours(14)), new DateTimeOffset(clock, TimeSpan.FromHours(-14)) })
        {
            var read = Read(w => w.DateTimeOffset(moment), static r => r.DateTimeOffset());
            Assert.True(moment.EqualsExact(read), read.ToString("O"));
        }

        foreach (var day in new[] { DateOnly.MinValue, new DateOnly(2024, 2, 29), DateOnly.MaxValue })
        {
            Assert.Equal(day, Read(w => w.DateOnly(day), static r => r.DateOnly()));
        }

        foreach (var time in new[] { TimeOnly.MinValue, new TimeOnly(12, 30), TimeOnly.MaxValue })
        {
            Assert.Equal(time, Read(w => w.TimeOnly(time), static r => r.TimeOnly()));
        }
    }

    [Theory]
    [InlineData(0, 0, 0, 29 << 16)] // a scale over 28
    [InlineData(0, 0, 0, 1)] // bits that are always 0
    [InlineData(0, 0, 0, 1 << 24)]
    public void A_damaged_decimal_is_refused(int low, int middle, int high, int flags) => Refused(
        w =>
        {
            foreach (var part in new[] { low, middle, high, flags })
            {
                w.Single(BitConverter.Int32BitsToSingle(part));
            }
        },
        static r => r.Decimal());

    [Fact]
    public void A_damaged_date_is_refused()
    {
        var last = DateTime.MaxValue.Ticks;
        foreach (var ticks in new[] { -1, last + 1, long.MinValue, long.MaxValue })
        {
            Refused(w => { w.Int(ticks); w.Int(0); }, static r => r.DateTime());
            Refused(w => { w.Int(ticks); w.Int(0); }, static r => r.DateTimeOffset());
        }

        foreach (var day in new[] { -1, DateOnly.MaxValue.DayNumber + 1, (1L << 32) + 1, long.MinValue, long.MaxValue })
        {
            Refused(w => w.Int(day), static r => r.DateOnly());
        }

        foreach (var ticks in new[] { -1, TimeSpan.TicksPerDay, long.MinValue, long.MaxValue })
        {
            Refused(w => w.Int(ticks), static r => r.TimeOnly());
        }

        // Kinds are 0 to 2; Int writes 3 as the byte 6.
        Refused(static w => { w.Int(0); w.Int(3); }, static r => r.DateTime());

        // Over 14 hours, or a moment outside the calendar.
        foreach (var (ticks, minutes) in new[] { (last / 2, 841L), (last / 2, -841L), (last / 2, long.MinValue), (0L, 1L), (last, -1L) })
        {
            Refused(w => { w.Int(ticks); w.Int(minutes); }, static r => r.DateTimeOffset());
        }
    }

    [Fact]
    public void A_key_that_is_missing_or_there_twice_is_refused()
    {
        var reader = new WorkerReader(new WorkerWriter(1).ToArray(), 1);
        var entries = new Dictionary<string, int>();

        reader.Add(entries, "a", 1);
        Assert.Throws<WorkerException>(() => reader.Add(entries, "a", 2));
        Assert.Throws<WorkerException>(() => reader.Add(entries, null!, 2));
        Assert.Equal(1, Assert.Single(entries).Value);
    }

    [Fact]
    public void A_string_needs_two_bytes_a_character_and_an_integer_ends()
    {
        var writer = new WorkerWriter(1);
        writer.Int(3);
        writer.Single(0);
        Assert.Throws<WorkerException>(() => new WorkerReader(writer.ToArray(), 1).String());

        var endless = new WorkerWriter(1).ToArray().Concat(Enumerable.Repeat((byte)255, 20)).ToArray();
        Assert.Throws<WorkerException>(() => new WorkerReader(endless, 1).Int());
    }

    [Fact]
    public void Large_values_come_back()
    {
        var bytes = new byte[1_000_000];
        new Random(1).NextBytes(bytes);
        var text = new string('x', 300_000);
        var writer = new WorkerWriter(7);
        writer.Bytes(bytes);
        writer.String(text);
        writer.Bytes(null);
        var reader = new WorkerReader(writer.ToArray(), 7);

        Assert.Equal(bytes, reader.Bytes());
        Assert.Equal(text, reader.String());
        Assert.Null(reader.Bytes());
        reader.End();
    }

    [Theory]
    [InlineData("public class Dto { public int A { get; set; } }", "public class Dto { public int B { get; set; } }")]
    [InlineData("public class Dto { public int A { get; set; } }", "public class Dto { public long A { get; set; } }")]
    [InlineData("public class Dto { public E A { get; set; } } public enum E { X, Y }", "public class Dto { public E A { get; set; } } public enum E { Y, X }")]
    [InlineData("public class Dto { public int A { get; set; } }", "public struct Dto { public int A { get; set; } }")]
    public void A_changed_type_has_another_shape(string type, string changed) => Assert.NotEqual(Shape(type), Shape(changed));

    [Fact]
    public void The_order_of_the_properties_does_not_matter() => Assert.Equal(
        Shape("public partial class Dto { public int A { get; set; } } public partial class Dto { public int B { get; set; } }"),
        Shape("public partial class Dto { public int B { get; set; } } public partial class Dto { public int A { get; set; } }"));

    [Theory]
    [InlineData("public class Dto { public required int X { get; init; } public required string Y { get; set; } }")]
    [InlineData("public class Dto { public Dto(int x) { X = x; } public required int X { get; init; } }")]
    [InlineData("public class Dto { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dto(int x) { X = x; } public required int X { get; init; } }")]
    [InlineData("public class Dto { public Dto(int x, int X) { this.x = x; this.X = X; } public int x { get; } public int X { get; } }")]
    [InlineData("public class Base { public object? X { get; set; } } public class Dto : Base { public new int X { get; set; } }")]
    [InlineData("public class Dto { [System.Obsolete(\"old\")] public int X { get; set; } public int this[int i] => i; public static int S { get; set; } public int W { set { } } }")]
    [InlineData("public class Dto { public Dto() { } public Dto(int x) { X = x; } public int X { get; set; } }")]
    [InlineData("public record struct Dto(int X, Inner? In); public readonly record struct Inner(ulong[][] Rows);")]
    [InlineData("public struct Dto { public int X { get; set; } }")]
    [InlineData("public class Dto { public System.Collections.Generic.Dictionary<string, System.DateTime?>? Map { get; set; } public System.Guid? Id { get; set; } public System.TimeSpan? T { get; set; } public decimal[]? D { get; set; } }")]
    [InlineData("public class Dto { public System.Collections.Generic.IList<Item<int>>? Items { get; set; } } public class Item<T> { public T? Value { get; set; } }")]
    [InlineData("public class Base<T> { public T? Value { get; set; } } public class Dto : Base<int> { public int X { get; set; } }")]
    [InlineData("public readonly record struct Dto(int X) : System.IComparable<Dto> { public int CompareTo(Dto other) => X - other.X; }")]
    [InlineData("public class Base { public virtual required int X { get; set; } } public class Dto : Base { public override required int X { get; set; } }")]
    [InlineData("public class Dto { [System.Obsolete(\"old\", true)] public int X { get; set; } }")]
    [InlineData("public class Base { [System.Obsolete(\"old\", true)] public virtual int X { get; set; } } public class Dto : Base { [System.Obsolete(\"old\", true)] public override int X { get; set; } }")]
    [InlineData("public class Dto { [System.Obsolete(\"for serializers\", true)] public Dto() { } public int X { get; set; } }")]
    [InlineData("public class Base { public int X { get; set; } } public class Dto : Base { private new static int X() => 1; }")]
    [InlineData("public class Dto { public int X { get; set; } [System.Text.Json.Serialization.JsonInclude] public int Twice => X * 2; }")]
    [InlineData("public class Dto { public Dto() { } [System.Text.Json.Serialization.JsonConstructor] public Dto(int x) { X = x; } public int X { get; set; } }")]
    [InlineData("public class Dto { public Dto(int x) { X = x; } [System.Text.Json.Serialization.JsonInclude] public int X { get; private set; } }")]
    public void The_code_for_a_type_compiles_without_warnings(string type)
    {
        var (output, _, diagnostics) = Generate(type);

        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) == true));
        Assert.Empty(output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("public class Dto { public Dto? Next { get; set; } }", "'Dto' contains itself")]
    [InlineData("public class Dto { public int X { get; set; } public G<int>? Deep { get; set; } } public class G<T> { public G<G<T>>? Next { get; set; } }", "nested too deeply")]
    [InlineData("public class Dto { public System.Uri Where { get; set; } }", "'System.Uri' does not cross")]
    [InlineData("public struct Bad { } public class Dto { public Bad? Where { get; set; } }", "'Bad' has no public property")]
    [InlineData("public class Dto { public System.Uri[]? Where { get; set; } }", "'System.Uri' does not cross")]
    [InlineData("public class Dto { public System.Collections.Generic.HashSet<int>? Set { get; set; } }", "does not cross")]
    [InlineData("public class Dto { public System.Collections.Generic.Dictionary<System.Uri, int>? Map { get; set; } }", "'System.Uri' does not cross")]
    [InlineData("public class Dto { public System.Collections.Generic.Dictionary<int, System.Uri>? Map { get; set; } }", "'System.Uri' does not cross")]
    [InlineData("public class Dto { public (int, int) Pair { get; set; } }", "does not cross")]
    [InlineData("public class Dto { public int[,]? Grid { get; set; } }", "does not cross")]
    [InlineData("public abstract class Dto { }", "'Dto' does not cross")]
    [InlineData("public interface Dto { }", "'Dto' does not cross")]
    [InlineData("public class Dto { public int Computed => 1; }", "no public property")]
    [InlineData("public class Dto { [System.Text.Json.Serialization.JsonIgnore] public int X { get; set; } }", "no public property")]
    [InlineData("public class Dto { public Dto(int other) { } }", "needs a public constructor")]
    [InlineData("public class Dto { public Dto(string x) { } public int X { get; set; } }", "needs a public constructor")]
    [InlineData("public class Dto { public Dto(ref int x) { } public int X { get; set; } }", "needs a public constructor")]
    [InlineData("public class Dto { public Dto(int x) { } public Dto(int x, int y) { } public int X { get; } public int Y { get; } }", "needs a public constructor")]
    [InlineData("public class Dto { public int X { get; set; } public required int Field; }", "required member 'Field'")]
    [InlineData("public class Dto { public int X { get; set; } [System.Text.Json.Serialization.JsonIgnore] public required int Y { get; set; } }", "required member 'Y'")]
    [InlineData("public class Dto : System.Collections.Generic.List<int> { }", "'Dto' is a collection")]
    [InlineData("public class Dto { public Tags? Tags { get; set; } } public class Tags : System.Collections.Generic.List<string> { }", "'Tags' is a collection")]
    [InlineData("public class Dto : System.Collections.Generic.Dictionary<string, int> { public string? Title { get; set; } }", "'Dto' is a collection")]
    [InlineData("public class Dto { public System.Collections.Generic.List<Bag<int>>? Bags { get; set; } } public class Bag<T> : Titled<T> { } public class Titled<T> : System.Collections.Generic.List<T> { public string? Title { get; set; } }", "'Bag<int>' is a collection")]
    [InlineData("public class Dto : System.Collections.IEnumerable { public int X { get; set; } public System.Collections.IEnumerator GetEnumerator() => null!; }", "'Dto' is a collection")]
    [InlineData("public class Mid : System.EventArgs { } public class Dto : Mid { public int X { get; set; } }", "derives from 'System.EventArgs'")]
    [InlineData("public class Dto { public int X { get; set; } [System.Text.Json.Serialization.JsonInclude] public int Y { get; private set; } }", "the member 'Y'")]
    [InlineData("public class Dto { public int X { get; set; } [System.Text.Json.Serialization.JsonInclude] public int Field; }", "the member 'Field'")]
    [InlineData("public class Base { [System.Text.Json.Serialization.JsonInclude] internal int Y { get; set; } } public class Dto : Base { public int X { get; set; } }", "the member 'Y'")]
    [InlineData("public class Dto { public Dto() { } [System.Text.Json.Serialization.JsonConstructor] public Dto(int x) { X = x; } public int X { get; } public int Y { get; set; } }", "the member 'X'")]
    [InlineData("public class Base { public int X { get; set; } } public class Dto : Base { public static new int X { get; set; } }", "which another member hides")]
    public void A_type_that_cannot_be_sent_names_the_reason_and_the_JsonContext(string type, string reason)
    {
        var (_, _, diagnostics) = Generate(type);

        var d = Assert.Single(diagnostics);
        Assert.Equal("NWUI101", d.Id);
        Assert.Contains(reason, d.GetMessage(), StringComparison.Ordinal);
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

    [Theory]
    [InlineData("System.Threading.Tasks.Task<System.Uri> Use();")]
    [InlineData("System.Threading.Tasks.Task Use(System.Uri value);")]
    [InlineData("System.Threading.Tasks.Task Use(System.IProgress<System.Uri> progress);")]
    [InlineData("System.Collections.Generic.IAsyncEnumerable<System.Uri> Use();")]
    public void A_type_that_cannot_be_sent_is_refused_wherever_a_method_uses_it(string method)
    {
        var (_, _, diagnostics) = WorkerGeneratorTests.Generate(
            "[NetWasm.UI.Workers.WorkerContract(Worker = \"W\")] public interface IUse { " + method + " }\n" +
            "public static class Setup { public static object Create() => NetWasm.UI.Workers.WorkerServices.AddWorker<IUse>(new NetWasm.UI.Services()); }",
            WorkerGeneratorTests.Stubs);

        Assert.Contains("'IUse.Use': 'System.Uri' does not cross", Assert.Single(diagnostics).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_the_project_cannot_see_is_refused()
    {
        var (_, _, diagnostics) = WorkerGeneratorTests.Generate(
            "public static class Setup { public static object Create() => NetWasm.UI.Workers.WorkerServices.AddWorker<Outer.IHidden>(new NetWasm.UI.Services()); }\n" +
            "public class Outer { private class Hidden { public int X { get; set; } }\n" +
            "[NetWasm.UI.Workers.WorkerContract(Worker = \"W\")] public interface IHidden { System.Threading.Tasks.Task<Hidden> Get(); } }",
            WorkerGeneratorTests.Stubs);

        Assert.Contains("not accessible", Assert.Single(diagnostics).GetMessage(), StringComparison.Ordinal);
    }

    private static (Compilation Output, IReadOnlyList<SyntaxTree> Generated, IReadOnlyList<Diagnostic> Diagnostics) Generate(string type) => WorkerGeneratorTests.Generate(
        "#nullable enable\n[NetWasm.UI.Workers.WorkerContract(Worker = \"W\")] public interface IGet { System.Threading.Tasks.Task<Dto> Get(Dto value); }\n" + type +
        "\npublic static class Setup { public static object Create() => NetWasm.UI.Workers.WorkerServices.AddWorker<IGet>(new NetWasm.UI.Services()); }",
        WorkerGeneratorTests.Stubs + Bridge);

    private static string Shape(string type)
    {
        var (_, generated, diagnostics) = Generate(type);
        Assert.Empty(diagnostics);
        return System.Text.RegularExpressions.Regex.Match(string.Join("\n", generated), @"WorkerWriter\((-?\d+)\)").Groups[1].Value;
    }

    // The app side's own methods for All, without the call around them.
    private static (Func<object?, byte[]> Send, Func<byte[], object?> Receive) Codec()
    {
        var all = Compiled.Value.GetType("App.All")!;
        var methods = Proxy().GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Static);
        var send = methods.Single(m => m.Name.StartsWith("__send", StringComparison.Ordinal) && m.GetParameters()[0].ParameterType == all);
        var receive = methods.Single(m => m.Name.StartsWith("__receive", StringComparison.Ordinal) && m.ReturnType == all);
        return (v => (byte[])send.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [v], null)!, d => receive.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [d], null));
    }

    private static object? Setup(string method, params object[] args) => Compiled.Value.GetType("App.Setup")!.GetMethod(method)!.Invoke(null, args);

    private static object Proxy()
    {
        var type = Compiled.Value.GetTypes().Single(static t => t.Name.EndsWith("WorkerProxy_App_IEcho", StringComparison.Ordinal));
        return Activator.CreateInstance(type, Compiled.Value.GetType("NetWasm.UI.Workers.WorkerChannel")!.GetMethod("Dedicated")!.Invoke(null, new object?[] { "W", false }))!;
    }

    private static T Read<T>(Action<WorkerWriter> write, Func<WorkerReader, T> read)
    {
        var writer = new WorkerWriter(1);
        write(writer);
        var reader = new WorkerReader(writer.ToArray(), 1);
        var value = read(reader);
        reader.End();
        return value;
    }

    private static void Refused<T>(Action<WorkerWriter> write, Func<WorkerReader, T> read) => Assert.Throws<WorkerException>(() => { Read(write, read); });

    // All public properties, all the way down, as text.
    private static string Describe(object? value) => value switch
    {
        null => "null",
        string s => "\"" + s + "\"",
        DateTime d => d.ToString("O") + d.Kind,
        DateTimeOffset d => d.ToString("O"),
        TimeOnly t => t.ToString("O"),
        IDictionary map => "[" + string.Join(",", map.Keys.Cast<object>().Select(k => Describe(k) + "=" + Describe(map[k]))) + "]",
        IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Describe)) + "]",
        _ when value.GetType().Assembly == Compiled.Value && !value.GetType().IsEnum =>
            "{" + string.Join(",", value.GetType().GetProperties().Select(p => p.Name + "=" + Describe(p.GetValue(value)))) + "}",
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    private static Assembly Compile()
    {
        var (output, _, diagnostics) = WorkerGeneratorTests.Generate(App, WorkerGeneratorTests.Stubs + Bridge);
        Assert.Empty(diagnostics);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        return new AssemblyLoadContext("WorkerDataTests", isCollectible: true).LoadFromStream(pe);
    }
}
