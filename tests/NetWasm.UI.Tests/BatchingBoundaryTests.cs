using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// Which entry points run their writes as one update. Two writes that belong together (a first and a last name) are
/// one update when an effect reading both never sees the first without the second, and the renderer sends one batch.
/// </summary>
public sealed class BatchingBoundaryTests : RendererTest
{
    private readonly FakeClock clock = new();
    private readonly Signal<string> first = new("-");
    private readonly Signal<string> last = new("-");
    private readonly List<string> seen = new();

    public BatchingBoundaryTests()
    {
        Timers.Schedule = clock.Schedule;
        _ = new Effect(() => seen.Add(first.Value + " " + last.Value));
    }

    private void Write()
    {
        first.Value = "Ada";
        last.Value = "Lovelace";
    }

    // Seen states after the initial one: ["Ada Lovelace"] when the two writes were one update.
    private List<string> Updates() => seen.Skip(1).ToList();

    [Fact]
    public void An_event_handler_is_one_update()
    {
        App.Mount(new Lambda(() => Button("go", OnClick(_ => Write()))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal(["Ada Lovelace"], Updates());
    }

    [Fact]
    public void A_timer_callback_is_one_update()
    {
        App.Mount(new Lambda(() => Div(Text("x"), new Lambda(() =>
        {
            After(10, Write);
            return Span();
        }))), "#app");

        clock.Advance(10);

        Assert.Equal(["Ada Lovelace"], Updates());
    }

    [Fact]
    public void Code_after_an_await_in_an_event_handler_is_not_one_update()
    {
        var gate = new TaskCompletionSource();
        App.Mount(new Lambda(() => Div(
            P(Text(() => first.Value), Text(() => last.Value)),
            Button("go", OnClick(async _ =>
            {
                await gate.Task;
                Write();
            })))), "#app");
        Fire(Dom.Query("button")!, "click");
        var batches = Dom.BatchCount;

        gate.SetResult();   // the continuation runs here, after the handler's batch has ended

        Assert.Equal(["Ada -", "Ada Lovelace"], Updates());   // the half-done state was seen
        Assert.Equal(2, Dom.BatchCount - batches);           // and rendered twice
    }

    [Fact]
    public void A_call_from_outside_the_framework_is_not_one_update()
    {
        // What a [JSExport] method, a socket message or a library callback is: plain code, no batch around it.
        Write();

        Assert.Equal(["Ada -", "Ada Lovelace"], Updates());
    }

    [Fact]
    public void Wrapping_in_scheduler_batch_makes_it_one_update()
    {
        Scheduler.Batch(Write);

        Assert.Equal(["Ada Lovelace"], Updates());
    }

    [Fact]
    public void Form_submit_work_after_an_await_is_not_one_update()
    {
        var form = new Form();
        var gate = new TaskCompletionSource();
        var submit = form.SubmitAsync(async () =>
        {
            await gate.Task;
            Write();
        });

        gate.SetResult();

        Assert.True(submit.IsCompleted);
        Assert.Equal(["Ada -", "Ada Lovelace"], Updates());
    }
}
