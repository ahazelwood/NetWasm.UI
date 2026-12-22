using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// How OnMount callbacks are drained: callbacks queued by a callback's own writes run in the same loop
/// (first in, first out) instead of in a nested flush, so long mount -> write -> mount chains don't grow
/// the stack and a real cycle is reported instead of overflowing it. The order callbacks run in is the
/// same as before: one shared first-in, first-out queue.
/// </summary>
public class OnMountSchedulingTests : RendererTest
{
    // Two branches whose OnMount callbacks flip the condition back: every mount unmounts itself and
    // mounts the other branch. Before the fix this recursed until the process crashed with a stack overflow.
    private static Lambda PingPong(Signal<bool> on, Action? onEachMount = null) => new(() => Div(When(
        () => on.Value,
        () => { OnMount(() => { onEachMount?.Invoke(); on.Value = false; }); return P("on"); },
        () => { OnMount(() => { onEachMount?.Invoke(); on.Value = true; }); return P("off"); })));

    [Fact]
    public void A_mount_cycle_is_reported_instead_of_overflowing_the_stack()
    {
        var on = new Signal<bool>(true);

        var ex = Assert.Throws<InvalidOperationException>(() => App.Mount(PingPong(on), "#app"));

        Assert.Equal("OnMount cycle detected.", ex.Message);
    }

