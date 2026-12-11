using System;
using System.Threading.Tasks;
using NetWasm.UI.Forms;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// A value that can be read and written: a getter and a setter. Binders such as <see cref="Binding.Bind(Model{string}, BindOptions?)"/>
/// take one, so a control can bind to a signal, a form field, a <c>[Reactive]</c> property or any other writable place.
/// A <see cref="Signal{T}"/> or <see cref="Field{T}"/> converts to it implicitly.
/// </summary>
/// <example>
/// <code>
/// Input(Spread(Bind(new Model&lt;string&gt;(() => person.Name, v => person.Name = v))))
/// Input(Spread(Bind(name.Modify(new ModelModifier&lt;string&gt;(v => v.Trim())))))
/// </code>
/// </example>
public readonly struct Model<T>
{
    private readonly Func<T> get;
    private readonly Action<T> set;

    /// <summary>A model that reads with <paramref name="get"/> and writes with <paramref name="set"/>.</summary>
    public Model(Func<T> get, Action<T> set)
    {
        this.get = get ?? throw new ArgumentNullException(nameof(get));
        this.set = set ?? throw new ArgumentNullException(nameof(set));
        Field = null;
    }

    private Model(Func<T> get, Action<T> set, FormField? field)
    {
        this.get = get;
        this.set = set;
        Field = field;
    }

    /// <summary>
    /// The current value. Reading it inside an effect registers whatever the getter reads. Throws
    /// <see cref="InvalidOperationException"/> on <c>default(Model&lt;T&gt;)</c>, which reads and writes nothing.
    /// </summary>
    public T Value
    {
        get => (get ?? throw Empty())();
        set => (set ?? throw Empty())(value);
    }

    private static InvalidOperationException Empty() =>
        new($"This Model<{typeof(T).Name}> is empty (default): make one from a Signal<T> or a Field<T>, or with new Model<T>(get, set).");

    /// <summary>The form field behind this model, if it came from a <see cref="Field{T}"/>; binders add its attributes.</summary>
    internal FormField? Field { get; }

    public static implicit operator Model<T>(Signal<T> signal)
    {
        if (signal is null)
        {
            throw new ArgumentNullException(nameof(signal));
        }

        return new Model<T>(() => signal.Value, v => signal.Value = v, null);
    }

    public static implicit operator Model<T>(Field<T> field)
    {
        if (field is null)
        {
            throw new ArgumentNullException(nameof(field));
        }

        return new Model<T>(() => field.Value, v => field.Value = v, field);
    }

    /// <summary>
    /// A model of another type over this one: reads convert with <paramref name="to"/>, writes convert back with
    /// <paramref name="from"/>. A form field behind this model stays attached.
    /// </summary>
    public Model<TOut> Map<TOut>(Func<T, TOut> to, Func<TOut, T> from)
    {
        if (to is null)
        {
            throw new ArgumentNullException(nameof(to));
        }

        if (from is null)
        {
            throw new ArgumentNullException(nameof(from));
        }

        var inner = this;
        return new Model<TOut>(() => to(inner.Value), v => inner.Value = from(v), Field);
    }

    /// <summary>
    /// This model with value modifiers applied. A written value passes through each modifier's <c>toModel</c> in the
    /// order given; a read value passes through each <c>toElement</c> in reverse order, so format and parse pairs nest.
    /// </summary>
    public Model<T> Modify(params ModelModifier<T>[] modifiers)
    {
        if (modifiers is null)
        {
            throw new ArgumentNullException(nameof(modifiers));
        }

        if (modifiers.Length == 0)
        {
            return this;
        }

        var inner = this;
        var chain = (ModelModifier<T>[])modifiers.Clone();
        return new Model<T>(
            () =>
            {
                var value = inner.Value;
                for (var i = chain.Length - 1; i >= 0; i--)
                {
                    if (chain[i].ToElement is { } toElement)
                    {
                        value = toElement(value);
                    }
                }

                return value;
            },
            value =>
            {
                for (var i = 0; i < chain.Length; i++)
                {
                    value = chain[i].ToModel(value);
                }

                inner.Value = value;
            },
            Field);
    }
}

