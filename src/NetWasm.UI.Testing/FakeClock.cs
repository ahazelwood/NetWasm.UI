namespace NetWasm.UI.Testing;

/// <summary>
/// A manual clock for <c>Html.After</c> and <c>Html.SetInterval</c>: timers fire only in <see cref="Advance"/>. Like
/// the real one, a timer waits at least 1 ms.
/// </summary>
internal sealed class FakeClock
{
    private readonly List<(long Due, long Seq, Action Callback)> pending = new();
    private long seq;

    public long Now { get; private set; }

    /// <summary>Timers scheduled and not yet run (including cancelled ones, which do nothing when they come due).</summary>
    public int Pending => pending.Count;

    public void Schedule(int milliseconds, Action callback) => pending.Add((Now + Math.Max(milliseconds, 1), seq++, callback));

    /// <summary>Moves time forward, running each timer that falls due, in order (timers they start may run too).</summary>
    public void Advance(int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        var end = Now + milliseconds;
        while (true)
        {
            var next = -1;
            for (var i = 0; i < pending.Count; i++)
            {
                var p = pending[i];
                if (p.Due <= end && (next < 0 || p.Due < pending[next].Due || (p.Due == pending[next].Due && p.Seq < pending[next].Seq)))
                {
                    next = i;
                }
            }

            if (next < 0)
            {
                break;
            }

            var timer = pending[next];
            pending.RemoveAt(next);
            Now = timer.Due;
            timer.Callback();
        }

        Now = end;
    }
}
