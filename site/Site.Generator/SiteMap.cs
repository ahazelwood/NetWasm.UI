using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Site.Generator;

/// <summary>A guide in the docs sidebar.</summary>
internal sealed record DocEntry(string Slug, string Label, string Summary, string Group)
{
    public string Url => SiteLinks.Doc(Slug);

    public string RepoPath => "docs/" + Slug + ".md";
}

internal sealed record NavGroup(string Title, List<DocEntry> Docs);

/// <summary>
/// The site's pages and where the repository's Markdown files are published: the guides listed in docs/README.md
/// (<c>/docs/{slug}/</c>), docs/README.md itself (<c>/docs/</c>) and CHANGELOG.md (<c>/changelog/</c>).
/// </summary>
internal sealed partial class SiteMap
{
    // The sidebar: every guide of docs/README.md's table, in groups. A guide missing here (or listed here but not in the
    // table) fails the build, so a new guide cannot be left out of the site.
    private static readonly (string Title, string[] Slugs)[] Groups =
    [
        ("Start here", ["getting-started", "setup", "ai-assistants"]),
        ("Core concepts", ["components", "templates", "reactivity", "services", "async", "forms", "error-handling", "routing"]),
        ("Component libraries", ["component-library-tutorial", "headless-libraries", "libraries", "testing"]),
        ("Advanced", ["workers", "js-interop", "embedding", "ssr", "server-functions", "data", "reactive-models", "realtime"]),
        ("Ship it", ["deployment", "code-splitting", "security", "compatibility"]),
        ("Reference", ["architecture", "benchmarks", "troubleshooting"]),
    ];

    public SiteMap(string repoRoot)
    {
        RepoRoot = repoRoot;
        var readme = File.ReadAllText(RepoFile("docs/README.md"));
        var table = new Dictionary<string, (string Label, string Summary)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (Match m in TableRow().Matches(readme))
        {
            var slug = m.Groups["slug"].Value;
            table[slug] = (m.Groups["label"].Value.Replace("`", "", StringComparison.Ordinal), m.Groups["summary"].Value.Trim());
            order.Add(slug);
        }

        TableOrder = order;
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (title, slugs) in Groups)
        {
            var docs = new List<DocEntry>();
            foreach (var slug in slugs)
            {
                if (!table.TryGetValue(slug, out var row))
                {
                    throw new InvalidOperationException($"The sidebar lists '{slug}', which is not in docs/README.md's table.");
                }

                if (!listed.Add(slug))
                {
                    throw new InvalidOperationException($"The sidebar lists '{slug}' twice.");
                }

                var entry = new DocEntry(slug, row.Label, row.Summary, title);
                docs.Add(entry);
                Docs.Add(entry);
            }

            Nav.Add(new NavGroup(title, docs));
        }

        foreach (var slug in order)
        {
            if (!listed.Contains(slug))
            {
                throw new InvalidOperationException($"docs/{slug}.md is in docs/README.md but not in the sidebar: add it to SiteMap.Groups.");
            }
        }

        foreach (var file in Directory.GetFiles(RepoFile("docs"), "*.md"))
        {
            var slug = Path.GetFileNameWithoutExtension(file);
            if (slug != "README" && !table.ContainsKey(slug))
            {
                throw new InvalidOperationException($"docs/{slug}.md is not listed in docs/README.md.");
            }
        }
    }

    public string RepoRoot { get; }

    /// <summary>The guides in sidebar order.</summary>
    public List<DocEntry> Docs { get; } = [];

    public List<NavGroup> Nav { get; } = [];

    /// <summary>The guides in docs/README.md's order (llms-full.txt follows it).</summary>
    public List<string> TableOrder { get; }

    public string RepoFile(string repoPath) => Path.Combine(RepoRoot, repoPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The site URL a repository file is published at, or null.</summary>
    public string? UrlOf(string repoPath)
    {
        if (repoPath == "docs/README.md")
        {
            return "/docs/";
        }

        if (repoPath == "CHANGELOG.md")
        {
            return "/changelog/";
        }

        if (repoPath.StartsWith("docs/", StringComparison.Ordinal) && repoPath.EndsWith(".md", StringComparison.Ordinal))
        {
            var slug = repoPath.Substring(5, repoPath.Length - 8);
            foreach (var doc in Docs)
            {
                if (doc.Slug == slug)
                {
                    return doc.Url;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="link"/> (relative, from the file <paramref name="from"/>) as a path from the repository root,
    /// or null when it leaves the repository. A trailing slash is kept.
    /// </summary>
    public static string? Resolve(string from, string link)
    {
        var parts = new List<string>(from.Split('/'));
        parts.RemoveAt(parts.Count - 1);
        if (link.StartsWith('/'))
        {
            parts.Clear();
        }

        foreach (var part in link.Split('/'))
        {
            switch (part)
            {
                case "" or ".":
                    break;
                case "..":
                    if (parts.Count == 0)
                    {
                        return null;
                    }

                    parts.RemoveAt(parts.Count - 1);
                    break;
                default:
                    parts.Add(Uri.UnescapeDataString(part));
                    break;
            }
        }

        var path = string.Join('/', parts);
        return link.EndsWith('/') && path.Length > 0 ? path + "/" : path;
    }

    // | [Label](slug.md) | Summary |
    [GeneratedRegex(@"^\|\s*\[(?<label>[^\]]+)\]\((?<slug>[a-z0-9-]+)\.md\)\s*\|(?<summary>.*)\|\s*$", RegexOptions.Multiline)]
    private static partial Regex TableRow();
}
