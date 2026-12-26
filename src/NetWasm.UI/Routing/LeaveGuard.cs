using System;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// A leave guard in an app whose route tables change. There a page can go without a navigation while its guard waits for
/// an answer: its dialog goes with it, so the answer may never come. Nothing is left to lose then, and the navigation
/// goes on. Other apps have none of this.
/// </summary>
internal sealed class LeaveGuard : IDisposable
{
    private readonly Func<NavigationRequest, ValueTask<bool>> guard;
    private readonly Scope page;
    private TaskCompletionSource<bool>? waiting;

    private LeaveGuard(Func<NavigationRequest, ValueTask<bool>> guard, Scope page)
    {
        this.guard = guard;
        this.page = page;
    }

    /// <summary>Adds <paramref name="guard"/>, wrapped, while the page of <paramref name="outlet"/> is built.</summary>
    internal static IDisposable Add(NavigationPipeline pipeline, Func<NavigationRequest, ValueTask<bool>> guard, RouteOutlet outlet)
    {
        var waiter = new LeaveGuard(guard, outlet.pageScope!);
        var entry = pipeline.Add(waiter.Ask, outlet);
        Scope.Current!.Register(waiter);
        return entry;
    }

    private ValueTask<bool> Ask(NavigationRequest request)
    {
        var result = guard(request);
        if (result.IsCompleted || request.RedirectTo is not null)
        {
            return result;
        }

        var answer = new TaskCompletionSource<bool>();
        waiting = answer;
        _ = Wait(result, answer);
        return new ValueTask<bool>(answer.Task);
    }

    private static async Task Wait(ValueTask<bool> result, TaskCompletionSource<bool> answer)
    {
        try
        {
            answer.TrySetResult(await result);
        }
        catch (OperationCanceledException)
        {
            answer.TrySetCanceled();
        }
        catch (Exception ex)
        {
            // Nobody waits for the answer any more when the page went first or a newer navigation started: the pipeline
            // ignores it then, as it does for a guard it awaits itself.
            answer.TrySetException(ex);
        }
    }

    // Disposed with the part of the page the guard was added in, which may go while the page stays: it asks on then.
    public void Dispose()
    {
        if (page.IsDisposed && waiting is { } answer)
        {
            // After the update that took the page: going on now would change the path in the middle of it. Does nothing
            // when the guard has answered by then.
            Scheduler.QueueAfterFlush(() => answer.TrySetResult(true));
        }
    }
}
