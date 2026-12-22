using System;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// <see cref="RouterOptions.Focus"/> and <see cref="RouterOptions.Announce"/> for one router. Only the overloads that take
/// <see cref="RouterOptions"/> reach <see cref="Attach"/>, so an app without them keeps none of this code, and the router's
/// own code (its navigations, its disposal) doesn't change at all.
/// </summary>
internal sealed class PageAnnouncer
{
    private readonly Router router;
    private readonly bool focus;
    private readonly bool announce;
    private readonly string target;
    private string? shown;
    private int latest;

    private PageAnnouncer(Router router, RouterOptions options)
    {
        this.router = router;
        focus = options.Focus;
        announce = options.Announce;
        target = options.FocusTarget ?? string.Empty;
    }

    /// <summary>Gives <paramref name="router"/> the features <paramref name="options"/> turns on, if any.</summary>
    internal static void Attach(Router router, RouterOptions options)
    {
        if (!options.Focus && !options.Announce)
        {
            return;
        }

        var announcer = new PageAnnouncer(router, options);

        // Path changes only when a navigation commits, so a refused or redirected navigation never reaches it. Unowned
        // and untracked: attached while something builds (or inside an effect), it must not go with that. The router's
        // path signal holds the effect, so it lives as long as the router; a router that was replaced no longer
        // changes its path, and Run checks it is still the current one.
        var owner = Tracker.CurrentOwner;
        Tracker.CurrentOwner = null;
        try
        {
            Tracker.Untracked(() => new Effect(() => announcer.Changed(router.Path.Value)));
        }
        finally
        {
            Tracker.CurrentOwner = owner;
        }
    }

    private void Changed(string next)
    {
        var act = IsOtherPage(shown, next);
        shown = next;
        if (!act)
        {
            return;
        }

        // After the flush: the new page is built and in the document by then, and the router has set the title.
        var navigation = ++latest;
        void Run()
        {
            // A newer navigation queued its own call (acting on this one too would read the wrong title), or the router
            // was replaced in the meantime.
            if (navigation == latest && Router.Current == router)
            {
                Renderer.AnnouncePage(focus, target, announce);
            }
        }

        if (Scheduler.Updating)
        {
            Scheduler.QueueAfterFlush(Run);
        }
        else
        {
            Run();
        }
    }

    /// <summary>
    /// True when going from <paramref name="shown"/> to <paramref name="next"/> shows another page: never for the first
    /// path (<paramref name="shown"/> null), nor when only the query or <c>#fragment</c> differs, nor for a trailing slash
    /// alone, which route matching ignores too. Compared as written: announcing a page that was kept (<c>/a</c> to
    /// <c>/A</c>) is harmless, missing a new one (<c>/users/bob</c> to <c>/users/Bob</c>) is not.
    /// </summary>
    internal static bool IsOtherPage(string? shown, string next) =>
        shown is not null && !PathPart(shown).SequenceEqual(PathPart(next));

    /// <summary>
    /// The path before any query or fragment, without one trailing slash; the root is <c>/</c>, also when the path is
    /// empty or only a query, as the router reads it.
    /// </summary>
    private static ReadOnlySpan<char> PathPart(string path)
    {
        var part = path.AsSpan();
        var end = part.IndexOfAny('?', '#');
        if (end >= 0)
        {
            part = part.Slice(0, end);
        }

        if (part.Length > 1 && part[part.Length - 1] == '/')
        {
            part = part.Slice(0, part.Length - 1);
        }

        return part.Length == 0 ? "/".AsSpan() : part;
    }
}
