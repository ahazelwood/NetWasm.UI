using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Highlighter = Site.Code.Highlighter;

namespace Site.Generator;

/// <summary>A Markdown file of the repository, rendered for the site.</summary>
internal sealed class RenderedPage
{
    public required string Title { get; init; }

    public required string Description { get; init; }

    public required string Html { get; init; }

    /// <summary>The h2 and h3 headings, for the page's table of contents.</summary>
    public required List<Heading> Headings { get; init; }

    /// <summary>The page's text per section, for search.</summary>
    public required List<Section> Sections { get; init; }

    /// <summary>Every heading id, to check links to them.</summary>
    public required HashSet<string> Ids { get; init; }

    /// <summary>Links to other pages of the site with an anchor (<c>/docs/x/#a</c>), to check once every page is rendered.</summary>
    public required List<string> Anchored { get; init; }
}

internal sealed record Heading(int Level, string Id, string Text);

internal sealed record Section(string Id, string Heading, string Text);

/// <summary>
/// Renders the docs: GitHub-flavored Markdown (alerts, tables, task lists, heading ids like GitHub's), code blocks
/// highlighted like the site's <c>CodeBlock</c>, and links between Markdown files turned into site URLs.
/// </summary>
internal sealed class DocMarkdown
{
    private readonly MarkdownPipeline pipeline = new MarkdownPipelineBuilder()
        .UseAlertBlocks()
        .UsePipeTables()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UseAutoLinks()
        .UseTaskLists()
        .UseEmphasisExtras()
        .Build();

    private readonly SiteMap map;
    private readonly Diagrams diagrams;

    public DocMarkdown(SiteMap map, Diagrams diagrams)
    {
        this.map = map;
        this.diagrams = diagrams;
    }

