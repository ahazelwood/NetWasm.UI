using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Site;

/// <summary>URLs and link helpers shared by the pages.</summary>
public static class SiteLinks
{
    public const string Origin = "https://netui.dev";
    public const string Repo = "https://github.com/matengo/NetWasm.UI";
    public const string HomeTitle = "NetWasm.UI – Signal-driven C# UI at native Wasm size";

    /// <summary>The page of a guide in docs/ (<c>getting-started</c>, <c>components#props</c>).</summary>
    public static string Doc(string slug)
    {
        var hash = slug.IndexOf('#');
        return hash < 0 ? "/docs/" + slug + "/" : "/docs/" + slug.Substring(0, hash) + "/" + slug.Substring(hash);
    }

    /// <summary>A link that leaves the site and opens in a new tab.</summary>
    public static Element External(string href, params Content[] content) =>
        A(Href(href), Attr("target", "_blank"), Attr("rel", "noopener"), Spread(content));

    /// <summary>"<paramref name="title"/> – NetWasm.UI", or the home page's title for an empty one.</summary>
    public static string FullTitle(string title) => title.Length == 0 ? HomeTitle : title + " – NetWasm.UI";

    /// <summary>Sets the document title, for pages the client router shows.</summary>
    public static void SetTitle(string title) => SiteHost.Current.SetTitle(FullTitle(title));
}
