using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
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
    public void An_error_goes_to_the_boundary_of_the_handler_that_asked()
    {
        var unhandled = new List<Exception>();
        App.OnError = unhandled.Add;
        App.Mount(new Lambda(() => Div(ErrorBoundary(
            () => Button("go", OnClick(() => Scheduler.AfterFlush(() => throw new InvalidOperationException("late")))),
            e => P("Error: " + e.Exception.Message)))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("<div><p>Error: late</p><!----></div>", Dom.Html);
        Assert.Empty(unhandled);
    }

    [Fact]
    public void An_error_with_no_boundary_goes_to_OnError_and_the_next_action_still_runs()
    {
        var unhandled = new List<Exception>();
        App.OnError = unhandled.Add;
        var ran = false;
        App.Mount(new Lambda(() => Button("go", OnClick(() =>
        {
            Scheduler.AfterFlush(() => throw new InvalidOperationException("late"));
            Scheduler.AfterFlush(() => ran = true);
        }))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("late", Assert.Single(unhandled).Message);
        Assert.True(ran);
    }

    [Fact]
    public void Context_is_looked_up_from_where_it_was_asked_for()
    {
        var name = new Context<string>("none");
        var tick = new Signal<int>(0);
        var seen = new List<string>();
        App.Mount(new Lambda(() =>
        {
            Provide(name, "outer");
            return Div(Provide(name, "inner", () => new Lambda(() =>
            {
                Scheduler.AfterFlush(() => seen.Add("build: " + Use(name)));
                _ = new Effect(() =>
                {
                    var n = tick.Value;
                    Scheduler.AfterFlush(() => seen.Add($"effect {n}: " + Use(name)));
                });
                return Button("go", OnClick(() => Scheduler.AfterFlush(() =>
                {
                    seen.Add("handler: " + Use(name));
                    Scheduler.AfterFlush(() => seen.Add("nested: " + Use(name)));
                })));
            }).Render()));
        }), "#app");
        Assert.Equal(["build: inner", "effect 0: inner"], seen);

        // A re-run of an effect has no handler behind it, whoever wrote the signal: its own scope counts.
        seen.Clear();
        tick.Value = 1;
        Assert.Equal(["effect 1: inner"], seen);

        seen.Clear();
        Fire(Dom.Query("button")!, "click");
        Assert.Equal(["handler: inner", "nested: inner"], seen);
    }

    [Fact]
    public void It_still_runs_when_the_branch_that_asked_has_gone_in_the_nearest_scope_left()
    {
        // A button that closes its own panel and then puts focus back, say.
        var name = new Context<string>("none");
        var open = new Signal<bool>(true);
        string? seen = null;
        App.Mount(new Lambda(() =>
        {
            Provide(name, "outer");
            return Div(When(() => open.Value, () => Provide(name, "panel", () => Button("close", OnClick(() =>
            {
                open.Value = false;
                Scheduler.AfterFlush(() => seen = Use(name) + " " + Dom.Html);
            })))));
        }), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.Equal("outer <div><!----></div>", seen);
    }

    [Fact]
    public async Task A_server_render_skips_it()
    {
        // As OnMount: the server has no document to measure or focus, and the page runs it once it has hydrated.
        var ran = 0;
        var result = await ServerRenderer.RenderAsync(() => new Lambda(() =>
        {
            Scheduler.AfterFlush(() => ran++);
            return P("hello");
        })).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("<p>hello</p>", result.Html);
        Assert.Equal(0, ran);
    }

    [Fact]
    public void A_null_action_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => Scheduler.AfterFlush(null!));
    }
}
