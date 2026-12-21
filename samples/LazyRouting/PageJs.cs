using System.Runtime.InteropServices.JavaScript;

namespace LazyRouting;

/// <summary>The [JSImport] declarations for page.mjs, registered as module "lazyrouting.page" in LazyRouting.csproj.</summary>
internal static class PageJs
{
    private const string Module = "lazyrouting.page";

    /// <summary>Loads the page again from the server, with the deployment's current main module.</summary>
    [JSImport("reload", Module)]
    public static extern void Reload();
}
