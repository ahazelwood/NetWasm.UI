using NetWasm.UI.Reactive;

namespace NetWasm.UI.Tests;

/// <summary><c>Peek()</c> on <see cref="Computed{T}"/> and on any <see cref="IReadOnlySignal{T}"/>: an untracked read.</summary>
public class PeekTests : IDisposable
{
    public PeekTests() => Scheduler.Reset();
    public void Dispose() => Scheduler.Reset();

    /// <summary>Implements only <see cref="IReadOnlySignal{T}.Value"/>, so <c>Peek()</c> is the interface's default.</summary>
    private sealed class Wrapped<T>(Signal<T> inner) : IReadOnlySignal<T>
    {
        public T Value => inner.Value;
    }

    [Fact]
    public void Effect_peeking_a_computed_does_not_rerun_when_it_changes()
    {
        var count = new Signal<int>(1);
        var trigger = new Signal<int>(0);
        var doubled = new Computed<int>(() => count.Value * 2);
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(trigger.Value.ToString() + "/" + doubled.Peek().ToString()));

        count.Value = 5;
        Assert.Equal(new[] { "0/2" }, seen);

        trigger.Value = 1;
        Assert.Equal(new[] { "0/2", "1/10" }, seen);
    }

    [Fact]
    public void Computed_peek_brings_a_stale_value_up_to_date()
    {
        var count = new Signal<int>(1);
        var runs = 0;
        var doubled = new Computed<int>(() =>
        {
            runs++;
            return count.Value * 2;
        });

        Assert.Equal(2, doubled.Peek());
        count.Value = 4;
        Assert.Equal(8, doubled.Peek());
        Assert.Equal(8, doubled.Peek());
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Computed_peek_still_notifies_the_computeds_own_readers()
    {
        var count = new Signal<int>(1);
        var doubled = new Computed<int>(() => count.Value * 2);
        var seen = new List<int>();
        _ = new Effect(() => seen.Add(doubled.Value));

        count.Value = 2;
        Assert.Equal(4, doubled.Peek());
        Scheduler.Flush();

        Assert.Equal(new[] { 2, 4 }, seen);
    }

    [Fact]
    public void Computed_that_peeks_another_does_not_recompute_when_it_changes()
    {
        var a = new Signal<int>(1);
        var b = new Signal<int>(10);
        var bPlusOne = new Computed<int>(() => b.Value + 1);
        var runs = 0;
        var sum = new Computed<int>(() =>
        {
            runs++;
            return a.Value + bPlusOne.Peek();
        });

        Assert.Equal(12, sum.Value);
        b.Value = 20;
        Assert.Equal(12, sum.Value);
        Assert.Equal(1, runs);

        a.Value = 2;
        Assert.Equal(23, sum.Value);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Peek_through_the_interface_is_untracked_for_signals_and_computeds()
    {
        var count = new Signal<int>(1);
        var trigger = new Signal<int>(0);
        IReadOnlySignal<int> asSignal = count;
        IReadOnlySignal<int> asComputed = new Computed<int>(() => count.Value + 100);
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(trigger.Value.ToString() + "/" + asSignal.Peek().ToString() + "/" + asComputed.Peek().ToString()));

        count.Value = 2;
        Assert.Equal(new[] { "0/1/101" }, seen);

        trigger.Value = 1;
        Assert.Equal(new[] { "0/1/101", "1/2/102" }, seen);
    }

    [Fact]
    public void Default_peek_on_an_app_implementation_reads_untracked()
    {
        var count = new Signal<string>("a");
        var trigger = new Signal<int>(0);
        IReadOnlySignal<string> wrapped = new Wrapped<string>(count);
        var seen = new List<string>();
        _ = new Effect(() => seen.Add(trigger.Value.ToString() + wrapped.Peek()));

        count.Value = "b";
        Assert.Equal(new[] { "0a" }, seen);

        trigger.Value = 1;
        Assert.Equal(new[] { "0a", "1b" }, seen);
    }

    [Fact]
    public void Default_peek_restores_tracking_for_reads_after_it()
    {
        var peeked = new Signal<int>(0);
        var tracked = new Signal<int>(0);
        IReadOnlySignal<int> wrapped = new Wrapped<int>(peeked);
        var runs = 0;
        _ = new Effect(() =>
        {
            runs++;
            _ = wrapped.Peek();
            _ = tracked.Value;
        });

        peeked.Value = 1;
        Assert.Equal(1, runs);

        tracked.Value = 1;
        Assert.Equal(2, runs);
    }
}
