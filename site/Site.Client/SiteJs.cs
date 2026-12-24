using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace Site.Client;

/// <summary>The browser's <see cref="ISiteHost"/>: the [JSImport] functions of site.interop.mjs.</summary>
internal sealed partial class SiteJs : ISiteHost
{
    private const string Module = "site.interop";

    public void CopyText(string text) => JsCopyText(text);

    public Task<string> FetchText(string path) => JsFetchText(path);

    public int PageBytes() => JsPageBytes();

    public int WasmBytes() => JsWasmBytes();

    public bool ReducedMotion() => JsReducedMotion();

    public void SetTitle(string title) => JsSetTitle(title);

    public void Navigate(string url) => JsNavigate(url);

    [JSImport("copyText", Module)]
    private static extern void JsCopyText(string text);

    [JSImport("fetchText", Module)]
    private static extern Task<string> JsFetchText(string path);

    [JSImport("pageBytes", Module)]
    private static extern int JsPageBytes();

    [JSImport("wasmBytes", Module)]
    private static extern int JsWasmBytes();

    [JSImport("reducedMotion", Module)]
    private static extern bool JsReducedMotion();

    [JSImport("setTitle", Module)]
    private static extern void JsSetTitle(string title);

    [JSImport("navigate", Module)]
    private static extern void JsNavigate(string url);
}
