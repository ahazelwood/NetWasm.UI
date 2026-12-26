using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// An error that escapes a flush, because App.OnError rethrows it: the update still finishes and reaches the host, and
/// then the caller gets the first error.
/// </summary>
public class FlushErrorTests : RendererTest
{
    private readonly Signal<int> count = new(0);

    // An effect that throws on every run but its first.
    private void Throwing(string message) => _ = new Effect(() =>
    {
        if (count.Value > 0)
        {
            throw new InvalidOperationException(message);
        }
    });

    private static void Rethrow() => App.OnError = ex => throw ex;

    private string? Change(int value = 1) => Record.Exception(() => count.Value = value)?.Message;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_page_shows_the_update_whether_the_effect_that_threw_ran_first_or_last(bool first)
    {
        Rethrow();
        if (first)
        {
            Throwing("effect");
        }

        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");
        if (!first)
        {
            Throwing("effect");
        }

        var batches = Renderer.FlushCount;
        Assert.Equal("effect", Change());

        Assert.Equal("<p>1</p>", Dom.Html);
        Assert.Equal(1, Renderer.FlushCount - batches);
    }

    [Fact]
    public void The_first_of_several_errors_comes_out_and_OnError_gets_each()
    {
        var reported = new List<string>();
        App.OnError = ex => { reported.Add(ex.Message); throw ex; };
        Throwing("one");
        Throwing("two");
        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");

        Assert.Equal("one", Change());

        Assert.Equal(["one", "two"], reported);
        Assert.Equal("<p>1</p>", Dom.Html);

        // Nothing is left over for an update that has no error.
        reported.Clear();
        Assert.Null(Change(0));
        Assert.Empty(reported);
        Assert.Equal("<p>0</p>", Dom.Html);
    }

    [Fact]
    public void An_error_in_the_flush_that_ends_an_event_reaches_the_dispatch_after_the_output()
    {
        Rethrow();
        Throwing("effect");
        App.Mount(new Lambda(() => Button(Text(() => count.Value.ToString()), OnClick(() => count.Value++))), "#app");

        Assert.Equal("effect", Record.Exception(() => Fire(Dom.Query("button")!, "click"))?.Message);

        Assert.Equal("<button>1</button>", Dom.Html);
    }

    [Fact]
    public void OnMount_callbacks_of_the_update_run_and_the_error_still_comes_out()
    {
        Rethrow();
        Throwing("effect");
        string? seen = null;
        App.Mount(new Lambda(() => Div(When(() => count.Value > 0, () =>
        {
            OnMount(() => seen = Dom.Html);
            return P("new");
        }))), "#app");

        Assert.Equal("effect", Change());

        Assert.Equal("<div><p>new</p><!----></div>", seen);
    }

