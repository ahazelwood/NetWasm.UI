using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary>
/// An effect cleanup whose error the handler rethrows (an <see cref="App.OnError"/> that throws) must not keep the
/// effect's other cleanups from running, a disposed effect alive, or a re-run from happening.
/// </summary>
public class EffectCleanupErrorTests : RendererTest
{
    public EffectCleanupErrorTests() => App.OnError = ex => throw ex;

    public override void Dispose()
    {
        App.OnError = null;
        base.Dispose();
    }

    [Fact]
    public void Disposing_runs_every_cleanup_stops_the_effect_and_throws_the_first_error()
    {
        var log = new List<string>();
        var first = new InvalidOperationException("first");
        var count = new Signal<int>(0);
        var runs = 0;
        var effect = new Effect(() =>
        {
            _ = count.Value;
            runs++;
            OnCleanup(() => log.Add("a"));
            OnCleanup(() => { log.Add("b"); throw new InvalidOperationException("second"); });
            OnCleanup(() => { log.Add("c"); throw first; });
        });

        Assert.Same(first, Assert.Throws<InvalidOperationException>(effect.Dispose));

        Assert.Equal(["c", "b", "a"], log);
        count.Value = 1;
        Assert.Equal(1, runs);
        effect.Dispose();
        Assert.Equal(["c", "b", "a"], log);
    }

    [Fact]
    public void A_scope_stops_an_effect_whose_cleanup_throws_and_the_effects_before_it()
    {
        var count = new Signal<int>(0);
        var runs = new int[2];
        var scope = new Scope((Scope?)null);
        scope.Run(() =>
        {
            _ = new Effect(() => { _ = count.Value; runs[0]++; });
            _ = new Effect(() =>
            {
                _ = count.Value;
                runs[1]++;
                OnCleanup(() => throw new InvalidOperationException("cleanup"));
            });
        });

        Assert.Throws<InvalidOperationException>(scope.Dispose);

        count.Value = 1;
        Assert.Equal([1, 1], runs);
    }

    [Fact]
    public void A_re_run_runs_every_cleanup_and_the_effect_and_then_throws_the_first_error()
    {
        var log = new List<string>();
        var first = new InvalidOperationException("first");
        var count = new Signal<int>(0);
        using var effect = new Effect(() =>
        {
            var value = count.Value;
            log.Add("run " + value);
            if (value == 0)
            {
                OnCleanup(() => { log.Add("a"); throw new InvalidOperationException("second"); });
                OnCleanup(() => { log.Add("b"); throw first; });
            }
        });

        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => count.Value = 1));

        Assert.Equal(["run 0", "b", "a", "run 1"], log);
        // It read its signal again, so it still follows it.
        count.Value = 2;
        Assert.Equal(["run 0", "b", "a", "run 1", "run 2"], log);
    }

    [Fact]
    public void A_cleanup_error_wins_over_an_error_of_the_run_after_it()
    {
        var cleanup = new InvalidOperationException("cleanup");
        var count = new Signal<int>(0);
        var runs = 0;
        using var effect = new Effect(() =>
        {
            runs++;
            if (count.Value == 1)
            {
                throw new InvalidOperationException("run");
            }

            if (count.Value == 0)
            {
                OnCleanup(() => throw cleanup);
            }
        });

        Assert.Same(cleanup, Assert.Throws<InvalidOperationException>(() => count.Value = 1));

        Assert.Equal(2, runs);
        // Nothing the failed run left behind is still current: the next one works as usual.
        Assert.Null(Tracker.Current);
        count.Value = 2;
        Assert.Equal(3, runs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_effect_that_a_cleanup_of_its_own_disposes_does_not_run_again(bool throws)
    {
        var count = new Signal<int>(0);
        var runs = 0;
        Effect? effect = null;
        effect = new Effect(() =>
        {
            _ = count.Value;
            runs++;
            OnCleanup(() =>
            {
                effect!.Dispose();
                if (throws)
                {
                    throw new InvalidOperationException("cleanup");
                }
            });
        });

        var error = Record.Exception(() => count.Value = 1);

        Assert.Equal(throws ? "cleanup" : null, error?.Message);
        count.Value = 2;
        Assert.Equal(1, runs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_cycle_guard_stops_an_effect_whose_cleanup_throws_and_reports_the_cycle(bool rethrown)
    {
        // The last run before the guard stops the effect (see CycleGuardTests): only its cleanups run in the guard.
        const int lastRun = 1_009;
        var reported = new List<string>();
        App.OnError = ex =>
        {
            reported.Add(ex.Message);
            if (rethrown)
            {
                throw ex;
            }
        };
        var log = new List<string>();
        var n = new Signal<int>(0);
        var other = new Signal<int>(0);
        var runs = 0;
        var otherRuns = 0;
        var scope = new Scope((Scope?)null);

        var error = Record.Exception(() => Scheduler.Batch(() => scope.Run(() =>
        {
            OnCleanup(() => log.Add("before"));
            _ = new Effect(() =>
            {
                _ = other.Value;
                otherRuns++;
                OnCleanup(() => log.Add("other"));
            });
            _ = new Effect(() =>
            {
                var run = ++runs;
                OnCleanup(() =>
                {
                    if (run == lastRun)
                    {
                        log.Add("first");
                    }
                });
                OnCleanup(() =>
                {
                    if (run == lastRun)
                    {
                        log.Add("second");
                        throw new InvalidOperationException("cleanup");
                    }
                });
                n.Value = n.Value + 1;
            });
            OnCleanup(() => log.Add("after"));
        })));

        // Both errors are reported, and the cycle, which the cleanup only follows from, is the one thrown.
        Assert.Equal(2, reported.Count);
        Assert.Equal("cleanup", reported[0]);
        Assert.StartsWith("Reactive update cycle detected:", reported[1]);
        Assert.Equal(rethrown ? reported[1] : null, error?.Message);
        Assert.Equal(["second", "first"], log);

        // The effect is stopped, the one beside it is not.
        n.Value = -1;
        Assert.Equal(lastRun, runs);
        other.Value = 1;
        Assert.Equal(2, otherRuns);

        // What else the scope owns is still disposed with it, and the stopped effect's cleanups do not run again.
        log.Clear();
        scope.Dispose();
        Assert.Equal(["after", "other", "before"], log);
    }
}
