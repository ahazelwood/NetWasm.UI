using System;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// <see cref="Html.PageTitle(Func{string?})"/>: sets the document title while it's in the page. Joins the router's
/// list when built and leaves it when its scope is disposed; an effect keeps <see cref="Value"/> up to date.
/// <see cref="Router"/> ranks it by <see cref="Depth"/>, like route titles, so a child page's title wins over its
/// layout's even though the child page is built first (arguments are built before the element that holds them).
/// </summary>
internal sealed class PageTitle : Fragment, IDisposable
{
    private readonly Func<string?> text;
    private Router? router;

    public PageTitle(Func<string?> text) => this.text = text;

    /// <summary>The title now, or null for none.</summary>
    internal string? Value;

    /// <summary>The page title built before this one that is still shown, or null.</summary>
    internal PageTitle? Before;

    /// <summary>The depth of the route page it's in (0: a top-level outlet's page), or -1 outside any.</summary>
    internal int Depth;

    protected override void Apply(Element parent)
    {
        if (Router.Current is not { } current || router is not null)
        {
            return;
        }

        router = current;
        Depth = -1;
        if (Scope.Current is { } scope && scope.TryGetContext(RouteOutlet.PageKey, out var level))
        {
            for (var o = (RouteOutlet?)level; o is not null; o = o.Outer)
            {
                Depth++;
            }
        }

        Before = current.LastPageTitle;
        current.LastPageTitle = this;
        Scope.Current?.Register(this);
        if (KeptHooks.Attach is not null)
        {
            Keep(Depth);
        }

        _ = new Effect(() =>
        {
            Value = text();
            Tracker.Untracked(Router.UpdateTitle);
        });
    }

    // Below any real depth while its page is put aside, so it never wins the title then. Apart, or the captured depth
    // would be an object in every app with a page title.
    private void Keep(int depth) =>
        KeptHooks.Attach!(Scope.Current, () => { Depth = depth; Router.UpdateTitle(); }, () => { Depth = -3; Router.UpdateTitle(); });

    public void Dispose()
    {
        if (router is null)
        {
            return;
        }

        if (router.LastPageTitle == this)
        {
            router.LastPageTitle = Before;
        }
        else
        {
            for (var p = router.LastPageTitle; p is not null; p = p.Before)
            {
                if (p.Before == this)
                {
                    p.Before = Before;
                    break;
                }
            }
        }

        router = null;
        Before = null;
        Router.UpdateTitle();
    }
}
