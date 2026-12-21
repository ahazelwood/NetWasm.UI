using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>Scheduler.AfterFlush: work done once per update, after the update has reached the host.</summary>
public class AfterFlushTests : RendererTest
{
    [Fact]
    public void Queued_during_an_update_it_runs_once_the_host_has_the_update()
    {
        var count = new Signal<int>(0);
        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");
        string? seen = null;

        Scheduler.Batch(() =>
        {
            count.Value = 1;
            Scheduler.AfterFlush(() => seen = Dom.Query("p")!.ToHtml());
            Assert.Null(seen);
        });

        Assert.Equal("<p>1</p>", seen);
    }

    [Fact]
    public void Many_requests_in_one_update_can_share_one_run()
    {
        // The pattern it is for: events set a flag and queue one run; the run clears the flag.
        var runs = 0;
        var queued = false;
        void Request()
        {
            if (!queued)
            {
                queued = true;
                Scheduler.AfterFlush(() => { queued = false; runs++; });
            }
        }

        Scheduler.Batch(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                Request();
            }
        });
        Assert.Equal(1, runs);

        Scheduler.Batch(Request);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Outside_an_update_it_runs_now()
    {
        var ran = false;

        Scheduler.AfterFlush(() => ran = true);

        Assert.True(ran);
    }

    [Fact]
    public void Its_writes_reach_the_host_and_its_own_requests_run_after_the_ones_queued_before()
    {
        var text = new Signal<string>("a");
        App.Mount(new Lambda(() => P(Text(() => text.Value))), "#app");
        var order = new List<string>();

        Scheduler.Batch(() =>
        {
            Scheduler.AfterFlush(() =>
            {
                order.Add("first");
                text.Value = "b";
                Scheduler.AfterFlush(() => order.Add("third: " + Dom.Query("p")!.ToHtml()));
            });
            Scheduler.AfterFlush(() => order.Add("second"));
        });

        Assert.Equal(["first", "second", "third: <p>b</p>"], order);
    }

    [Fact]
    public void A_null_action_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => Scheduler.AfterFlush(null!));
    }
}
