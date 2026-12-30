using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NetWasm.UI.Tests;

/// <summary>
/// The real WorkerChannel, WorkerCall and WorkerCalls with generated code on both sides. Only their JavaScript imports are
/// replaced, by a browser that can damage a notification on its way to the app.
/// </summary>
public class WorkerChannelTests
{
    private const string Unreadable = "WorkerException: A value between the app and a worker can't be read: they may be from different builds.";

    private const string Browser = """
        namespace System.Runtime.InteropServices.JavaScript
        {
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class JSExportAttribute : System.Attribute { public JSExportAttribute(string name) { } }

            public sealed class JSSubscription { }
        }

        namespace Fake
        {
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using NetWasm.UI.Workers;

            public static class Browser
            {
                public static readonly List<string> Log = new();
                private static readonly List<object?> args = new();
                private static TaskCompletionSource<bool> terminated = new();
                private static Action<int, int>? dispatch;
                private static object? value;
                private static int damaged = -1;
                private static int sent;
                private static int handles;

                // The number of the notification that arrives with another shape, counted from now; -1 for none.
                public static void Damage(int number)
                {
                    damaged = number;
                    sent = 0;
                }

                public static object? Call(string name, params object?[] a)
                {
                    if (name.StartsWith("arg", StringComparison.Ordinal))
                    {
                        args.Add(a[0]);
                        return null;
                    }

                    if (name.StartsWith("take", StringComparison.Ordinal)) return value;
                    if (name.StartsWith("notify", StringComparison.Ordinal))
                    {
                        Notify((int)a[0]!, (int)a[1]!, a[2]);
                        return null;
                    }

                    var stop = terminated.Task; // before the worker runs, which can already terminate it
                    switch (name)
                    {
                        case "create": return ++handles;
                        case "hardwareConcurrency": return 4;
                        case "subscribe":
                            dispatch = (Action<int, int>)a[0]!;
                            return new System.Runtime.InteropServices.JavaScript.JSSubscription();
                        case "invokeVoid": return Void(Invoke((string)a[1]!, (int)a[2]!), stop);
                        case "invokeBytes": return Bytes((Task<byte[]?>)Invoke((string)a[1]!, (int)a[2]!), stop);
                        case "cancel":
                            Log.Add(name);
                            WorkerCalls.Cancel((int)a[1]!);
                            return null;
                        case "credit":
                            WorkerCalls.Credit((int)a[1]!, (int)a[2]!);
                            return null;
                        case "terminate":
                            Log.Add(name);
                            var stopped = terminated;
                            terminated = new();
                            stopped.SetResult(true);
                            return null;
                        default: throw new NotSupportedException(name);
                    }
                }

                private static Task Invoke(string op, int callId)
                {
                    var all = args.Prepend(callId).ToArray();
                    args.Clear();
                    return (Task)typeof(Browser).Assembly.GetTypes().Where(t => t.Name.StartsWith("WorkerExports_", StringComparison.Ordinal))
                        .Select(t => t.GetMethod(op)).Single(m => m is not null)!.Invoke(null, all)!;
                }

                // A call in progress fails when its worker is terminated.
                private static async Task Void(Task call, Task stop)
                {
                    if (await Task.WhenAny(call, stop).ConfigureAwait(false) == stop) throw new Exception("terminated");
                    await call.ConfigureAwait(false);
                }

                private static async Task<byte[]?> Bytes(Task<byte[]?> call, Task stop)
                {
                    await Void(call, stop).ConfigureAwait(false);
                    return await call.ConfigureAwait(false);
                }

                private static void Notify(int callId, int channel, object? sentValue)
                {
                    value = sentValue;
                    if (sent++ == damaged)
                    {
                        var bytes = (byte[])((byte[])sentValue!).Clone();
                        bytes[0] ^= 1;
                        value = bytes;
                    }

                    try
                    {
                        dispatch!(callId, channel);
                    }
                    catch (Exception e)
                    {
                        Log.Add("lost " + e.GetType().Name); // the browser only reports it
                    }
                    finally
                    {
                        value = null;
                    }
                }
            }
        }
        """;

