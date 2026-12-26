using System;
using System.Runtime.ExceptionServices;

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

    private static Exception? undoError
    {
        get => RenderState.Current.UndoError;
        set => RenderState.Current.UndoError = value;
    }

    internal static bool Undoing
    {
        get => RenderState.Current.Undoing;
        set => RenderState.Current.Undoing = value;
    }

    internal static Action<Exception>? Global
    {
        get => RenderState.Current.GlobalErrorHandler;
        set => RenderState.Current.GlobalErrorHandler = value;
    }
#else
    private static Exception? pending;

    // The first unhandled error of a cleanup that ran while Undoing: thrown only when no other error is.
    private static Exception? undoError;

    /// <summary>
    /// True while what a failed render built is cleaned up. The render's error is still on its way here, and a boundary
    /// or the caller gets only the first one, so a cleanup's error must not take its place: it goes to
    /// <see cref="App.OnError"/>, or is thrown after the update when nothing else is.
    /// </summary>
    internal static bool Undoing;

    internal static Action<Exception>? Global;
#endif

    internal static void Report(Exception error, Scope? owner)
    {
        for (var s = Undoing ? null : owner; s is not null; s = s.Parent)
        {
            // Content that is put aside, with no boundary of its own: it can't be trusted any more, so it goes. The
            // boundary around it holds the content shown now, which did nothing wrong.
            if (KeptHooks.InUse is not null && s is { Paused: true, IsDisposed: false })
            {
                KeptContent.Of(s)!.Goes = true;
                break;
            }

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

        if (Undoing)
        {
            undoError ??= error;
        }
        else
        {
            pending ??= error;
        }
    }

    /// <summary>
    /// Disposes what a render that threw had built: see <see cref="Undoing"/>. An error that comes out of it was rethrown
    /// by <see cref="App.OnError"/>, which has had it, and goes no further: the render's is on its way out.
    /// </summary>
    internal static void Undo(IDisposable? owned)
    {
        var previous = Undoing;
        Undoing = true;
        try
        {
            owned?.Dispose();
        }
        catch (Exception)
        {
        }

        // No finally, as nothing gets past the catch: it would only add code to every app with a list.
        Undoing = previous;
    }

    /// <summary>
    /// Keeps an error that escaped part of an update, as one nothing handled is kept: the update still reaches the host,
    /// then the first one is thrown. Mostly one that <see cref="App.OnError"/> rethrew.
    /// </summary>
    internal static void Escaped(Exception error) => pending ??= error;

    /// <summary>Rethrows the first unhandled error, if any. Called when the outermost flush is done.</summary>
    internal static void ThrowPending()
    {
        var error = pending ?? undoError;
        if (error is not null)
        {
            pending = null;
            undoError = null;

            // Keeps the trace of where it was thrown.
            ExceptionDispatchInfo.Capture(error).Throw();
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
        undoError = null;
        Undoing = false;
        Global = null;
    }
}
