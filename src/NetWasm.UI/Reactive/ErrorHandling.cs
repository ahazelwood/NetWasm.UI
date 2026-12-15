using System;

namespace NetWasm.UI.Reactive;

/// <summary>
/// Routes exceptions from effects, event handlers and lifecycle callbacks to the nearest
/// <see cref="ErrorBoundary"/> (by walking the owner scope chain), then to <see cref="App.OnError"/>.
/// Unhandled errors are rethrown once the current update has been flushed to the host,
/// so the DOM stays consistent and the error still surfaces in the browser console.
/// </summary>
internal static class ErrorHandling
{
#if NWUI_ISOLATED
    // Per server render (see RenderState).
    private static Exception? pending
    {
        get => RenderState.Current.PendingError;
        set => RenderState.Current.PendingError = value;
    }

    internal static Action<Exception>? Global
    {
        get => RenderState.Current.GlobalErrorHandler;
        set => RenderState.Current.GlobalErrorHandler = value;
    }
#else
    private static Exception? pending;

    internal static Action<Exception>? Global;
#endif

    internal static void Report(Exception error, Scope? owner)
    {
        for (var s = owner; s is not null; s = s.Parent)
        {
            if (s.ErrorHandler is { } handler && !s.IsDisposed)
            {
                handler(error);
                return;
            }
        }

        if (Global is { } global)
        {
            global(error);
            return;
        }

        pending ??= error;
    }

    /// <summary>Rethrows the first unhandled error, if any. Called when the outermost flush is done.</summary>
    internal static void ThrowPending()
    {
        var error = pending;
        if (error is not null)
        {
            pending = null;
            throw error;
        }
    }

    /// <summary>
    /// Writes an error that nothing handled and nothing can rethrow, such as one from an async <c>@bind:after</c> that
    /// fails after its handler has returned, to the console (standard error, which the browser shows as an error).
    /// One line, with the type and message of each inner exception: the browser shows each line as its own error, and
    /// a stack trace there names only numbered methods.
    /// </summary>
    internal static void Unobserved(Exception error)
    {
        var text = "Unhandled exception: " + error.GetType().FullName + ": " + error.Message;
        for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
        {
            text += " ---> " + inner.GetType().FullName + ": " + inner.Message;
        }

        Console.Error.WriteLine(text);
    }

    internal static void Reset()
    {
        pending = null;
        Global = null;
    }
}
