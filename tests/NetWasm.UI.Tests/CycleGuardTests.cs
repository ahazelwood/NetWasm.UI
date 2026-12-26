using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// The scheduler's cycle guard: an effect that runs more than 1,000 times in one update is taken for a cycle. The
/// scheduler then records which effect queues which for a few more runs (8), and an effect whose chain of queuers leads
/// back to it is on the cycle and is disposed, so the next update does not start the cycle again; an effect that only
/// follows the cycle keeps running. The error goes to the stopped effect's boundary.
/// </summary>
public class CycleGuardTests : RendererTest
{
    private const string Cycle = "Reactive update cycle detected";

    private static Node Fallback(BoundaryError e) => P(Class("error"), e.Message);

    private FakeDomHost.FakeNode ById(string tag, string id) =>
        Dom.Query(tag, n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

    private bool ShowsCycleError => Dom.Html.Contains("<p class=\"error\">" + Cycle + ":");

    [Fact]
    public void A_self_feeding_effect_stops_after_a_bounded_number_of_its_own_runs()
    {
        var n = new Signal<int>(0);
        var runs = 0;

        var ex = Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
            _ = new Effect(() => { runs++; n.Value = n.Value + 1; })));

        Assert.StartsWith(Cycle + ":", ex.Message);
        Assert.Contains("1,000 times in one update", ex.Message);
        Assert.Contains("Peek()", ex.Message);
        // The first run, then 1,000 re-runs and 8 more while the scheduler looks for the cycle; the next is refused.
        Assert.Equal(1_009, runs);
    }

    [Fact]
    public void The_effect_in_a_cycle_is_disposed_so_the_next_write_does_not_cycle_again()
    {
        var n = new Signal<int>(0);
        var runs = 0;
        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
            _ = new Effect(() => { runs++; n.Value = n.Value + 1; })));

        var before = runs;
        n.Value = -1;   // used to throw again (and trap in Wasm)

        Assert.Equal(before, runs);
    }

    [Fact]
    public void A_cycle_between_two_effects_stops_one_of_them()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var runsA = 0;
        var runsB = 0;

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
        {
            _ = new Effect(() => { runsA++; b.Value = a.Value + 1; });
            _ = new Effect(() => { runsB++; a.Value = b.Value + 1; });
        }));

        Assert.InRange(runsA, 1_000, 1_010);
        Assert.InRange(runsB, 1_000, 1_010);

        // One of the two was disposed, which breaks the loop: writes now settle, and the other still runs once each.
        var (beforeA, beforeB) = (runsA, runsB);
        a.Value = 100;
        b.Value = 100;
        Assert.InRange(runsA + runsB - beforeA - beforeB, 1, 2);
    }

    [Fact]
    public void A_cycle_through_three_effects_stops_one_and_leaves_the_others_running()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var c = new Signal<int>(0);
        var runs = new int[3];

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
        {
            _ = new Effect(() => { runs[0]++; b.Value = a.Value + 1; });
            _ = new Effect(() => { runs[1]++; c.Value = b.Value + 1; });
            _ = new Effect(() => { runs[2]++; a.Value = c.Value + 1; });
        }));

        Assert.All(runs, r => Assert.InRange(r, 1_000, 1_010));

        // Exactly one was stopped: each write now runs at most the two left, once each, and nothing cycles.
        var before = runs.Sum();
        a.Value = -10;
        b.Value = -20;
        c.Value = -30;
        Assert.InRange(runs.Sum() - before, 3, 5);
    }

    [Fact]
    public void A_cycle_through_a_computed_value_is_found()
    {
        // a goes 1, 2, ... 6, 0, 1, ...: it never repeats the value it had, so the loop never settles.
        var a = new Signal<int>(0);
        var doubled = new Computed<int>(() => a.Value * 2);
        var runs = 0;

        Assert.StartsWith(Cycle, Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
            _ = new Effect(() => { runs++; a.Value = (doubled.Value / 2 + 1) % 7; }))).Message);

        Assert.Equal(1_009, runs);
        a.Value = 3;
        Assert.Equal(1_009, runs);
    }

    [Fact]
    public void A_cycle_between_two_effects_through_a_computed_value_is_found()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var doubled = new Computed<int>(() => a.Value * 2);
        var runsA = 0;
        var runsB = 0;

        Assert.StartsWith(Cycle, Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
        {
            _ = new Effect(() => { runsA++; b.Value = doubled.Value / 2 + 1; });
            _ = new Effect(() => { runsB++; a.Value = b.Value % 7; });
        })).Message);

        Assert.InRange(runsA, 1_000, 1_010);
        Assert.InRange(runsB, 1_000, 1_010);

        // One of the two was stopped: writes now settle.
        a.Value = 3;
        b.Value = 4;
    }

    [Fact]
    public void A_loop_through_a_computed_value_that_reaches_a_fixed_point_settles_with_every_value_current()
    {
        // b = min(2a / 2 + 1, 50) and a = b: both climb to 50, then the next write of b is 50 again, Signal skips an equal
        // value, and the loop ends. Each effect saw the other's last write, and the computed value is current.
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var doubled = new Computed<int>(() => a.Value * 2);
        var seenByA = -1;
        var seenByB = -1;
        var runsA = 0;

        Scheduler.Batch(() =>
        {
            _ = new Effect(() => { runsA++; seenByA = doubled.Value; b.Value = Math.Min(seenByA / 2 + 1, 50); });
            _ = new Effect(() => { seenByB = b.Value; a.Value = seenByB; });
        });

        Assert.Equal(50, a.Value);
        Assert.Equal(50, b.Value);
        Assert.Equal(100, doubled.Value);
        Assert.Equal(100, seenByA);
        Assert.Equal(50, seenByB);
        Assert.InRange(runsA, 50, 52);
    }

    [Fact]
    public void A_loop_whose_values_wrap_around_to_a_fixed_point_settles()
    {
        // b = 2a + 1 and a = b + 1 make a = 2a + 2, which climbs 2, 6, 14, ... until int arithmetic wraps it to -2, its
        // fixed point: then b is written the value it already has and the loop ends, consistent, in about 31 turns.
        // (The first versions of the tests above used these values and ended quietly for this reason.)
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var doubled = new Computed<int>(() => a.Value * 2);

        Scheduler.Batch(() =>
        {
            _ = new Effect(() => b.Value = doubled.Value + 1);
            _ = new Effect(() => a.Value = b.Value + 1);
        });

        Assert.Equal(-2, a.Value);
        Assert.Equal(-3, b.Value);
        Assert.Equal(-4, doubled.Value);
    }

    [Fact]
    public void A_cycle_written_inside_Untracked_is_still_found()
    {
        // The write is not tracked, but it still comes from the effect's run: the guard follows who woke whom, not reads.
        var n = new Signal<int>(0);
        var runs = 0;

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() => _ = new Effect(() =>
        {
            runs++;
            var value = n.Value;
            Scheduler.Untracked(() => n.Value = value + 1);
        })));

        Assert.Equal(1_009, runs);
    }

    [Fact]
    public void An_effect_that_converges_in_a_few_runs_is_not_a_cycle()
    {
        var n = new Signal<int>(0);
        var runs = 0;
        _ = new Effect(() =>
        {
            runs++;
            if (n.Value < 10)
            {
                n.Value = n.Value + 1;
            }
        });

        Assert.Equal(10, n.Value);
        Assert.Equal(11, runs);
    }

    [Theory]
    [InlineData(999, false)]    // 1,000 runs in the update: the most an effect may run
    [InlineData(1_100, true)]   // would need 1,101: taken for a cycle, even though it would have stopped on its own
    public void An_effect_that_converges_runs_up_to_1000_times_in_one_update(int target, bool stopped)
    {
        var n = new Signal<int>(0);
        var limit = new Signal<int>(0);
        var runs = 0;
        var followerRuns = 0;
        _ = new Effect(() =>
        {
            runs++;
            if (n.Value < limit.Value)
            {
                n.Value = n.Value + 1;
            }
        });
        _ = new Effect(() => { followerRuns++; _ = n.Value; });
        runs = 0;
        followerRuns = 0;

        // Stopped, it wrote on each of its 1,008 runs (1,000, then 8 while the scheduler looked for the cycle).
        var writes = stopped ? 1_008 : target;
        if (stopped)
        {
            Assert.StartsWith(Cycle, Assert.Throws<InvalidOperationException>(() => limit.Value = target).Message);
            Assert.Equal(writes, runs);
        }
        else
        {
            limit.Value = target;
            Assert.Equal(target + 1, runs);
        }

        Assert.Equal(writes, n.Value);
        Assert.Equal(writes, followerRuns);

        // Only the effect that wrote was stopped (when it was): the follower still runs, once per write.
        n.Value = target + 5;
        Assert.Equal(writes + 1, followerRuns);
    }

    [Fact]
    public void Many_effects_running_once_each_are_not_a_cycle()
    {
        // The per-effect limit counts runs of one effect: 5,000 effects woken by one write run once each.
        var source = new Signal<int>(0);
        var total = 0;
        for (var i = 0; i < 5_000; i++)
        {
            _ = new Effect(() => total += source.Value);
        }

        source.Value = 1;

        Assert.Equal(5_000, total);
    }

    [Fact]
    public void An_effect_rerun_in_many_separate_updates_is_not_a_cycle()
    {
        // The count starts again with each flush: 2,000 writes, each in its own update, are 2,000 runs, not a cycle.
        var n = new Signal<int>(0);
        var runs = 0;
        _ = new Effect(() => { runs++; _ = n.Value; });

        for (var i = 1; i <= 2_000; i++)
        {
            n.Value = i;
        }

        Assert.Equal(2_001, runs);
    }

    [Fact]
    public void A_follower_that_writes_another_signal_is_not_stopped_even_when_it_reaches_the_limit_first()
    {
        // copy follows the cycle and writes total, which wakes show: it wakes effects, but none of them wakes it back.
        // It is queued before the effect that cycles, so it reaches the limit first.
        var a = new Signal<int>(0);
        var total = new Signal<int>(0);
        var shown = -1;
        var copyRuns = 0;
        var loopRuns = 0;
        _ = new Effect(() => shown = total.Value);

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
        {
            _ = new Effect(() => { copyRuns++; total.Value = a.Value; });
            _ = new Effect(() => { loopRuns++; a.Value = a.Value + 1; });
        }));

        Assert.Equal(1_009, loopRuns);
        Assert.InRange(copyRuns, 1_005, 1_012);

        a.Value = 7;
        Assert.Equal(7, shown);
        a.Value = 8;
        Assert.Equal(8, shown);
    }

    [Fact]
    public void An_effect_that_a_Flushed_handler_wakes_over_and_over_is_not_stopped()
    {
        // The handler writes after the effects of a turn are done, so no effect woke this one. Taking the effect that
        // ran last for the one that did would put it on a cycle with itself.
        var n = new Signal<int>(0);
        var runs = 0;
        _ = new Effect(() => { runs++; _ = n.Value; });
        void CountUp()
        {
            if (n.Peek() is > 0 and < 1_100)
            {
                n.Value = n.Peek() + 1;
            }
        }

        Scheduler.Flushed += CountUp;
        try
        {
            n.Value = 1;
        }
        finally
        {
            Scheduler.Flushed -= CountUp;
        }

        Assert.Equal(1_100, n.Value);
        Assert.Equal(1_101, runs); // the first run, then one for each value
        n.Value = 5_000;
        Assert.Equal(1_102, runs);
    }

    [Fact]
    public void Effects_unrelated_to_the_cycle_keep_running()
    {
        var source = new Signal<int>(0);
        var n = new Signal<int>(0);
        var seen = new int[100];
        for (var i = 0; i < seen.Length; i++)
        {
            var slot = i;
            _ = new Effect(() => seen[slot] = source.Value);
        }

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
            _ = new Effect(() => n.Value = n.Value + 1)));

        source.Value = 5;
        Assert.All(seen, s => Assert.Equal(5, s));
    }

    [Fact]
    public void Two_independent_cycles_in_one_update_are_both_stopped_and_each_reported()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var runsA = 0;
        var runsB = 0;

        Scheduler.Batch(() =>
        {
            _ = new Effect(() => { runsA++; a.Value = a.Value + 1; });
            _ = new Effect(() => { runsB++; b.Value = b.Value + 1; });
        });

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.StartsWith(Cycle, e.Message));
        Assert.Equal(1_009, runsA);
        Assert.Equal(1_009, runsB);

        a.Value = 0;
        b.Value = 0;
        Assert.Equal(1_009, runsA);
        Assert.Equal(1_009, runsB);
    }

    [Fact]
    public void Two_independent_cycles_without_a_handler_throw_once()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);

        var ex = Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
        {
            _ = new Effect(() => a.Value = a.Value + 1);
            _ = new Effect(() => b.Value = b.Value + 1);
        }));

        Assert.StartsWith(Cycle, ex.Message);
        a.Value = 0;
        b.Value = 0;
    }

    [Fact]
    public void A_cycle_started_in_a_nested_batch_runs_when_the_outer_batch_ends()
    {
        var n = new Signal<int>(0);
        var runs = 0;
        var innerReturned = false;

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() =>
        {
            Scheduler.Batch(() => _ = new Effect(() => { runs++; n.Value = n.Value + 1; }));
            innerReturned = true;
            Assert.Equal(1, runs);
        }));

        Assert.True(innerReturned);
        Assert.Equal(1_009, runs);
    }

    [Fact]
    public void A_cycle_from_an_event_handler_goes_to_the_nearest_boundary_and_the_page_keeps_working()
    {
        var armed = new Signal<bool>(false);
        var clicks = new Signal<int>(0);
        var n = new Signal<int>(0);
        App.Mount(new Lambda(() => Div(
            Button(Id("arm"), "arm", OnClick(() => armed.Value = true)),
            Button(Id("count"), "count", OnClick(() => clicks.Value++)),
            Span(Id("clicks"), Text(() => clicks.Value.ToString())),
            ErrorBoundary(
                () => Div(When(() => armed.Value, () => Div(new Lambda(() =>
                {
                    _ = new Effect(() => n.Value = n.Value + 1);
                    return P("looping");
                })), () => P("idle"))),
                Fallback))), "#app");

        Fire(ById("button", "arm"), "click");   // does not throw: the boundary took the error

        Assert.True(ShowsCycleError, Dom.Html);
        Assert.DoesNotContain("looping", Dom.Html);

        Fire(ById("button", "count"), "click");
        Fire(ById("button", "count"), "click");
        Assert.Contains("<span id=\"clicks\">2</span>", Dom.Html);
    }

    [Fact]
    public void A_cycle_from_an_event_handler_without_a_boundary_goes_to_App_OnError_and_the_dom_is_flushed()
    {
        var errors = new List<Exception>();
        App.OnError = errors.Add;
        var n = new Signal<int>(0);
        var label = new Signal<string>("before");
        App.Mount(new Lambda(() => Div(
            Span(Id("label"), Text(label)),
            Button("go", OnClick(() =>
            {
                label.Value = "after";
                _ = new Effect(() => n.Value = n.Value + 1);
            })))), "#app");

        Fire(Dom.Query("button")!, "click");

        Assert.StartsWith(Cycle, Assert.Single(errors).Message);
        Assert.Contains("<span id=\"label\">after</span>", Dom.Html);

        // The next update works and reports nothing.
        label.Value = "again";
        Assert.Contains("<span id=\"label\">again</span>", Dom.Html);
        Assert.Single(errors);
    }

    [Fact]
    public void A_component_whose_effect_cycled_can_be_unmounted_and_mounted_again()
    {
        var shown = new Signal<bool>(false);
        var n = new Signal<int>(0);
        var builds = 0;
        App.Mount(new Lambda(() => Div(new Show(() => shown.Value, () => Div(ErrorBoundary(() => Div(new Lambda(() =>
        {
            builds++;
            _ = new Effect(() => n.Value = n.Value + 1);
            return P("looping");
        })), Fallback))))), "#app");

        shown.Value = true;
        Assert.True(ShowsCycleError, Dom.Html);

        shown.Value = false;
        Assert.False(ShowsCycleError, Dom.Html);
        n.Value = 0;   // the stopped effect does not run, and nothing else reads n

        shown.Value = true;
        Assert.Equal(2, builds);
        Assert.True(ShowsCycleError, Dom.Html);
    }

    [Fact]
    public void A_keyed_list_that_an_effect_touches_stops_quickly_and_stays_usable()
    {
        // The shape from the benchmark: an effect reads the list and touches it, so the list walks every row on each
        // turn of the cycle. The guard stops it after about 1,000 turns, not 50,000.
        var items = new Signal<IReadOnlyList<string>>(Enumerable.Range(0, 100).Select(i => "r" + i).ToArray());
        var turns = 0;
        App.Mount(new Lambda(() => Ul(Each(() => items.Value, s => s, s => Li(s)))), "#app");

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() => _ = new Effect(() =>
        {
            turns++;
            _ = items.Value;
            items.Touch();
        })));

        Assert.InRange(turns, 1_000, 1_010);

        // The list still updates afterwards, and no cycle starts again.
        items.Value = ["a", "b"];
        Assert.Contains("<ul><li>a</li><li>b</li><!---->", Dom.Html);
    }

    [Fact]
    public void A_cycle_next_to_10000_rows_costs_about_1000_list_walks()
    {
        // The old guard counted every effect's runs together up to 100,000, so the list walked its 10,000 rows about
        // 50,000 times before the cycle stopped. Counting walks (not time) keeps this exact on any machine.
        var items = new Signal<IReadOnlyList<int>>(Enumerable.Range(0, 10_000).ToArray());
        var walks = 0;
        App.Mount(new Lambda(() => Ul(Each(() => { walks++; return items.Value; }, i => i, i => Li(i.ToString())))), "#app");
        walks = 0;

        Assert.Throws<InvalidOperationException>(() => Scheduler.Batch(() => _ = new Effect(() =>
        {
            _ = items.Value;
            items.Touch();
        })));

        // About one walk per turn; the old guard allowed about 50,000.
        Assert.InRange(walks, 1_000, 2_100);

        items.Value = [1, 2, 3];
        Assert.Equal(3, Dom.QueryAll("li").Count);
    }

    [Fact]
    public async Task A_cycle_in_a_server_render_goes_to_its_boundary_and_the_next_render_is_clean()
    {
        var guard = TimeSpan.FromSeconds(30);
        var options = new ServerRenderOptions { Timeout = guard };

        var stopped = await ServerRenderer.RenderIsolatedAsync(() => new Lambda(() => Div(ErrorBoundary(() => Div(new Lambda(() =>
        {
            var n = new Signal<int>(0);
            _ = new Effect(() => n.Value = n.Value + 1);
            return P("looping");
        })), Fallback))), options).WaitAsync(guard);

        Assert.Contains("<p class=\"error\">" + Cycle, stopped.Html);
        Assert.DoesNotContain("looping", stopped.Html);

        var clean = await ServerRenderer.RenderIsolatedAsync(() => new Lambda(() => P("ok")), options).WaitAsync(guard);
        Assert.Equal("<p>ok</p>", clean.Html);
    }
}
