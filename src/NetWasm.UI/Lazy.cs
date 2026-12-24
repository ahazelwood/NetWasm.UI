using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
#if NETWASM
using NetWasm.Splitting;
#endif

namespace NetWasm.UI;

/// <summary>
/// Content whose code a build with NetWasm code splitting (<c>NetWasmCodeSplitting</c>) moves into a piece of its own,
/// <c>&lt;App&gt;.&lt;piece&gt;.lazy.wasm</c>, which the browser fetches the first time the content is shown. Made by
/// <see cref="Html.Lazy"/>. Without code splitting, the content is built at once and the fallback never is.
/// </summary>
/// <remarks>
/// Like <see cref="Suspense"/>, it controls a region of its parent, so it can't be a component's or a route page's only
/// node: put it in an element, or use <see cref="Html.LazyPage"/> for a route. A failed load goes to the nearest
/// <see cref="ErrorBoundary"/>, whose <see cref="BoundaryError.Reset"/> loads the piece again.
/// </remarks>
public sealed class Lazy : Fragment
{
    private readonly string piece;
    private readonly Func<Node> body;
    private Func<Node>? fallback;

    internal Lazy(string piece, Func<Node> body)
    {
        this.piece = LazyLoading.CheckName(piece);
        this.body = body ?? throw new ArgumentNullException(nameof(body));
    }

    /// <summary>
    /// Runs <paramref name="build"/>, for code generated from a template's <c>&lt;Lazy&gt;</c>. Not meant to be called
    /// by hand. The generated body of the lazy view captures the parameter, so C# makes its delegate at the call. A body
    /// that captured only the variables of a template scope further out (an <c>@foreach</c> item, say) would have its
    /// delegate cached in that scope's closure, a shape code splitting does not cut. It's here rather than in
    /// <see cref="TemplateRuntime"/> so that only apps with lazy views reach it.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static T TemplateScope<T>(Func<int, T> build) => build(0);

    /// <summary>
    /// Shown while the piece loads. Never built when the piece is already loaded, or when the build doesn't split.
    /// A method group works here (<c>.Fallback(Spinner)</c>), which it doesn't as an argument of the call that names the piece.
    /// </summary>
    public Lazy Fallback(Func<Node> fallback)
    {
        this.fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        return this;
    }

    protected override void Apply(Element parent)
    {
        var owner = Scope.Current;
        var anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);

        var load = LazyLoading.Preload(piece);
        if (load.Status == TaskStatus.RanToCompletion)
        {
            Build(owner, anchor);
            return;
        }

        Scope? fallbackScope = null;
        Node? fallbackNode = null;
        if (fallback is not null)
        {
            fallbackScope = new Scope(owner);
            fallbackNode = fallbackScope.Run(fallback);
            Renderer.InsertBefore(anchor.Id, fallbackNode.Id);
        }

        // Runs where the load completes, as an await does in the browser, which has one thread and nothing to post to.
        _ = load.ContinueWith(
            done => Loaded(done, owner, anchor, fallbackScope, fallbackNode),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void Loaded(Task load, Scope? owner, Anchor anchor, Scope? fallbackScope, Node? fallbackNode)
    {
        // Gone before the piece arrived (navigated away): the owner disposed the anchor and the fallback.
        if (owner is { IsDisposed: true })
        {
            return;
        }

        var error = load.Exception is { } failed ? failed.InnerException ?? failed : null;
        ExceptionDispatchInfo? cleanupError = null;
        try
        {
            Scheduler.Batch(() =>
            {
                fallbackNode?.Remove();
                cleanupError = fallbackScope?.DisposeAll();
                if (error is not null)
                {
                    ErrorHandling.Report(error, owner);
                }
                else
                {
                    try
                    {
                        Build(owner, anchor);
                    }
                    catch (Exception ex)
                    {
                        ErrorHandling.Report(ex, owner);
                    }
                }
            });
        }
        catch (Exception unhandled)
        {
            // No ErrorBoundary or App.OnError took it, so the batch rethrew it once flushed. Here it would only fault a
            // task nobody awaits.
            ErrorHandling.Unobserved(unhandled);
        }

        // On its own rather than thrown in the batch, where an error of the piece would take its place.
        if (cleanupError is not null)
        {
            ErrorHandling.Unobserved(cleanupError.SourceException);
        }
    }

    private void Build(Scope? owner, Anchor anchor)
    {
        var scope = new Scope(owner);
        var node = scope.Run(Run);
        Renderer.InsertBefore(anchor.Id, node.Id);
    }

    // The piece is loaded (or the build doesn't split), so LoadAsync runs the body at once, in the scope Build set up.
    private Node Run() => LazyLoading.Run(piece, body);
}

/// <summary>
/// A route page whose code a build with code splitting moves into a piece of its own. Made by
/// <see cref="Html.LazyPage"/>; pass it as a route's page, where it converts to <see cref="Func{RouteParams, Node}"/>.
/// The page renders into a <c>&lt;div&gt;</c> of its own.
/// </summary>
public sealed class LazyPage
{
    private readonly string piece;
    private readonly Func<RouteParams, Node> body;
    private Func<Node>? fallback;