    [Theory]
    [InlineData(false)]     // the callback throws
    [InlineData(true)]      // an effect in the flush after the callback throws
    public void An_effects_error_comes_out_before_one_of_an_OnMount_callback(bool inFlush)
    {
        Rethrow();
        Throwing("effect");
        var late = new Signal<int>(0);
        _ = new Effect(() => { if (late.Value > 0) { throw new InvalidOperationException("late"); } });
        App.Mount(new Lambda(() => Div(When(() => count.Value > 0, () =>
        {
            OnMount(() =>
            {
                if (!inFlush)
                {
                    throw new InvalidOperationException("mount");
                }

                late.Value = 1;
            });
            return P(Text(() => late.Value.ToString()));
        }))), "#app");

        Assert.Equal("effect", Change());

        Assert.Equal(inFlush ? "<div><p>1</p><!----></div>" : "<div><p>0</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void An_error_in_the_flush_after_an_OnMount_callback_does_not_stop_the_callbacks_after_it()
    {
        Rethrow();
        Throwing("effect");
        var ran = false;

        Assert.Equal("effect", Record.Exception(() => App.Mount(new Lambda(() =>
        {
            OnMount(() => count.Value = 1);
            OnMount(() => ran = true);
            return P(Text(() => count.Value.ToString()));
        }), "#app"))?.Message);

        Assert.Equal("<p>1</p>", Dom.Html);
        Assert.True(ran);
    }

    [Fact]
    public void A_flush_inside_an_event_handler_sends_the_output_and_the_error_comes_out_when_the_event_is_done()
    {
        var reported = new List<string>();
        App.OnError = ex => { reported.Add(ex.Message); throw ex; };
        Throwing("effect");
        string? seen = null;
        App.Mount(new Lambda(() => Button(Text(() => count.Value.ToString()), OnClick(() =>
        {
            count.Value = 1;
            Scheduler.Flush();
            seen = Dom.Html;
        }))), "#app");

        Assert.Equal("effect", Record.Exception(() => Fire(Dom.Query("button")!, "click"))?.Message);

        Assert.Equal("<button>1</button>", seen);
        Assert.Equal(["effect"], reported);
    }

    [Theory]
    [InlineData(false, "Reactive update cycle detected.")]
    [InlineData(true, "effect")]
    public void A_Flushed_handler_that_always_writes_ends_with_the_first_error(bool effectThrows, string message)
    {
        Rethrow();
        if (effectThrows)
        {
            Throwing("effect");
        }

        var runs = 0;
        var mounted = 0;
        void Write()
        {
            // A new effect each time, so that only the guard of the whole flush can end it.
            runs++;
            var go = new Signal<bool>(false);
            _ = new Effect(() => _ = go.Value);
            go.Value = true;
        }

        Scheduler.Flushed += Write;
        var error = Record.Exception(() => Scheduler.Batch(() =>
        {
            count.Value = 1;
            Scheduler.AfterFlush(() => mounted++);
        }));
        Scheduler.Flushed -= Write;

        Assert.Equal(message, error?.Message);
        Assert.InRange(runs, 10_000, 100_001);
        Assert.Equal(0, mounted);
        Scheduler.Flush();
        Assert.Equal(1, mounted);
    }

    [Fact]
    public void An_OnMount_callback_whose_update_never_settles_stops_the_callbacks_after_it()
    {
        // Were they run, each would start the update that never settles again.
        var runs = 0;
        var later = 0;
        void Next()
        {
            var go = new Signal<bool>(false);
            _ = new Effect(() => { if (go.Value) { runs++; Next(); } });
            go.Value = true;
        }

        var error = Record.Exception(() => Scheduler.Batch(() =>
        {
            Scheduler.AfterFlush(Next);
            Scheduler.AfterFlush(() => later++);
        }));

        Assert.Equal("Reactive update cycle detected.", error?.Message);
        Assert.InRange(runs, 99_000, 100_001);
        Assert.Equal(0, later);
    }

    [Fact]
    public void An_effects_error_comes_out_before_an_OnMount_cycle()
    {
        Rethrow();
        Throwing("effect");
        void Again() => Scheduler.AfterFlush(Again);

        Assert.Equal("effect", Record.Exception(() => Scheduler.Batch(() =>
        {
            count.Value = 1;
            Again();
        }))?.Message);

        // The callbacks of the cycle are gone, as they are without the other error.
        Assert.Null(Record.Exception(Scheduler.Flush));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_Flushed_handler_that_throws_stops_neither_the_other_handlers_nor_the_first_error(bool effectThrows)
    {
        Rethrow();
        if (effectThrows)
        {
            Throwing("effect");
        }

        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");
        void Bad() => throw new InvalidOperationException("handler");

        // The app's handler before the renderer's, as when the app adds it before it starts.
        Renderer.Reset();
        Scheduler.Flushed += Bad;
        Renderer.Initialize(Dom);
        var after = 0;
        void Count() => after++;
        Scheduler.Flushed += Count;
        void Worse() => throw new InvalidOperationException("later handler");
        Scheduler.Flushed += Worse;
        var mounted = false;

        var error = Record.Exception(() => Scheduler.Batch(() =>
        {
            count.Value = 1;
            Scheduler.AfterFlush(() => mounted = true);
        }));

        Assert.Equal(effectThrows ? "effect" : "handler", error?.Message);
        Assert.Equal("<p>1</p>", Dom.Html);
        Assert.Equal(1, after);

        // The host may not have the update, so what waits for it waits for the next flush.
        Assert.False(mounted);
        Scheduler.Flushed -= Bad;
        Scheduler.Flushed -= Worse;
        Scheduler.Flush();
        Assert.True(mounted);
    }

    [Fact]
    public void A_flush_asked_for_while_the_output_is_applied_runs_after_an_error()
    {
        Rethrow();
        Throwing("effect");
        var second = new Signal<int>(0);
        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString() + second.Value))), "#app");
        void Write() => second.Value = 5;
        Scheduler.Flushed += Write;