    [Fact]
    public void A_mount_cycle_started_by_a_later_write_is_reported_to_the_writer()
    {
        var on = new Signal<bool>(true);
        var armed = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(When(() => armed.Value, () => PingPong(on).Render()))), "#app");

        var ex = Assert.Throws<InvalidOperationException>(() => armed.Value = true);

        Assert.Equal("OnMount cycle detected.", ex.Message);
    }

    [Fact]
    public void A_mount_cycle_between_sibling_components_is_reported()
    {
        // A's callback writes x, which rebuilds B; B's callback writes y, which rebuilds A; and so on.
        var x = new Signal<int>(0);
        var y = new Signal<int>(0);
        Show Half(Signal<int> watch, Signal<int> write, string name) => When(
            () => watch.Value % 2 == 0,
            () => { OnMount(() => write.Value++); return Span(name); },
            () => { OnMount(() => write.Value++); return Span(name); });

        var ex = Assert.Throws<InvalidOperationException>(() =>
            App.Mount(new Lambda(() => Div(Half(y, x, "a"), Half(x, y, "b"))), "#app"));

        Assert.Equal("OnMount cycle detected.", ex.Message);
    }

    [Fact]
    public void After_a_mount_cycle_the_loop_stops_and_later_callbacks_still_run()
    {
        var on = new Signal<bool>(true);
        var armed = new Signal<bool>(false);
        var showLater = new Signal<bool>(false);
        var mounts = 0;
        var later = false;
        App.Mount(new Lambda(() => Div(
            When(() => armed.Value, () => PingPong(on, () => mounts++).Render()),
            When(() => showLater.Value, () => { OnMount(() => later = true); return Span("later"); }))), "#app");

        Assert.Throws<InvalidOperationException>(() => armed.Value = true);
        var mountsAtError = mounts;

        // The callbacks left over when the cycle tripped are dropped, so the next flush doesn't resume the
        // loop, and the drain is not left stuck: a new callback still runs.
        showLater.Value = true;

        Assert.Equal(mountsAtError, mounts);
        Assert.True(later);
    }

    [Fact]
    public void A_long_finite_mount_chain_runs_without_growing_the_stack()
    {
        // 20,000 steps of mount -> write -> remount. Each step used to add a nested flush to the stack
        // (the issue's repro overflowed after 3,571), so this crashed the test host before the fix.
        const int steps = 20_000;
        var count = new Signal<int>(0);
        App.Mount(new Lambda(() => Div(When(
            () => count.Value % 2 == 0,
            () => { OnMount(() => { if (count.Value < steps) count.Value++; }); return P("even"); },
            () => { OnMount(() => { if (count.Value < steps) count.Value++; }); return P("odd"); }))), "#app");

        Assert.Equal(steps, count.Peek());
        Assert.Equal("<div><p>even</p><!----></div>", Dom.Html);
    }

    [Fact]
    public void Callbacks_queued_by_a_callback_run_after_those_already_queued()
    {
        // Same order as before the fix; this guards that it stays so.
        var order = new List<string>();
        var showChild = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(
            new Lambda(() =>
            {
                OnMount(() => { order.Add("a"); showChild.Value = true; });
                return Div(When(() => showChild.Value, () =>
                {
                    OnMount(() => order.Add("a.child"));
                    return Span("child");
                }));
            }),
            new Lambda(() =>
            {
                OnMount(() => order.Add("b"));
                return Span("b");
            }))), "#app");

        Assert.Equal(["a", "b", "a.child"], order);
    }

    [Fact]
    public void Each_callback_sees_the_writes_of_the_callbacks_before_it_applied()
    {
        var text = new Signal<string>("before");
        string? seenByB = null;
        App.Mount(new Lambda(() => Div(
            new Lambda(() => { OnMount(() => text.Value = "after"); return P(Text(text)); }),
            new Lambda(() => { OnMount(() => seenByB = Dom.Html); return Span("b"); }))), "#app");

        Assert.Equal("<div><p>after</p><span>b</span></div>", seenByB);
    }

    [Fact]
    public void A_throwing_callback_in_a_chain_does_not_stop_the_callbacks_it_queued()
    {
        var errors = new List<string>();
        App.OnError = e => errors.Add(e.Message);
        try
        {
            var show = new Signal<bool>(false);
            var childMounted = false;
            App.Mount(new Lambda(() =>
            {
                OnMount(() =>
                {
                    show.Value = true;          // queues the child's callback...
                    throw new InvalidOperationException("boom");
                });
                return Div(When(() => show.Value, () => { OnMount(() => childMounted = true); return Span("c"); }));
            }), "#app");

            Assert.Equal(["boom"], errors);
            Assert.True(childMounted);          // ...which still runs after the error was reported.
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void When_OnError_rethrows_the_remaining_callbacks_still_run_and_the_first_error_is_rethrown()
    {
        var errors = new List<string>();
        Exception? rethrown = null;
        App.OnError = e => { errors.Add(e.Message); rethrown ??= e; throw e; };
        try
        {
            var show = new Signal<bool>(false);
            var order = new List<string>();
            var ex = Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(
                new Lambda(() =>
                {
                    OnMount(() =>
                    {
                        order.Add("a");
                        show.Value = true;      // queues the child's callback...
                        throw new InvalidOperationException("first");
                    });
                    return Div(When(() => show.Value, () => { OnMount(() => order.Add("child")); return Span("c"); }));
                }),
                new Lambda(() => { OnMount(() => { order.Add("b"); throw new InvalidOperationException("second"); }); return P("b"); }),
                new Lambda(() => { OnMount(() => order.Add("c")); return P("c"); }))), "#app"));

            Assert.Same(rethrown, ex);          // the first error, as thrown by OnError
            Assert.Equal("first", ex.Message);
            Assert.Equal(["first", "second"], errors);
            Assert.Equal(["a", "b", "c", "child"], order);   // ...and every callback ran in the same drain
            Assert.Contains("<span>c</span>", Dom.Html);

            // Nothing was left queued: the next flush runs no callback again.
            new Signal<int>(0).Value = 1;
            Assert.Equal(["a", "b", "c", "child"], order);
            Assert.Equal(["first", "second"], errors);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void An_effect_cycle_started_in_a_callback_is_still_reported_as_an_update_cycle()
    {
        // Unchanged by the fix: the callback's batch flushes the effect, whose own guard trips first.
        var n = new Signal<int>(0);

        var ex = Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() =>
        {
            OnMount(() => _ = new Effect(() => n.Value = n.Value + 1));
            return P("x");
        }), "#app"));

        Assert.StartsWith("Reactive update cycle detected:", ex.Message);
    }

    [Fact]
    public void An_explicit_flush_inside_a_callback_does_not_run_the_next_callbacks_mid_callback()
    {
        var order = new List<string>();
        var text = new Signal<string>("before");
        App.Mount(new Lambda(() => Div(
            new Lambda(() =>
            {
                OnMount(() =>
                {
                    text.Value = "after";
                    Scheduler.Flush();          // applies the write now...
                    order.Add($"a sees {Dom.Html.Contains("after")}");
                    order.Add("a done");
                });
                return P(Text(text));
            }),
            new Lambda(() => { OnMount(() => order.Add("b")); return Span("b"); }))), "#app");

        // ...but b's callback waits for a's to return.
        Assert.Equal(["a sees True", "a done", "b"], order);
    }

    [Fact]
    public void A_callback_that_removes_a_sibling_skips_the_siblings_queued_callback()
    {
        // Both callbacks are queued by the same mount and each one removes the other. Whichever runs first
        // disposes the other's owner before the loop reaches it, so exactly one runs, as with the nested flush.
        var showA = new Signal<bool>(true);
        var showB = new Signal<bool>(true);
        var ran = new List<string>();
        App.Mount(new Lambda(() => Div(
            Div(When(() => showA.Value, () => { OnMount(() => { ran.Add("a"); showB.Value = false; }); return Span("a"); })),
            Div(When(() => showB.Value, () => { OnMount(() => { ran.Add("b"); showA.Value = false; }); return Span("b"); })))), "#app");

        var only = Assert.Single(ran);
        Assert.Contains($"<span>{only}</span>", Dom.Html);
        Assert.DoesNotContain($"<span>{(only == "a" ? "b" : "a")}</span>", Dom.Html);
    }

    [Fact]
    public void OnMount_called_inside_a_callback_runs_later_in_the_same_drain()
    {
        var order = new List<string>();
        App.Mount(new Lambda(() =>
        {
            OnMount(() =>
            {
                order.Add("outer start");
                OnMount(() => order.Add("inner"));   // queued, not run in the middle of this callback
                order.Add("outer end");
            });
            return P("x");
        }), "#app");

        Assert.Equal(["outer start", "outer end", "inner"], order);
    }

    [Fact]
    public void A_root_mounted_from_a_callback_gets_its_callbacks_in_the_same_drain()
    {
        var order = new List<string>();
        App.Mount(new Lambda(() =>
        {
            OnMount(() =>
            {
                App.Mount(new Lambda(() => { OnMount(() => order.Add("second root")); return P("2"); }), "#app");
                order.Add("first root");
            });
            return P("1");
        }), "#app");

        Assert.Equal(["first root", "second root"], order);
    }

    [Fact]
    public void A_cycle_through_OnCleanup_and_OnMount_is_reported()
    {
        // The fallback pattern from the issue: mounting fills the slot (hiding the fallback), the fallback's
        // cleanup empties it again (showing the fallback), and so on.
        var filled = new Signal<bool>(false);
        var ex = Assert.Throws<InvalidOperationException>(() => App.Mount(new Lambda(() => Div(When(
            () => filled.Value,
            () => { OnCleanup(() => { }); OnMount(() => filled.Value = false); return P("content"); },
            () => { OnMount(() => filled.Value = true); return P("fallback"); }))), "#app"));

        Assert.Equal("OnMount cycle detected.", ex.Message);
    }

    [Fact]
    public void A_write_from_a_flushed_handler_still_runs_the_callbacks_it_queues()
    {
        // The host may dispatch an event while it applies a batch (Flushed), re-entering the scheduler.
        var show = new Signal<bool>(false);
        var mounted = 0;
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => { OnMount(() => mounted++); return Span("s"); }))), "#app");
        var fired = false;
        void Handler()
        {
            if (!fired)
            {
                fired = true;
                show.Value = true;
            }
        }

        Scheduler.Flushed += Handler;
        try
        {
            Scheduler.Batch(() => { });         // a flush whose Flushed handler writes
            new Signal<int>(0).Value = 1;       // any write flushes
        }
        finally
        {
            Scheduler.Flushed -= Handler;
        }

        Assert.True(fired);
        Assert.Equal(1, mounted);
        Assert.Contains("<span>s</span>", Dom.Html);
    }
}
