namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that knows where the app's files are: the browser host, through its <c>nwui.assets</c> module,
/// a server render's and the tests'. Only <see cref="Html.Asset"/> and <c>~/</c> in templates reach it, so the build bundles
/// that module only into apps that use one. The host resolves the address, and not shared C# code, because the browser has
/// what that needs already: in C# it added about 3 KB to such an app.
/// </summary>
internal interface IAssetHost
{
    /// <summary>The address of a file, given its path from the app's root (see <see cref="AssetUrls"/> for the rules).</summary>
    string Asset(string path);

    /// <summary>A <c>srcset</c> with the addresses in it that start with <c>~/</c> resolved.</summary>
    string AssetSet(string set);
}
