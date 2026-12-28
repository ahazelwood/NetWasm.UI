using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI;
using NetWasm.UI.Browser;
using NetWasm.UI.Reactive;
using Site.Client.Demos;
using Site.Demos;
using Site.Search;

namespace Site.Client;

public static partial class Program
{
    /// <summary>
    /// Mounts the island <paramref name="island"/> (see <see cref="Islands"/>) into <paramref name="selector"/>. An
    /// element the generator rendered the island into has <c>data-nwui-hydrate</c>, so the island adopts its DOM.
    /// </summary>
    [JSExport("start")]
    public static void Start(string island, string selector)
    {
        SiteHost.Current ??= new SiteJs();
        if (Islands.Create(island) is { } root)
        {
            BrowserApp.Start(root, new Services().Add<IThreeJs>(new ThreeJs()), selector, "/");
        }
    }

    /// <summary>Opens the search dialog (mount the <c>search</c> island first).</summary>
    [JSExport("openSearch")]
    public static void OpenSearch() => Scheduler.Batch(() => SearchDialog.Open.Value = true);
}
