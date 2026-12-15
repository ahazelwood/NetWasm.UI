using System.Collections.Generic;

namespace NetWasm.UI.Reactive;

/// <summary>A readable reactive value.</summary>
public interface IReadOnlySignal<out T>
{
    T Value { get; }

    /// <summary>
    /// Reads the value without registering a dependency, so an <see cref="Effect"/> or <see cref="Computed{T}"/>
    /// that peeks doesn't re-run when it changes. The default reads <see cref="Value"/> untracked.
    /// </summary>
    T Peek() => Tracker.Untracked(() => Value);
}

/// <summary>A mutable reactive value. Reads inside an <see cref="Effect"/> or <see cref="Computed{T}"/> register a dependency.</summary>
public sealed class Signal<T> : IReadOnlySignal<T>
{
    private readonly SourceNode observers = new();
    private readonly IEqualityComparer<T> comparer;
    private T value;
#if NWUI_ISOLATED
    // The server render this signal belongs to: the one it was created or first used in (see RenderState.Token).
    // Another render using it throws, so a signal in a static field cannot carry one request's state into another.
    private RenderToken? owner;
#endif

    public Signal(T initial, IEqualityComparer<T>? comparer = null)
    {
        value = initial;
        this.comparer = comparer ?? EqualityComparer<T>.Default;
#if NWUI_ISOLATED
        owner = RenderState.CurrentToken;
#endif
        DevState.Tracker?.Invoke(this);
    }

    public T Value
    {
        get
        {
#if NWUI_ISOLATED
            CheckOwner();
#endif
            observers.Track();
            return value;
        }
        set
        {
#if NWUI_ISOLATED
            CheckOwner();
#endif
            if (comparer.Equals(value, this.value))
            {
                return;
            }

            this.value = value;
            Notify();
        }
    }

    /// <summary>Reads the value without registering a dependency.</summary>
    public T Peek()
    {
#if NWUI_ISOLATED
        CheckOwner();
#endif
        return value;
    }

    public void Update(System.Func<T, T> updater)
    {
#if NWUI_ISOLATED
        CheckOwner();
#endif
        Value = updater(value);
    }

    /// <summary>Forces dependents to re-run even if the value compares equal (useful for mutated collections).</summary>
    public void Touch()
    {
#if NWUI_ISOLATED
        CheckOwner();
#endif
        Notify();
    }

#if NWUI_ISOLATED
    private void CheckOwner()
    {
        var token = RenderState.CurrentToken;
        if (token is not null && owner != token)
        {
            Bind(token);
        }
    }

    private void Bind(RenderToken token)
    {
        var existing = System.Threading.Interlocked.CompareExchange(ref owner, token, null);
        if (existing is not null && existing != token)
        {
            throw RenderState.CrossRender();
        }
    }
#endif

    private void Notify()
    {
        Scheduler.BeginBatch();
        try
        {
            observers.Notify();
        }
        finally
        {
            Scheduler.EndBatch();
        }
    }

    /// <summary>The current value, formatted with the invariant culture. Tracked, so <c>@count</c> in a template stays reactive.</summary>
    public override string ToString() => TemplateRuntime.Str(Value) ?? string.Empty;
}
