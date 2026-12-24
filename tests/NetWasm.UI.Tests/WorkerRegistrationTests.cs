using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Compiles the worker interceptors with a recording <c>WorkerChannel</c> in place of the browser one and runs them: a
/// worker and a pool registered on a builder's services behave as they do on <see cref="Services"/>.
/// </summary>
public class WorkerRegistrationTests : RendererTest
{
    // WorkerChannel and WorkerCall as the proxies use them; each step is logged instead of reaching a Web Worker.
    private const string Channel = """
        namespace NetWasm.UI.Workers
        {
            public sealed class WorkerChannel : System.IDisposable
            {
                public static readonly System.Collections.Generic.List<string> Log = new();

                private readonly string name;

                private WorkerChannel(string name)
                {
                    this.name = name;
                    Log.Add("start " + name);
                }

                public static WorkerChannel Dedicated(string? worker, bool terminateOnCancel) => new("dedicated " + worker + " " + terminateOnCancel);

                public static WorkerChannel Pool(string? worker, int size, bool terminateOnCancel) => new("pool " + worker + " " + size + " " + terminateOnCancel);

                public System.Threading.Tasks.ValueTask<WorkerCall> BeginAsync(System.Threading.CancellationToken cancellationToken) => new(new WorkerCall(name));

                public void Dispose() => Log.Add("dispose " + name);
            }

            public sealed class WorkerCall
            {
                private readonly string name;

                internal WorkerCall(string name) => this.name = name;

                public System.Threading.Tasks.Task InvokeVoid(string op)
                {
                    WorkerChannel.Log.Add("call " + name + " " + op);
                    return System.Threading.Tasks.Task.CompletedTask;
                }

                public System.Threading.Tasks.Task Complete(System.Threading.Tasks.Task task, System.Threading.CancellationToken cancellationToken) => task;
            }
        }
        """;

    private const string App = """
        using System.Threading.Tasks;
        using NetWasm.UI;
        using NetWasm.UI.Workers;

        namespace App;

        [WorkerContract(Worker = "App.Worker")]
        public interface IJob { Task RunAsync(); }

        [WorkerContract(Worker = "App.Worker")]
        public interface IBatch { Task RunAsync(); }

        public static class Setup
        {
            public static Services Old() => new Services().AddWorker<IJob>(terminateOnCancel: true).AddWorkerPool<IBatch>(size: 3);

            public static NetWasmAppServices Builder(NetWasmAppServices services) =>
                services.AddWorker<IJob>(terminateOnCancel: true).AddWorkerPool<IBatch>(size: 3);

            // What a component does: inject each service twice and call it once.
            public static void Use()
            {
                var job = Html.Inject<IJob>();
                var batch = Html.Inject<IBatch>();
                WorkerChannel.Log.Add("same " + (ReferenceEquals(job, Html.Inject<IJob>()) && ReferenceEquals(batch, Html.Inject<IBatch>())));
                job.RunAsync().GetAwaiter().GetResult();
                batch.RunAsync().GetAwaiter().GetResult();
            }
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(Compile);

    private static readonly string[] Expected =
    [
        "start dedicated App.Worker True",
        "start pool App.Worker 3 False",
        "same True",
        "call dedicated App.Worker True App_IJob_RunAsync",
        "call pool App.Worker 3 False App_IBatch_RunAsync",
    ];

    public override void Dispose()
    {
        NetWasmApplication.ForgetRunning();
        base.Dispose();
    }

    [Fact]
    public void A_worker_and_a_pool_registered_on_the_builder_start_on_first_inject_and_stop_with_the_app()
    {
        var log = Log();
        var builder = new NetWasmAppBuilder("http://localhost/");
        Invoke("Builder", builder.Services);
        var app = builder.Build();
        Assert.Empty(log); // nothing starts before a component injects it

        app.Mount(new Lambda(() =>
        {
            Invoke("Use");
            return P("workers");
        }));

        Assert.Equal(Expected, log);
        app.Stop();
        Assert.Equal(new[] { "dispose dedicated App.Worker True", "dispose pool App.Worker 3 False" }, log.Skip(Expected.Length).Order());
    }

    [Fact]
    public void The_builder_and_the_old_pattern_register_the_same_services()
    {
        var log = Log();
        var services = (Services)Invoke("Old")!;
        var app = new NetWasmAppBuilder("http://localhost/").Build();
        app.Mount(new Lambda(() => Provide(services, () =>
        {
            Invoke("Use");
            return P("workers");
        })));
        app.Stop();
        var old = log.ToList();
        log.Clear();

        var builder = new NetWasmAppBuilder("http://localhost/");
        Invoke("Builder", builder.Services);
        app = builder.Build();
        app.Mount(new Lambda(() =>
        {
            Invoke("Use");
            return P("workers");
        }));
        app.Stop();

        Assert.Equal(old.Take(Expected.Length), log.Take(Expected.Length));
        Assert.Equal(old.Skip(Expected.Length).Order(), log.Skip(Expected.Length).Order());
        Assert.Equal(Expected.Length + 2, log.Count);
    }

    [Fact]
    public void Registering_a_worker_after_Build_throws()
    {
        var builder = new NetWasmAppBuilder("http://localhost/");
        builder.Build();

        var e = Assert.Throws<TargetInvocationException>(() => Invoke("Builder", builder.Services));
        Assert.IsType<InvalidOperationException>(e.InnerException);
        Assert.Empty(Log());
    }

    private static List<string> Log()
    {
        var log = (List<string>)Compiled.Value.GetType("NetWasm.UI.Workers.WorkerChannel")!.GetField("Log")!.GetValue(null)!;
        log.Clear();
        return log;
    }

    private static object? Invoke(string method, params object[] args) =>
        Compiled.Value.GetType("App.Setup")!.GetMethod(method)!.Invoke(null, args);

    private static Assembly Compile()
    {
        var (output, _, diagnostics) = WorkerGeneratorTests.Generate(App, WorkerGeneratorTests.Stubs + Channel);
        Assert.Empty(diagnostics);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;

        // A collectible context of its own: the stub NetWasm.UI.Workers types never meet a real one.
        return new AssemblyLoadContext("WorkerRegistrationTests", isCollectible: true).LoadFromStream(pe);
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }
}
