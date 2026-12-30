using System;
using System.Text;
using NetWasm.UI.Dom;

namespace NetWasm.UI;

/// <summary>
/// The addresses behind <see cref="Html.Asset"/> and <c>~/</c> in templates, for a host that isn't a browser. The browser's
/// are made by assets.mjs with the same rules (AssetUrlTests runs the same cases on both).
/// </summary>
internal sealed class AssetUrls : IAssetHost
{
    private readonly string root;
    private readonly string folder = string.Empty;
    private readonly string[] listed = Array.Empty<string>();

    /// <param name="assets">
    /// The path the app is served under (<c>/</c>, <c>/shop/</c>), and in an app with versioned files a space, the version's
    /// folder below it (<c>v/…/</c>) and, each after a space, the files and folders listed as <c>NetWasmUIVersionedFile</c>.
    /// </param>
    internal AssetUrls(string assets)
    {
        var parts = assets.Split(' ');
        root = parts[0];
        if (parts.Length > 2)
        {
            folder = parts[1];
            listed = new string[parts.Length - 2];
            Array.Copy(parts, 2, listed, 0, listed.Length);
        }
    }

    public string Asset(string path)
    {
        var start = path.StartsWith("~/", StringComparison.Ordinal) ? 2 : 0;
        // After the root's slash, a browser takes another slash, also one behind spaces, for the start of a host's name.
        while (start < path.Length && (path[start] is '/' or '\\' || path[start] <= ' '))
        {
            start++;
        }

        path = path.Substring(start);
        // Publishing leaves a page at its own address, which people keep.
        return IsListed(path) && !IsPage(path) ? root + folder + path : root + path;
    }

    private bool IsListed(string path)
    {
        foreach (var item in listed)
        {
            if (item.Length > 0 && path.StartsWith(item, StringComparison.Ordinal)
                && (path.Length == item.Length || path[item.Length] is '/' or '?' or '#'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPage(string path)
    {
        var end = path.IndexOfAny(new[] { '?', '#' });
        var file = end < 0 ? path : path.Substring(0, end);
        return file.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
    }

    public string AssetSet(string set)
    {
        var result = new StringBuilder(set.Length + 32);
        var at = 0;
        while (at < set.Length)
        {
            // As a browser reads it: an address ends at a space, without the commas at its end. If it has none there, a
            // description follows, up to the next comma.
            var start = at;
            while (start < set.Length && (set[start] <= ' ' || set[start] == ','))
            {
                start++;
            }

            var next = start;
            while (next < set.Length && set[next] > ' ')
            {
                next++;
            }

            var end = next;
            while (end > start && set[end - 1] == ',')
            {
                end--;
            }

            if (end == next)
            {
                while (next < set.Length && set[next] != ',')
                {
                    next++;
                }
            }

            var address = set.Substring(start, end - start);
            result.Append(set, at, start - at)
                .Append(address.StartsWith("~/", StringComparison.Ordinal) ? Asset(address) : address)
                .Append(set, end, next - end);
            at = next;
        }

        return result.ToString();
    }
}
