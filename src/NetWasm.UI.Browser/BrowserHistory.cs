using System;
using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Browser;

/// <summary><see cref="IHistory"/> over the browser History API via <c>dom.mjs</c>.</summary>
public sealed class BrowserHistory : IHistory, IBrowserHistory
{
    private const string Module = "nwui.dom";

    [JSImport("currentPath", Module)]
    private static extern string CurrentPathJs();

    [JSImport("navigate", Module)]
    private static extern void NavigateJs(string path, bool replace);

    [JSImport("onPopState", Module)]
    private static extern JSSubscription OnPopStateJs(Action<string> handler);

    [JSImport("historyPosition", Module)]
    private static extern int PositionJs();

    [JSImport("historyGo", Module)]
    private static extern void GoJs(int delta);

    [JSImport("setTitle", Module)]
    private static extern void SetTitleJs(string title);

    [JSImport("scrollToTop", Module)]
    private static extern void ScrollToTopJs();

    [JSImport("scrollY", Module)]
    private static extern double ScrollYJs();

    [JSImport("scrollTo", Module)]
    private static extern void ScrollToJs(double y);

    [JSImport("setUnloadWarning", Module)]
    private static extern void SetUnloadWarningJs(bool on);

    [JSImport("basePath", Module)]
    private static extern string BasePathJs();

    /// <summary>The base path configured on the DOM host (<c>createDomHost({ basePath })</c>) or taken from <c>&lt;base href&gt;</c>; empty for the site root.</summary>
    public static string DocumentBasePath() => BasePathJs();

    private static BrowserHistory? instance;
    private JSSubscription? subscription;

    public BrowserHistory()
    {
        instance = this;
        subscription ??= OnPopStateJs(OnPopState);
    }

    public string Path => CurrentPathJs();

    public event Action<string>? Changed
    {
        add => changed.Add(value!);
        remove => changed.Remove(value!);
    }

    // A list instead of a field-like event: avoids pulling multicast delegate code into the Wasm module.
    private readonly System.Collections.Generic.List<Action<string>> changed = new();

    private void Raise(string path)
    {
        foreach (var handler in changed.ToArray())
        {
            handler(path);
        }
    }

    public void Navigate(string path, bool replace) => NavigateJs(path, replace);

    int IBrowserHistory.Position => PositionJs();

    void IBrowserHistory.Go(int delta) => GoJs(delta);

    void IBrowserHistory.SetTitle(string title) => SetTitleJs(title);

    void IBrowserHistory.ScrollToTop() => ScrollToTopJs();

    double IBrowserHistory.ScrollY => ScrollYJs();

    void IBrowserHistory.ScrollTo(double y) => ScrollToJs(y);

    void IBrowserHistory.SetUnloadWarning(bool on) => SetUnloadWarningJs(on);

    private static void OnPopState(string path) => instance?.Raise(path);
}
