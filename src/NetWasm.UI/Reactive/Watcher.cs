using System;
using System.Collections.Generic;

namespace NetWasm.UI.Reactive;

/// <summary>
/// The effect behind <c>Html.Watch</c>: follows one value and calls a handler when it differs, not on the first run.
/// </summary>
internal sealed class Watcher<T> : Effect
{
    // A Computed, so that the effect runs again only when the value differs, by the rule every derived value has.
    private readonly Computed<T> source;
    private readonly Action<T, T> changed;
    private T last = default!;
    private bool started;

    internal Watcher(Func<T> value, Action<T, T> changed)
    {
        source = new Computed<T>(value);
        this.changed = changed;
        Run();
    }

    private protected override void Execute()
    {
        var before = last;
        var now = last = source.Value;
        if (!started)
        {
            started = true;
            return;
        }

        // After a getter that threw, the source runs its readers for any value, also the one from before.
        if (EqualityComparer<T>.Default.Equals(before, now))
        {
            return;
        }

        // Its own method: the closure would otherwise be allocated on the first run too, which calls nothing.
        Call(now, before);
    }

    // As an event handler runs: what it reads is not followed, Use, Inject and After work, and an error goes to the
    // nearest boundary and leaves the watch working.
    private void Call(T now, T before) => Lifecycle.Invoke(() => changed(now, before), Owner);

    public override void Dispose()
    {
        base.Dispose();
        source.Dispose();
    }
}