/// <summary>
/// Changes a value on its way into a <see cref="Model{T}"/> (<c>toModel</c>) and, optionally, on its way back to the
/// element (<c>toElement</c>). Applied with <see cref="Model{T}.Modify"/>. Any static method returning one can be used
/// as a modifier.
/// </summary>
public sealed class ModelModifier<T>
{
    public ModelModifier(Func<T, T> toModel, Func<T, T>? toElement = null)
    {
        ToModel = toModel ?? throw new ArgumentNullException(nameof(toModel));
        ToElement = toElement;
    }

    internal Func<T, T> ToModel { get; }

    internal Func<T, T>? ToElement { get; }
}

/// <summary>How and when a binder writes its model.</summary>
public sealed class BindOptions
{
    /// <summary>
    /// The DOM event that writes the model: <c>"input"</c> (the default, on every keystroke) or <c>"change"</c> (when
    /// the user commits the value, usually on blur or Enter). Text-like binders only.
    /// </summary>
    public string Event { get; init; } = "input";

    /// <summary>Runs after each write, in the same batch as the write.</summary>
    public Action? After { get; init; }

    /// <summary>
    /// Async work to start after each write, such as saving a draft: started once the write and <see cref="After"/> have
    /// run, in the same batch. The binder doesn't wait for it; if it fails, the exception goes to the nearest
    /// <see cref="ErrorBoundary"/> around the element (or <see cref="App.OnError"/>), like an exception from an event
    /// handler.
    /// </summary>
    public Func<Task>? AfterAsync
    {
        get => afterAsync;
        init
        {
            afterAsync = value;

            // The task-watching code is referenced only from here, so an app that never sets AfterAsync doesn't
            // carry it: NetWasm keeps only the code a program can reach.
            startAsync = value is null ? null : AsyncAfter.Start;
        }
    }

    /// <summary>
    /// For text-like binders: writes once typing has stopped for this many milliseconds, and at once when the value is
    /// committed (on <c>change</c>). 0, the default, writes on every input. Can't be combined with <c>Event = "change"</c>.
    /// </summary>
    public int Debounce
    {
        get => debounce;
        init
        {
            debounce = value;

            // As with AfterAsync: the timer is referenced only when an app sets Debounce, so the timer code isn't
            // in apps that bind without it.
            // A pending write belongs to its element: it is not made once the input is gone.
            Delay = value > 0 ? OneShotTimer.ForElement : null;
        }
    }

    /// <summary>Starts a timer that runs an action after a delay; set only when <see cref="Debounce"/> is.</summary>
    internal Func<int, Action, IDisposable>? Delay { get; private set; }

    private readonly Func<Task>? afterAsync;
    private readonly int debounce;
    private Action<Func<Task>>? startAsync;

    /// <summary>
    /// What a binder runs after each write the user makes: <see cref="After"/>, then <see cref="AfterAsync"/> started.
    /// <c>null</c> when there's nothing to run.
    /// </summary>
    internal Action? Callback()
    {
        var after = After;
        var start = startAsync;
        var work = afterAsync;
        if (start is null || work is null)
        {
            return after;
        }

        return () =>
        {
            after?.Invoke();
            start(work);
        };
    }
}

/// <summary>Runs the <see cref="BindOptions.AfterAsync"/> work of a binding and reports its failure.</summary>
internal static class AsyncAfter
{
    /// <summary>
    /// Starts <paramref name="work"/>. The scope of the handler or timer callback that is running decides where an
    /// exception goes, so it's taken now: by the time the task fails, that handler has returned.
    /// </summary>
    public static void Start(Func<Task> work)
    {
        var owner = Tracker.HandlerOwner ?? Tracker.CurrentOwner;
        Task task;
        try
        {
            task = work();
        }
        catch (Exception ex)
        {
            // Thrown before the first await: report it now, as a synchronous handler's exception is.
            ErrorHandling.Report(ex, owner);
            return;
        }

        if (task is null || task.IsCompleted && !task.IsFaulted)
        {
            return;
        }

        _ = Watch(task, owner);
    }

    // Awaits the task so its exception is observed, then reports it inside a batch, as the renderer does for event
    // handlers, so DOM changes the boundary makes reach the page.
    private static async Task Watch(Task task, Scope? owner)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            try
            {
                Scheduler.Batch(() => ErrorHandling.Report(ex, owner));
            }
            catch (Exception unhandled)
            {
                // No ErrorBoundary or App.OnError took it, so the batch rethrew it once flushed, as it does for a
                // handler. A handler's rethrow reaches the browser; this one would only fault a task nobody awaits.
                ErrorHandling.Unobserved(unhandled);
            }
        }
    }
}