    private const string App = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        using System.Threading;
        using System.Threading.Tasks;
        using NetWasm.UI.Workers;

        namespace App;

        public sealed record Item(int Number);

        [WorkerContract(Worker = "W")]
        public interface IItems
        {
            IAsyncEnumerable<Item> Count(int count, IProgress<Item>? progress = null, CancellationToken cancellationToken = default);
            Task<Item> Work(int count, IProgress<Item>? progress = null, CancellationToken cancellationToken = default);
        }

        [WorkerService]
        public sealed class Items : IItems
        {
            public static int PauseAt = -1; // until Resume
            public static int HoldAt = -1; // until cancelled
            public static readonly TaskCompletionSource<bool> Resume = new();

            public async IAsyncEnumerable<Item> Count(int count, IProgress<Item>? progress, [EnumeratorCancellation] CancellationToken cancellationToken)
            {
                progress?.Report(new Item(-1));
                for (var i = 0; i < count; i++)
                {
                    await At(i, cancellationToken);
                    yield return new Item(i);
                }
            }

            public async Task<Item> Work(int count, IProgress<Item>? progress, CancellationToken cancellationToken)
            {
                for (var i = 0; i < count; i++)
                {
                    await At(i, cancellationToken);
                    progress?.Report(new Item(i));
                }

                return new Item(count);
            }

            private static async Task At(int i, CancellationToken cancellationToken)
            {
                if (i == PauseAt) await Resume.Task.ConfigureAwait(false);
                if (i == HoldAt) await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
        }

        public static class Setup
        {
            public static object Create() => new NetWasm.UI.Services().AddWorkerPool<IItems>();

            public static WorkerChannel Channel(bool terminate) => WorkerChannel.Pool("W", 1, terminate);

            public static void Stops(int pauseAt, int holdAt) => (Items.PauseAt, Items.HoldAt) = (pauseAt, holdAt);

            public static void Resume() => Items.Resume.SetResult(true);

            // What was read, then how the loop ended. next gets each number and returns false to leave the loop.
            public static Task<string> Read(IItems items, int count, List<int>? reports, Func<int, bool>? next, CancellationToken cancellationToken) =>
                Read(items.Count(count, reports is null ? null : Worker.Progress<Item>(p => reports.Add(p.Number)), cancellationToken), static i => i.Number, next);

            public static async Task<string> Work(IItems items, int count, List<int> reports, CancellationToken cancellationToken)
            {
                try
                {
                    return "result " + (await items.Work(count, Worker.Progress<Item>(p => reports.Add(p.Number)), cancellationToken).ConfigureAwait(false)).Number;
                }
                catch (Exception e)
                {
                    return Text(e);
                }
            }

            // A reader that throws something else, as a JsonContext's does.
            public static Task<string> ReadWith(WorkerChannel channel, Exception exception) => Read(channel.Stream<int>(
                static call =>
                {
                    call.ArgI32(3);
                    call.ArgBool(false);
                    return call.InvokeVoid("App_IItems_Count");
                },
                () => throw exception), static i => i, null);

            private static async Task<string> Read<T>(IAsyncEnumerable<T> items, Func<T, int> number, Func<int, bool>? next)
            {
                var read = new List<int>();
                var end = "end";
                try
                {
                    await foreach (var item in items.ConfigureAwait(false))
                    {
                        read.Add(number(item));
                        if (next?.Invoke(number(item)) == false) break;
                    }
                }
                catch (Exception e)
                {
                    end = Text(e);
                }

                return string.Join(",", read) + "|" + end;
            }

