using System;
using System.Threading.Tasks;

namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that can tell which version of the app is online: the browser host, through its
/// <c>nwui.version</c> module. Only <see cref="AppVersion"/> reaches it, so the build bundles that module only into apps
/// that use it. Without such a host (a server render) no version is known and nothing is checked.
/// </summary>
internal interface IVersionHost
{
    /// <summary>The running version; empty in an app without versioned files.</summary>
    string CurrentVersion();

    /// <summary>The running version's name for people; empty where <see cref="CurrentVersion"/> is.</summary>
    string VersionName();

    /// <summary>Asks the server, and tells every watch before the task ends. False when the running version is online or it can't be told.</summary>
    Task<bool> CheckVersionAsync();

    /// <summary>As <see cref="CheckVersionAsync"/>, for a caller that watches with -1, which every answer reaches.</summary>
    void AskVersion();

    /// <summary>
    /// Checks now, when the page becomes visible again, and every <paramref name="milliseconds"/> unless that is 0; with -1 it
    /// never checks by itself. Until the result is called, <paramref name="report"/> gets what each check finds, also one that
    /// something else asked for: 0 when the running version is online, 1 when another one is, 2 when another one is and the
    /// running one has ended. A check that can't tell gives -1, and only to a watch with -1.
    /// </summary>
    Action WatchVersion(int milliseconds, Action<int> report);

    /// <summary>Loads the page again.</summary>
    void ReloadPage();

    /// <summary>Loads the page again, unless this tab already did for this change of version; false then.</summary>
    bool ReloadPageOnce();
}
