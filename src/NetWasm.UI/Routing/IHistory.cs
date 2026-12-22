using System;

namespace NetWasm.UI.Routing;

/// <summary>
/// The browser history abstraction the <see cref="Router"/> sits on. Paths include query and hash
/// (<c>/todos/3?x=1#top</c>). <see cref="MemoryHistory"/> implements it for tests and servers.
/// </summary>
public interface IHistory
{
    /// <summary>The current path.</summary>
    string Path { get; }

    /// <summary>Pushes (or replaces) an entry. Must not raise <see cref="Changed"/>; the router updates itself.</summary>
    void Navigate(string path, bool replace);

    /// <summary>Raised when the user navigates (back/forward); the argument is the new path.</summary>
    event Action<string>? Changed;

    /// <summary>
    /// Sets the document title from route titles and <see cref="Html.PageTitle(string)"/>; null when none applies, to
    /// restore the document's own title. Called only when the title changes, once per update, and only in apps that
    /// use titles. The default does nothing, so a custom history that doesn't implement it skips titles.
    /// </summary>
    void SetTitle(string? title)
    {
    }
}

/// <summary>
/// The browser features the router uses beyond <see cref="IHistory"/>, implemented by the built-in histories.
/// A custom <see cref="IHistory"/> without it still works: a back or forward step a guard refuses replaces the URL
/// instead, and scrolling after a reload and the unload warning are skipped. Titles go through
/// <see cref="IHistory.SetTitle"/>.
/// </summary>
internal interface IBrowserHistory
{
    /// <summary>The index of the current entry in the session history, or -1 when unknown.</summary>
    int Position { get; }

    /// <summary>Moves <paramref name="delta"/> entries through the history, as <c>history.go</c> does.</summary>
    void Go(int delta);

    /// <summary>Scrolls the page to the top, after a reload.</summary>
    void ScrollToTop();

    /// <summary>Turns the browser's "leave site?" prompt on or off.</summary>
    void SetUnloadWarning(bool on);
}

/// <summary>In-memory history with a back stack. Used by tests; handy for non-browser hosts.</summary>
public sealed class MemoryHistory : IHistory, IBrowserHistory
{
    private readonly System.Collections.Generic.List<string> stack = new();
    private int index;

    public MemoryHistory(string initialPath = "/")
    {
        stack.Add(initialPath);
    }

    public string Path => stack[index];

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

    public void Navigate(string path, bool replace)
    {
        if (replace)
        {
            stack[index] = path;
            return;
        }

        // Pushing discards any forward entries.
        stack.RemoveRange(index + 1, stack.Count - index - 1);
        stack.Add(path);
        index++;
    }

    /// <summary>Simulates the browser back button.</summary>
    public void Back()
    {
        if (index > 0)
        {
            index--;
            Raise(Path);
        }
    }

    public void Forward()
    {
        if (index < stack.Count - 1)
        {
            index++;
            Raise(Path);
        }
    }

    /// <summary>The last title the router set (null: the document's own); a server render writes it into the page.</summary>
    internal string? Title { get; private set; }

    /// <summary>How many times the router set the title, for tests.</summary>
    internal int TitleSets { get; private set; }

    void IHistory.SetTitle(string? title)
    {
        Title = title;
        TitleSets++;
    }

    /// <summary>How many times the router asked to scroll to the top, for tests.</summary>
    internal int ScrollsToTop { get; private set; }

    void IBrowserHistory.ScrollToTop() => ScrollsToTop++;

    /// <summary>Whether the router asks the browser to warn before unloading, for tests.</summary>
    internal bool UnloadWarning { get; private set; }

    int IBrowserHistory.Position => index;

    void IBrowserHistory.SetUnloadWarning(bool on) => UnloadWarning = on;

    void IBrowserHistory.Go(int delta)
    {
        var to = Math.Max(0, Math.Min(stack.Count - 1, index + delta));
        if (to != index)
        {
            index = to;
            Raise(Path);
        }
    }
}
