using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>What an outlet keeps besides the page it shows. Exists only in an app that keeps pages.</summary>
internal sealed class KeptLevel
{
    /// <summary>The pages put aside, or null.</summary>
    public KeptStore? Store;

    /// <summary>The page shown now.</summary>
    public RoutePage? Current;

    /// <summary>The outlet's own limit (<see cref="RouteOutlet.MaxKeptPages"/>), or 0.</summary>
    public int Max;

    /// <summary>True when the shown page is being reloaded: it goes, rather than be put aside.</summary>
    public bool Discard;

    /// <summary>The outlet is shown in a new place; the pages went with the old one.</summary>
    public void Restart()
    {
        Store = null;
        Current = null;
        Discard = false;
    }
}

/// <summary>
/// One built page of an outlet, in an app that keeps pages. The outlet itself holds the page it shows, as in any app;
/// this holds what belongs to the page while it's put aside. What is built in the page finds it as context, so an
/// outlet that a lazy page builds while put aside joins this page and not the one shown.
/// </summary>
internal sealed class RoutePage
{
    private static readonly object Key = new();

    public readonly RouteOutlet Level;
    public readonly Route? Route;
    public readonly RouteParams Params;
    public readonly Scope Scope;

    /// <summary>For a page of a route that keeps pages: its state while put aside.</summary>
    public KeptContent? Kept;

    /// <summary>True while it's put aside; the fields below hold what the outlet had for it.</summary>
    public bool Aside;
    public Node? Node;
    public Signal<string>? Remainder;
    public RouteOutlet? FirstInner;

    public RoutePage(RouteOutlet level)
    {
        Level = level;
        Route = level.ShownRoute;
        Params = level.ShownParams!;
        Scope = level.pageScope!;
        Scope.SetContext(Key, this);
    }

    /// <summary>The page of <paramref name="level"/> that <paramref name="scope"/> is in; null for one built before the app kept any.</summary>
    public static RoutePage? Around(Scope? scope, RouteOutlet? level) =>
        scope is not null && scope.TryGetContext(Key, out var found) && ((RoutePage)found!).Level == level ? (RoutePage)found : null;

    /// <summary>True when the page, and each page around it, is the one its outlet shows.</summary>
    public bool IsShown
    {
        get
        {
            for (var page = this; page is not null; page = page.Level.In)
            {
                if (page.Level.pageScope != page.Scope)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Takes the page from the outlet, which shows nothing then.</summary>
    public void Take()
    {
        Node = Level.page;
        Remainder = Level.remainder;
        FirstInner = Level.FirstInner;
        Aside = true;
        Level.page = null;
        Level.pageScope = null;
        Level.remainder = null;
        Level.FirstInner = null;
        Level.Keeps!.Current = null;
    }

    /// <summary>Gives the page back to the outlet.</summary>
    public void Return()
    {
        Level.page = Node;
        Level.pageScope = Scope;
        Level.remainder = Remainder;
        Level.FirstInner = FirstInner;
        Level.Keeps!.Current = this;
        Aside = false;
        Node = null;
        Remainder = null;
        FirstInner = null;
    }
}
