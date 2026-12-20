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
    /// Reports an error that nothing handled and nothing can rethrow, such as one from an async <c>@bind:after</c> that
    /// fails after its handler has returned. In a server render whose host gave it a sink (NwUi.AspNetCore logs it with
    /// the app's <c>ILogger</c>), it goes there. Otherwise it goes to standard error, which the browser shows as an
    /// error: one line with the type and message of each inner exception, because the browser shows each line as its
    /// own error and a stack trace there names only numbered methods. On .NET the whole exception follows when it has
    /// a stack trace, since there the trace names the methods that failed.
    /// </summary>
    internal static void Unobserved(Exception error)
    {
#if NWUI_ISOLATED
        // InRender first: Current throws for code a render started outside its context.
        if (RenderState.InRender && RenderState.Current is { UnobservedError: { } sink, UnobservedErrorTarget: { } target })
        {
            sink(target, error);
            return;
        }
#endif
        var text = "Unhandled exception: " + error.GetType().FullName + ": " + error.Message;
        for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
        {
            text += " ---> " + inner.GetType().FullName + ": " + inner.Message;
        }
#if NWUI_ISOLATED
        if (HasStackTrace(error))
        {
            text += Environment.NewLine + error;
        }
#endif

        Console.Error.WriteLine(text);
    }

#if NWUI_ISOLATED
    // An exception set on a task without being thrown has no trace: then the line above says all there is.
    private static bool HasStackTrace(Exception error)
    {
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            if (e.StackTrace is not null)
            {
                return true;
            }
        }

        return false;
    }
#endif

    internal static void Reset()
    {
        pending = null;
        Global = null;
    }
}
