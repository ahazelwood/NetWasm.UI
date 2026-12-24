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
    private readonly NavigationPipeline.Entry entry;
    private readonly Func<NavigationRequest, ValueTask<bool>> guard;
    private TaskCompletionSource<bool>? waiting;

    private LeaveGuard(NavigationPipeline.Entry entry)
    {
        this.entry = entry;
        guard = entry.Guard;
    }

    /// <summary>Wraps the guard of <paramref name="entry"/>, which was added while building a page.</summary>
    internal static void Add(NavigationPipeline.Entry entry)
    {
        var waiter = new LeaveGuard(entry);
        entry.Guard = waiter.Ask;
        Scope.Current!.Register(waiter);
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
        if (entry.PageScope!.IsDisposed && waiting is { } answer)
        {
            // After the update that took the page: going on now would change the path in the middle of it. Does nothing
            // when the guard has answered by then.
            Scheduler.QueueAfterFlush(() => answer.TrySetResult(true));
        }
    }
}
