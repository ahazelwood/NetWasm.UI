using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Site.Client.Demos;
using Site.Demos;

namespace Site.Client;

/// <summary>The browser's <see cref="ISiteHost"/>: the [JSImport] functions of site.interop.mjs.</summary>
internal sealed partial class SiteJs : ISiteHost
{
    private const string Module = "site.interop";

    public void CopyText(string text) => JsCopyText(text);

    public Task<string> FetchText(string path) => JsFetchText(path);

    public void SetTitle(string title) => JsSetTitle(title);

    public void Navigate(string url) => JsNavigate(url);

    public IThreeJs Three { get; } = new ThreeJs();

    [JSImport("copyText", Module)]
    private static extern void JsCopyText(string text);

    [JSImport("fetchText", Module)]
    private static extern Task<string> JsFetchText(string path);

    [JSImport("setTitle", Module)]
    private static extern void JsSetTitle(string title);

    [JSImport("navigate", Module)]
    private static extern void JsNavigate(string url);
}
