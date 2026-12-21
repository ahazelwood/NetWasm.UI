using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Errors nothing handled and nothing can rethrow (<c>ErrorHandling.Unobserved</c>): a server render's go to the sink
/// its host gave it (NwUi.AspNetCore logs them), and the standard error fallback keeps the stack trace on .NET.
/// </summary>
public class UnobservedErrorTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed class Restore(TextWriter saved) : IDisposable
    {
        public void Dispose() => Console.SetError(saved);
    }

    private static (StringWriter Log, IDisposable Restore) CaptureConsole()
    {
        var saved = Console.Error;
        var log = new StringWriter();
        Console.SetError(log);
        return (log, new Restore(saved));
    }

    private static Exception Thrown(string message)
    {
        try
        {
            throw new InvalidOperationException(message);
        }
        catch (InvalidOperationException e)
        {
            return e;
        }
    }

    // The sink gets its target back, so the reported list arrives as the first argument.
    private static void Report(object target, Exception error) => ((List<Exception>)target).Add(error);

    [Fact]
    public void On_dotnet_standard_error_gets_the_one_line_summary_then_the_stack_trace()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;

        ErrorHandling.Unobserved(new AggregateException("outer", Thrown("boom")));

        var lines = log.ToString().Split(Environment.NewLine);
        Assert.Equal("Unhandled exception: System.AggregateException: outer (boom) ---> System.InvalidOperationException: boom", lines[0]);
        Assert.Contains(lines, l => l.TrimStart().StartsWith("at ", StringComparison.Ordinal) && l.Contains(nameof(Thrown), StringComparison.Ordinal));
    }

    [Fact]
    public void An_exception_never_thrown_has_no_stack_trace_so_standard_error_gets_its_one_line_only()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;

        // Set on a task without being thrown: neither it nor its inner exception has a trace to add.
        ErrorHandling.Unobserved(new InvalidOperationException("outer", new ArgumentException("inner")));

        Assert.Equal(
            "Unhandled exception: System.InvalidOperationException: outer ---> System.ArgumentException: inner" + Environment.NewLine,
            log.ToString());
    }

    [Fact]
    public async Task A_render_with_a_sink_reports_there_and_not_to_standard_error()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var reported = new List<Exception>();
        var error = Thrown("lost");

        var run = ServerRenderer.StartIsolated(
            () => new Lambda(() =>
            {
                ErrorHandling.Unobserved(error);
                return P("page");
            }),
            new ServerRenderOptions { Timeout = Guard },
            unobserved: Report, unobservedTarget: reported);

        Assert.Equal("<p>page</p>", (await run.Result.WaitAsync(Guard)).Html);
        await run.Completion.WaitAsync(Guard);
        Assert.Same(error, Assert.Single(reported));
        Assert.Empty(log.ToString());
    }

    [Fact]
    public async Task A_render_without_a_sink_writes_to_standard_error_and_the_next_render_of_its_state_has_no_sink()
    {
        var (log, restore) = CaptureConsole();
        using var _ = restore;
        var reported = new List<Exception>();
        Component Page() => new Lambda(() =>
        {
            ErrorHandling.Unobserved(Thrown("plain"));
            return P("page");
        });

        // A sink is the render's own: a render that reuses its pooled state gets none.
        var first = ServerRenderer.StartIsolated(Page, new ServerRenderOptions { Timeout = Guard }, unobserved: Report, unobservedTarget: reported);
        await first.Completion.WaitAsync(Guard);
        var second = ServerRenderer.StartIsolated(Page, new ServerRenderOptions { Timeout = Guard });
        await second.Completion.WaitAsync(Guard);

        Assert.Single(reported);
        Assert.StartsWith("Unhandled exception: System.InvalidOperationException: plain" + Environment.NewLine, log.ToString());
    }
}
