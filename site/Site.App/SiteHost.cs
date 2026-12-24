using System.Threading.Tasks;

namespace Site;

/// <summary>
/// What the components need from where they run: the browser (Site.Client, through [JSImport]) or the static site
/// generator, which renders them to HTML at build time.
/// </summary>
public interface ISiteHost
{
    /// <summary>Copies text to the clipboard (event handlers only).</summary>
    void CopyText(string text);

    /// <summary>Reads a file published with the site, by its path from the site root (<c>source/CounterDemo.nwui.txt</c>).</summary>
    Task<string> FetchText(string path);

    /// <summary>The compressed bytes this page downloaded (browser only, from <c>OnMount</c>).</summary>
    int PageBytes();

    /// <summary>The compressed bytes of the .wasm this page downloaded (browser only, from <c>OnMount</c>).</summary>
    int WasmBytes();

    bool ReducedMotion();

    /// <summary>Sets the document title.</summary>
    void SetTitle(string title);

    /// <summary>Goes to another page of the site.</summary>
    void Navigate(string url);
}

/// <summary>The <see cref="ISiteHost"/> the components use. The client and the generator set it before rendering.</summary>
public static class SiteHost
{
    public static ISiteHost Current { get; set; } = null!;
}