        Assert.Equal("effect", Change());

        Assert.Equal("<p>15</p>", Dom.Html);
    }

    [Fact]
    public void A_cycle_whose_effect_throws_on_every_run_still_ends()
    {
        var runs = 0;
        Rethrow();
        var shown = new Signal<int>(0);
        App.Mount(new Lambda(() => P(Text(() => shown.Value.ToString()))), "#app");
        _ = new Effect(() =>
        {
            if (count.Value > 0)
            {
                runs++;
                count.Value++;
                throw new InvalidOperationException("effect");
            }
        });

        Assert.Equal("effect", Record.Exception(() => Scheduler.Batch(() => { count.Value = 1; shown.Value = 7; }))?.Message);

        // 1,000 runs and 8 more while the scheduler looks for the cycle; then the effect is gone.
        Assert.Equal(1_008, runs);
        Assert.Equal("<p>7</p>", Dom.Html);
        Assert.Null(Change(1));
        Assert.Equal(1_008, runs);
    }

    [Theory]
    [InlineData(false, "Reactive update cycle detected.")]
    [InlineData(true, "effect")]
    public void An_update_that_never_settles_ends_with_its_output_sent(bool effectThrows, string message)
    {
        // Each run makes the effect that the next one runs, so no effect runs often enough for the guard per effect.
        Rethrow();
        if (effectThrows)
        {
            Throwing("effect");
        }

        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");
        var runs = 0;
        void Next()
        {
            var go = new Signal<bool>(false);
            _ = new Effect(() =>
            {
                if (go.Value)
                {
                    runs++;
                    Next();
                }
            });
            go.Value = true;
        }

        var error = Record.Exception(() => Scheduler.Batch(() =>
        {
            count.Value = 1;
            Next();
        }));

        Assert.Equal(message, error?.Message);
        Assert.InRange(runs, 99_000, 100_000);
        Assert.Equal("<p>1</p>", Dom.Html);
    }

    [Fact]
    public void An_error_from_the_cleanup_of_an_effect_stopped_for_a_cycle_comes_out_after_the_output()
    {
        // The last run before the guard stops the effect (see CycleGuardTests): only its cleanup runs in the guard.
        const int lastRun = 1_009;
        var reported = new List<string>();
        App.OnError = ex =>
        {
            reported.Add(ex.Message);
            if (ex.Message == "cleanup")
            {
                throw ex;
            }
        };
        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");
        var n = new Signal<int>(0);
        var runs = 0;

        var error = Record.Exception(() => Scheduler.Batch(() =>
        {
            count.Value = 1;
            _ = new Effect(() =>
            {
                if (++runs == lastRun)
                {
                    OnCleanup(() => throw new InvalidOperationException("cleanup"));
                }

                n.Value = n.Value + 1;
            });
        }));

        // OnError takes the cycle and rethrows only the cleanup's error, so that one is what is left to throw.
        Assert.Equal("cleanup", error?.Message);
        Assert.Equal(2, reported.Count);
        Assert.StartsWith("Reactive update cycle detected:", reported[1]);
        Assert.Equal(lastRun, runs);
        Assert.Equal("<p>1</p>", Dom.Html);
    }

    [Fact]
    public void Without_OnError_the_error_comes_out_as_before()
    {
        Throwing("one");
        Throwing("two");
        App.Mount(new Lambda(() => P(Text(() => count.Value.ToString()))), "#app");

        Assert.Equal("one", Change());

        Assert.Equal("<p>1</p>", Dom.Html);
        Assert.Null(Record.Exception(Scheduler.Flush));
    }

    [Fact]
    public async Task A_server_render_still_fails_with_the_first_error_and_the_next_one_is_clean()
    {
        var ran = 0;
        var error = await Record.ExceptionAsync(() => ServerRenderer.RenderAsync(() => new Lambda(() =>
        {
            App.OnError = ex => throw ex;
            var go = new Signal<bool>(false);
            _ = new Effect(() => { if (go.Value) { throw new InvalidOperationException("one"); } });
            _ = new Effect(() => { if (go.Value) { ran++; throw new InvalidOperationException("two"); } });
            go.Value = true;
            return P("page");
        })).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal("one", (error?.InnerException ?? error)?.Message);
        Assert.Equal(1, ran);

        var next = await ServerRenderer.RenderAsync(() => new Lambda(() => P("page"))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("<p>page</p>", next.Html);
    }
}