    /// <summary>Renders <paramref name="repoPath"/> (<c>docs/routing.md</c>); broken links go to <paramref name="errors"/>.</summary>
    public RenderedPage Render(string repoPath, string markdown, List<string> errors)
    {
        var document = Markdown.Parse(markdown, pipeline);
        var anchored = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var heading in document.Descendants<HeadingBlock>())
        {
            if (heading.GetAttributes().Id is { } id)
            {
                ids.Add(id);
            }
        }

        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.Url is { } url)
            {
                link.Url = RewriteLink(repoPath, url, link.IsImage, ids, anchored, errors);
                if (!link.IsImage)
                {
                    OpenExternalInNewTab(link, link.Url);
                }
            }
        }

        foreach (var link in document.Descendants<AutolinkInline>())
        {
            link.Url = RewriteLink(repoPath, link.Url, image: false, ids, anchored, errors);
            OpenExternalInNewTab(link, link.Url);
        }

        var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        pipeline.Setup(renderer);
        renderer.ObjectRenderers.Replace<CodeBlockRenderer>(new HighlightedCodeRenderer(diagrams));
        renderer.ObjectRenderers.Replace<HeadingRenderer>(new AnchoredHeadingRenderer());
        renderer.Render(document);
        var html = writer.ToString()
            .Replace("<table>", "<div class=\"table-wrap\"><table class=\"table\">", StringComparison.Ordinal)
            .Replace("</table>", "</table></div>", StringComparison.Ordinal);

        var title = "";
        var description = "";
        var headings = new List<Heading>();
        var sections = new List<Section>();
        var sectionId = "";
        var sectionHeading = "";
        var text = new StringBuilder();
        foreach (var block in document)
        {
            if (block is HeadingBlock h)
            {
                var headingText = PlainText(h.Inline);
                if (h.Level == 1 && title.Length == 0)
                {
                    title = headingText;
                    continue;
                }

                if (h.Level is 2 or 3)
                {
                    var id = h.GetAttributes().Id ?? "";
                    headings.Add(new Heading(h.Level, id, headingText));
                    Flush();
                    sectionId = id;
                    sectionHeading = headingText;
                    continue;
                }
            }

            if (block is ParagraphBlock p && description.Length == 0 && title.Length > 0)
            {
                description = Truncate(PlainText(p.Inline), 160);
            }

            if (block is not CodeBlock)
            {
                AppendText(block, text);
            }
        }

        Flush();
        if (title.Length == 0)
        {
            errors.Add(repoPath + ": no # title");
        }

        return new RenderedPage
        {
            Title = title,
            Description = description,
            Html = html,
            Headings = headings,
            Sections = sections,
            Ids = ids,
            Anchored = anchored,
        };

        void Flush()
        {
            var s = Collapse(text.ToString());
            if (s.Length > 0 || sectionHeading.Length > 0)
            {
                sections.Add(new Section(sectionId, sectionHeading, s));
            }

            text.Clear();
        }
    }

    /// <summary>
    /// A Markdown link as a site URL: <c>routing.md#a</c> becomes <c>/docs/routing/#a</c>, <c>../CHANGELOG.md</c>
    /// <c>/changelog/</c>, and a file or folder the site does not publish its page on GitHub. Missing files and
    /// headings are errors.
    /// </summary>
    private static void OpenExternalInNewTab(Inline link, string? url)
    {
        if (url is not null && url.Contains("://", StringComparison.Ordinal) && !url.StartsWith(SiteLinks.Origin, StringComparison.Ordinal))
        {
            var attributes = link.GetAttributes();
            attributes.AddPropertyIfNotExist("target", "_blank");
            attributes.AddPropertyIfNotExist("rel", "noopener");
        }
    }

    internal string RewriteLink(string repoPath, string url, bool image, HashSet<string> ids, List<string> anchored, List<string> errors)
    {
        if (url.Length == 0 || url.Contains("://", StringComparison.Ordinal) || url.StartsWith("mailto:", StringComparison.Ordinal))
        {
            return url;
        }

        var hash = url.IndexOf('#');
        var path = hash < 0 ? url : url.Substring(0, hash);
        var anchor = hash < 0 ? "" : url.Substring(hash);
        if (path.Length == 0)
        {
            if (anchor.Length > 1 && !ids.Contains(anchor.Substring(1)))
            {
                errors.Add($"{repoPath}: no heading for {url}");
            }

            return url;
        }

        var target = SiteMap.Resolve(repoPath, path);
        if (target is null)
        {
            errors.Add($"{repoPath}: {url} points outside the repository");
            return url;
        }

        if (map.UrlOf(target) is { } siteUrl)
        {
            if (anchor.Length > 1)
            {
                anchored.Add(repoPath + "\n" + siteUrl + anchor);
            }

            return siteUrl + anchor;
        }

        if (image && target.StartsWith("docs/images/", StringComparison.Ordinal))
        {
            if (!File.Exists(map.RepoFile(target)))
            {
                errors.Add($"{repoPath}: missing image {url}");
            }

            return "/" + target;
        }

        if (Directory.Exists(map.RepoFile(target)))
        {
            return SiteLinks.Repo + "/tree/main/" + target.TrimEnd('/') + anchor;
        }

        if (File.Exists(map.RepoFile(target)))
        {
            return SiteLinks.Repo + "/blob/main/" + target + anchor;
        }

        errors.Add($"{repoPath}: broken link {url}");
        return url;
    }

    internal static string PlainText(ContainerInline? inline)
    {
        var sb = new StringBuilder();
        AppendInline(inline, sb);
        return Collapse(sb.ToString());
    }

    private static void AppendText(Block block, StringBuilder sb)
    {
        switch (block)
        {
            case LeafBlock leaf when leaf.Inline is not null:
                AppendInline(leaf.Inline, sb);
                sb.Append(' ');
                break;
            case ContainerBlock container:
                foreach (var child in container)
                {
                    if (child is not CodeBlock)
                    {
                        AppendText(child, sb);
                    }
                }

                break;
        }
    }

    private static void AppendInline(ContainerInline? inline, StringBuilder sb)
    {
        if (inline is null)
        {
            return;
        }

        foreach (var child in inline)
        {
            switch (child)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case ContainerInline container:
                    AppendInline(container, sb);
                    break;
            }
        }
    }

    internal static string Collapse(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var c in s)
        {
            if (c is ' ' or '\t' or '\n' or '\r')
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    internal static string Truncate(string s, int max)
    {
        if (s.Length <= max)
        {
            return s;
        }

        var cut = s.LastIndexOf(' ', max - 1);
        return s.Substring(0, cut > max / 2 ? cut : max - 1).TrimEnd(',', '.', ';', ':') + "…";
    }

    /// <summary>A code block as the site's <c>CodeBlock</c> component renders it, highlighted at build time.</summary>
    private sealed class HighlightedCodeRenderer(Diagrams diagrams) : HtmlObjectRenderer<Markdig.Syntax.CodeBlock>
    {
        protected override void Write(HtmlRenderer renderer, Markdig.Syntax.CodeBlock block)
        {
            var info = block is FencedCodeBlock fenced ? fenced.Info ?? "" : "";
            var lang = Highlighter.LanguageOf(info);
            var source = new StringBuilder();
            var lines = block.Lines;
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    source.Append('\n');
                }

                source.Append(lines.Lines[i].Slice.ToString());
            }

            var caption = Caption(info);
            var diagram = info == "mermaid" ? diagrams.Render(source.ToString()) : null;
            if (diagram is not null)
            {
                renderer.Write("<figure class=\"diagram\">").Write(diagram).Write("<details><summary>Diagram source</summary>");
            }

            renderer.Write("<div class=\"code\"><div class=\"code-bar\"><span class=\"code-caption\">");
            renderer.WriteEscape(caption);
            renderer.Write("</span><button class=\"copy\" type=\"button\" aria-label=\"Copy code\">Copy</button></div><pre><code");
            if (lang.Length > 0)
            {
                renderer.Write(" class=\"lang-" + lang + "\"");
            }

            renderer.Write(">");
            renderer.Write(Highlighter.ToHtml(source.ToString().TrimEnd(), lang));
            renderer.WriteLine("</code></pre></div>");
            if (diagram is not null)
            {
                renderer.WriteLine("</details></figure>");
            }
        }

        private static string Caption(string info) => info switch
        {
            "csharp" or "cs" or "c#" => "C#",
            "razor" or "nwui" => ".nwui",
            "html" => "HTML",
            "xml" => "XML",
            "csproj" => ".csproj",
            "shell" or "sh" or "bash" => "Shell",
            "powershell" or "pwsh" => "PowerShell",
            "cmd" => "cmd",
            "js" or "javascript" => "JavaScript",
            "ts" or "typescript" => "TypeScript",
            "json" => "JSON",
            "css" => "CSS",
            "mermaid" => "Diagram (Mermaid)",
            "yaml" or "yml" => "YAML",
            "text" or "txt" or "" => "",
            _ => info,
        };
    }

    /// <summary>A heading with its id and a "#" link to it.</summary>
    private sealed class AnchoredHeadingRenderer : HtmlObjectRenderer<HeadingBlock>
    {
        protected override void Write(HtmlRenderer renderer, HeadingBlock block)
        {
            var tag = "h" + block.Level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var id = block.GetAttributes().Id;
            renderer.Write("<" + tag);
            if (id is not null)
            {
                renderer.Write(" id=\"").WriteEscape(id).Write("\"");
            }

            renderer.Write(">");
            renderer.WriteLeafInline(block);
            if (id is not null && block.Level > 1)
            {
                renderer.Write("<a class=\"anchor\" href=\"#").WriteEscape(id).Write("\" aria-label=\"Link to this section\">#</a>");
            }

            renderer.WriteLine("</" + tag + ">");
        }
    }
}
