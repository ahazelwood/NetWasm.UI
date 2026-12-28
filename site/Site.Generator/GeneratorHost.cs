using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Site.Demos;

namespace Site.Generator;

/// <summary>
/// The <see cref="ISiteHost"/> at build time: source files are the demos' (by name), the title a page sets is
/// recorded for its &lt;title&gt;, and what only the browser can answer has its default.
/// </summary>
internal sealed class GeneratorHost(IReadOnlyDictionary<string, string> sources) : ISiteHost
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
        return Task.FromResult(File.ReadAllText(sources[name]).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    public void SetTitle(string title) => Title = title;

    public void Navigate(string url)
    {
    }

    public IThreeJs Three => throw new NotSupportedException("There is no three.js at build time.");
}
