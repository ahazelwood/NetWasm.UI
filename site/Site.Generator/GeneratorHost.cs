using System;
using System.IO;
using System.Threading.Tasks;

namespace Site.Generator;

/// <summary>
/// The <see cref="ISiteHost"/> at build time: source files come from site/Site.App/Demos, the title a page sets is
/// recorded for its &lt;title&gt;, and what only the browser can answer has its default.
/// </summary>
internal sealed class GeneratorHost(string demosDir) : ISiteHost
{
    public string? Title { get; set; }

    public void CopyText(string text)
    {
    }

    public Task<string> FetchText(string path)
    {
        const string prefix = "/source/";
        const string suffix = ".txt";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(suffix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The site publishes no " + path + ".");
        }

        var name = path.Substring(prefix.Length, path.Length - prefix.Length - suffix.Length);
        return Task.FromResult(File.ReadAllText(Path.Combine(demosDir, name)).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    public int PageBytes() => 0;

    public int WasmBytes() => 0;

    public bool ReducedMotion() => false;

    public void SetTitle(string title) => Title = title;

    public void Navigate(string url)
    {
    }
}