    internal LazyPage(string piece, Func<RouteParams, Node> body)
    {
        this.piece = LazyLoading.CheckName(piece);
        this.body = body ?? throw new ArgumentNullException(nameof(body));
    }

    /// <summary>Shown while the piece loads. See <see cref="Lazy.Fallback"/>.</summary>
    public LazyPage Fallback(Func<Node> fallback)
    {
        this.fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        return this;
    }

    /// <summary>The page builder for a route: <c>Route("/reports", LazyPage("reports", p =&gt; ...))</c>.</summary>
    public static implicit operator Func<RouteParams, Node>(LazyPage page) => page.Render;

    private Node Render(RouteParams parameters)
    {
        // The body runs only through LoadAsync, once the piece is loaded (see LazyLoading.Run).
        var content = new Lazy(piece, () => body(parameters));
        if (fallback is not null)
        {
            content.Fallback(fallback);
        }

        return new Element("div", content);
    }
}

/// <summary>Loading pieces for <see cref="Lazy"/> and <see cref="LazyPage"/>.</summary>
internal static class LazyLoading
{
#if !NETWASM
    /// <summary>Tests: stands in for the host's loader, to run the split code path off the browser. Null: load at once.</summary>
    internal static Func<string, Task>? Loader;
#endif

    /// <summary>
    /// Gives <paramref name="piece"/> back if it follows the rule code splitting has for a piece's name, which names its
    /// file: 1 to 64 lowercase letters, digits and hyphens, not starting with a hyphen. The host only loads names its
    /// verified manifest lists, so this isn't what keeps a bad name out; it makes a name no build could split fail the
    /// same way with or without splitting, rather than only in a split build, once the host can't find the piece.
    /// </summary>
    internal static string CheckName(string piece)
    {
        if (piece is null)
        {
            throw new ArgumentNullException(nameof(piece));
        }

        var valid = piece.Length is > 0 and <= 64 && piece[0] != '-';
        for (var i = 0; valid && i < piece.Length; i++)
        {
            var c = piece[i];
            valid = c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-';
        }

        if (!valid)
        {
            throw new ArgumentException(
                "A lazily loaded piece's name is 1 to 64 lowercase letters, digits and hyphens, starting with a letter or digit: '" +
                piece + "'.",
                nameof(piece));
        }

        return piece;
    }

    /// <summary>Loads <paramref name="piece"/>; complete at once when it's loaded or the build doesn't split.</summary>
    internal static Task Preload(string piece)
    {
#if NETWASM
        return LazyModule.PreloadAsync(piece);
#else
        return Loader is { } loader ? loader(piece) : Task.CompletedTask;
#endif
    }

    /// <summary>Runs <paramref name="body"/> once <paramref name="piece"/> is loaded: at once, in the caller's scope.</summary>
    internal static Node Run(string piece, Func<Node> body)
    {
#if NETWASM
        // A [LazyLoadForwarder] may run its body only through LoadAsync. The piece is loaded, so it completes at once.
        var task = LazyModule.LoadAsync(piece, body);
        if (!task.IsCompleted)
        {
            throw new InvalidOperationException("Lazily loaded piece '" + piece + "' is not loaded.");
        }

        return task.GetAwaiter().GetResult();
#else
        return body();
#endif
    }

    /// <summary>Starts loading <paramref name="piece"/> and ignores a failure: the view that needs it loads it again.</summary>
    internal static void PreloadQuietly(string piece) =>
        // A failed load leaves the piece unloaded; opening the view tries again and reports the error there.
        _ = Preload(piece).ContinueWith(
            static done => _ = done.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
}

/// <summary>
/// Preloads a piece the first time the pointer moves over the element it's in, or the element gets focus.
/// </summary>
internal sealed class LazyPreloadOn : Fragment
{
    private readonly string piece;

    internal LazyPreloadOn(string piece) => this.piece = LazyLoading.CheckName(piece);

    protected override void Apply(Element parent)
    {
        // One try per element. The loader shares a load in flight but keeps no failure, so a piece that keeps failing
        // would be fetched again on every hover and focus. Opening the view still loads it, and reports the error.
        var tried = false;
        void Preload()
        {
            if (!tried)
            {
                tried = true;
                LazyLoading.PreloadQuietly(piece);
            }
        }

        IContent hover = new Listener("pointerenter", Preload);
        IContent focus = new Listener("focusin", Preload);
        hover.ApplyTo(parent);
        focus.ApplyTo(parent);
    }
}