            private static string Text(Exception e) => e.GetType().Name + ": " + e.Message + (e.InnerException is null ? "" : " < " + e.InnerException.GetType().Name);
        }
        """;

    private static readonly Lazy<byte[]> Compiled = new(Compile);

    // Statics hold the calls and the browser, so each test gets its own.
    private readonly Assembly assembly = new AssemblyLoadContext("WorkerChannelTests", isCollectible: true).LoadFromStream(new MemoryStream(Compiled.Value));

    [Theory]
    [InlineData(3, 0, "")] // the worker finishes before the first item is read
    [InlineData(3, 2, "0,1")]
    [InlineData(16, 0, "")]
    [InlineData(40, 0, "")] // the worker waits for credit
    [InlineData(40, 15, "0,1,2,3,4,5,6,7,8,9,10,11,12,13,14")]
    [InlineData(40, 20, "0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19")] // sent after the first credit
    public async Task An_item_that_cannot_be_read_ends_the_loop_after_the_items_before_it(int count, int damaged, string read)
    {
        foreach (var terminate in new[] { false, true })
        {
            var items = Proxy(terminate);
            Log().Clear();
            Damage(damaged);

            Assert.Equal(read + "|" + Unreadable, await Read(items, count));
            Assert.Equal(count < 40 ? [] : new[] { terminate ? "terminate" : "cancel" }, Log());
            await WorksAgain(items);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_item_that_cannot_be_read_wakes_a_loop_that_waits(bool terminate)
    {
        var items = Proxy(terminate);
        Damage(2);
        Setup("Stops", 2, 3);

        var reading = Read(items, 5);
        Assert.False(reading.IsCompleted);
        Setup("Resume");

        Assert.Equal("0,1|" + Unreadable, await reading);
        Assert.Equal(new[] { terminate ? "terminate" : "cancel" }, Log());
        await WorksAgain(items);
    }

    [Fact]
    public async Task Leaving_the_loop_before_the_item_that_cannot_be_read_throws_nothing()
    {
        var items = Proxy(terminate: false);
        Damage(2);

        Assert.Equal("0,1|end", await Read(items, 40, next: static i => i < 1));
        Assert.Equal(new[] { "cancel" }, Log());
        await WorksAgain(items);
    }

    [Fact]
    public async Task The_items_that_arrived_still_come_when_the_token_is_cancelled_and_then_the_error()
    {
        using var cancel = new CancellationTokenSource();
        var items = Proxy(terminate: false);
        Damage(2);

        Assert.Equal("0,1|" + Unreadable, await Read(items, 40, next: i =>
        {
            cancel.Cancel();
            return true;
        }, cancellationToken: cancel.Token));
        await WorksAgain(items);
    }

    [Fact]
    public async Task Another_exception_while_reading_an_item_becomes_a_WorkerException()
    {
        var channel = Setup("Channel", false)!;

        Assert.Equal("|WorkerException: bad < FormatException", await Soon((Task<string>)Setup("ReadWith", channel, new FormatException("bad"))!));
        Assert.Empty(Log());
    }

    [Theory]
    [InlineData(0, -1, false, "")]
    [InlineData(1, -1, false, "0")] // the worker finishes, and its result is not used
    [InlineData(1, 2, false, "0")] // the worker runs until it is cancelled
    [InlineData(0, -1, true, "")]
    [InlineData(1, 2, true, "0")]
    public async Task Progress_that_cannot_be_read_fails_the_call_and_stops_the_worker(int damaged, int holdAt, bool terminate, string reported)
    {
        var items = Proxy(terminate);
        var reports = new List<int>();
        Damage(damaged);
        Setup("Stops", -1, holdAt);

        Assert.Equal(Unreadable, await Work(items, 4, reports));
        Assert.Equal(reported, string.Join(",", reports));
        Assert.Equal(new[] { terminate ? "terminate" : "cancel" }, Log());
        await WorksAgain(items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Progress_that_cannot_be_read_fails_a_stream_too(bool terminate)
    {
        var items = Proxy(terminate);
        var reports = new List<int>();
        Damage(0);

        Assert.Equal("|" + Unreadable, await Read(items, 40, reports));
        Assert.Empty(reports);
        Assert.Contains(terminate ? "terminate" : "cancel", Log());
        await WorksAgain(items);
    }

    // The pool has one worker, so a call that kept it would make these wait. No call is left over either.
    private async Task WorksAgain(object items)
    {
        var active = (IDictionary)assembly.GetType("NetWasm.UI.Workers.WorkerCall")!.GetField("Active", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        for (var i = 0; i < 1000 && active.Count > 0; i++)
        {
            await Task.Delay(10); // a cancelled worker can end a moment after the loop
        }

        Assert.Empty(active);
        Damage(-1);
        Setup("Stops", -1, -1);
        var reports = new List<int>();

        Assert.Equal(string.Join(",", Enumerable.Range(0, 30)) + "|end", await Read(items, 30));
        Assert.Equal("result 2", await Work(items, 2, reports));
        Assert.Equal(new[] { 0, 1 }, reports);
        Assert.DoesNotContain(Log(), static l => l.StartsWith("lost", StringComparison.Ordinal));
        Assert.Empty(active);
    }

    private Task<string> Read(object items, int count, List<int>? reports = null, Func<int, bool>? next = null, CancellationToken cancellationToken = default) =>
        Soon((Task<string>)Setup("Read", items, count, reports, next, cancellationToken)!);

    private Task<string> Work(object items, int count, List<int> reports) =>
        Soon((Task<string>)Setup("Work", items, count, reports, CancellationToken.None)!);

    // Fails instead of hanging when a loop waits forever.
    private static Task<string> Soon(Task<string> task) => task.WaitAsync(TimeSpan.FromSeconds(30));

    // Without xunit's context, which would run the worker and the loop on two threads at once; a browser has one.
    private object? Setup(string method, params object?[] args)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return assembly.GetType("App.Setup")!.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    private void Damage(int number) => assembly.GetType("Fake.Browser")!.GetMethod("Damage")!.Invoke(null, [number]);

    private List<string> Log() => (List<string>)assembly.GetType("Fake.Browser")!.GetField("Log")!.GetValue(null)!;

    private object Proxy(bool terminate) => Activator.CreateInstance(
        assembly.GetTypes().Single(static t => t.Name.EndsWith("WorkerProxy_App_IItems", StringComparison.Ordinal)), Setup("Channel", terminate))!;

    private static byte[] Compile()
    {
        var (output, _, diagnostics) = WorkerGeneratorTests.Generate(App, WorkerGeneratorTests.Stubs + Browser);
        Assert.Empty(diagnostics);
        var options = (CSharpParseOptions)output.SyntaxTrees.First().Options;
        output = output.AddSyntaxTrees(new[] { "Worker.cs", "WorkerCall.cs", "WorkerCalls.cs", "WorkerChannel.cs" }
            .Select(name => CSharpSyntaxTree.ParseText(WithoutImports(name), options, path: name)));
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        return pe.ToArray();
    }

    // Gives each extern method of a source file a body that calls the simulated browser.
    private static string WithoutImports(string name)
    {
        using var stream = typeof(WorkerChannelTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        var source = Regex.Replace(reader.ReadToEnd(), @"\[JSImport\(""(\w+)"", Module\)\]\s+public static extern (\S+) (\w+)\((.*)\);", static m =>
        {
            var returns = m.Groups[2].Value;
            var args = string.Concat(Regex.Matches(m.Groups[4].Value, @" (\w+)(?:, |$)").Select(static a => ", " + a.Groups[1].Value));
            return $"public static {returns} {m.Groups[3].Value}({m.Groups[4].Value}) => {(returns == "void" ? "" : "(" + returns + ")")}global::Fake.Browser.Call(\"{m.Groups[1].Value}\"{args});";
        });
        Assert.DoesNotContain(" extern ", source, StringComparison.Ordinal);
        return source;
    }
}
