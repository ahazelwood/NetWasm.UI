using System;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Data;

/// <summary>
/// A write with no arguments, as state a component can bind to: <see cref="Pending"/>, <see cref="Error"/> and
/// <see cref="Result"/> are tracked reads. <see cref="RunAsync"/> catches the failure into <see cref="Error"/> instead
/// of throwing, so a form shows it next to the button. Server Functions generate these: <c>api.CheckoutCommand()</c>.
/// </summary>
/// <remarks>
/// <para>Queries a Server Functions command lists in <c>[Invalidates]</c> load again after it succeeds, through the
/// generated client, whether it runs through a command or a direct call.</para>
/// <para>When a run starts while another is pending, the state follows the latest run.</para>
/// </remarks>
/// <typeparam name="TResult">The result type.</typeparam>
public sealed class Command<TResult>
{
    private readonly Func<CancellationToken, Task<TResult>> execute;
    private readonly CommandState<TResult> state = new();

    /// <summary>Creates a command that runs <paramref name="execute"/>.</summary>
    public Command(Func<CancellationToken, Task<TResult>> execute) => this.execute = execute ?? throw new ArgumentNullException(nameof(execute));

    /// <summary>True while a run is in progress (tracked).</summary>
    public bool Pending => state.Pending;

    /// <summary>The failure of the last run (tracked), or null; with Server Functions a <c>ServerFunctionException</c>.</summary>
    public Exception? Error => state.Error;

    /// <summary>The result of the last successful run (tracked).</summary>
    public TResult? Result => state.Result;

    /// <summary>Runs the command; true when it succeeded. Exceptions go to <see cref="Error"/>.</summary>
    public Task<bool> RunAsync(CancellationToken cancellationToken = default) => state.RunAsync(Start(cancellationToken));

    /// <summary>Clears <see cref="Error"/> and <see cref="Result"/>.</summary>
    public void Reset() => state.Reset();

    private Task<TResult> Start(CancellationToken cancellationToken)
    {
        try
        {
            return execute(cancellationToken);
        }
        catch (Exception ex)
        {
            return Task.FromException<TResult>(ex);
        }
    }
}

/// <summary>
/// A write that takes <typeparamref name="TArgs"/> (a tuple for several arguments), as state a component can bind to;
/// see <see cref="Command{TResult}"/>. Server Functions generate these: <c>api.CreateCommand()</c> then
/// <c>await create.RunAsync(order)</c>.
/// </summary>
/// <typeparam name="TArgs">The arguments.</typeparam>
/// <typeparam name="TResult">The result type.</typeparam>
public sealed class Command<TArgs, TResult>
{
    private readonly Func<TArgs, CancellationToken, Task<TResult>> execute;
    private readonly CommandState<TResult> state = new();

    /// <summary>Creates a command that runs <paramref name="execute"/>.</summary>
    public Command(Func<TArgs, CancellationToken, Task<TResult>> execute) => this.execute = execute ?? throw new ArgumentNullException(nameof(execute));

    /// <summary>True while a run is in progress (tracked).</summary>
    public bool Pending => state.Pending;

    /// <summary>The failure of the last run (tracked), or null; with Server Functions a <c>ServerFunctionException</c>.</summary>
    public Exception? Error => state.Error;

    /// <summary>The result of the last successful run (tracked).</summary>
    public TResult? Result => state.Result;

    /// <summary>Runs the command with <paramref name="args"/>; true when it succeeded. Exceptions go to <see cref="Error"/>.</summary>
    public Task<bool> RunAsync(TArgs args, CancellationToken cancellationToken = default) => state.RunAsync(Start(args, cancellationToken));

    /// <summary>Clears <see cref="Error"/> and <see cref="Result"/>.</summary>
    public void Reset() => state.Reset();

    private Task<TResult> Start(TArgs args, CancellationToken cancellationToken)
    {
        try
        {
            return execute(args, cancellationToken);
        }
        catch (Exception ex)
        {
            return Task.FromException<TResult>(ex);
        }
    }
}

internal sealed class CommandState<TResult>
{
    private readonly Signal<int> version = new(0);
    private int generation;
    private bool pending;
    private Exception? error;
    private TResult? result;

    public bool Pending
    {
        get
        {
            _ = version.Value;
            return pending;
        }
    }

    public Exception? Error
    {
        get
        {
            _ = version.Value;
            return error;
        }
    }

    public TResult? Result
    {
        get
        {
            _ = version.Value;
            return result;
        }
    }

    public async Task<bool> RunAsync(Task<TResult> task)
    {
        var id = ++generation;
        if (!task.IsCompleted)
        {
            pending = true;
            error = null;
            version.Touch();
        }

        try
        {
            var value = await task.ConfigureAwait(true);
            if (id == generation)
            {
                result = value;
                error = null;
                pending = false;
                version.Touch();
            }

            return true;
        }
        catch (Exception ex)
        {
            if (id == generation)
            {
                error = ex;
                pending = false;
                version.Touch();
            }

            return false;
        }
    }

    public void Reset()
    {
        error = null;
        result = default;
        version.Touch();
    }
}
