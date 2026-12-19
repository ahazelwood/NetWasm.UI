using System;
using System.Collections.Generic;
using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Site.Generator;

/// <summary>
/// The parts of every page that never change in the browser: header, docs sidebar, table of contents and footer.
/// They are NetWasm.UI components rendered to HTML at build time and never hydrated, so docs pages ship no Wasm.
/// Content the generator renders separately (a guide's HTML, an island) goes where <see cref="Slot"/> is.
/// </summary>
internal static class Shell
{
    /// <summary>The placeholder element <see cref="Slot"/> renders.</summary>
    public const string SlotHtml = "<site-slot></site-slot>";

    /// <summary>Where the page's own content goes.</summary>
    public static Element Slot() => El("site-slot");

    /// <summary>A whole page: header, <paramref name="main"/> and footer.</summary>
    public static Component Page(string active, Func<Node> main) => new PageShell(active, main);

    private sealed class PageShell(string active, Func<Node> main) : Component
    {
        protected override Node Build() =>
            Div(
                Class("shell"),
                A(Class("skip-link"), Href("#main"), "Skip to content"),
                Header(
                    Class("site-header"),
                    Div(
                        Class("container header-inner"),
                        A(Href("/"), Class("brand"), Attr("aria-label", "NetWasm.UI home"), Span(Class("brand-mark"), "N"), Span("NetWasm", Span(Class("brand-dot"), ".UI"))),
                        Nav(
                            Class("site-nav"),
                            Attr("aria-label", "Main"),
                            NavItem("/docs/", "Docs", active == "docs"),
                            NavItem("/examples/", "Examples", active == "examples"),
                            NavItem("/benchmarks/", "Benchmarks", active == "benchmarks"),
                            SearchButton(),
                            A(Href(SiteLinks.Repo), Class("nav-gh"), Attr("aria-label", "NetWasm.UI on GitHub, version " + SiteInfo.Version), "GitHub ", Span(Class("version"), "v" + SiteInfo.Version))))),
                Main(Id("main"), Class("site-main"), main()),
                Footer(
                    Class("site-footer"),
                    Div(
                        Class("container footer-inner"),
                        P(
                            "This site is built with NetWasm.UI: every page is rendered to HTML ahead of time, and the live parts run C# compiled to WebAssembly. ",
                            A(Href(SiteLinks.Repo + "/tree/main/site"), "View its source"), "."),
                        P(
                            Class("footer-links"),
                            A(Href(SiteLinks.Repo), "GitHub"),
                            A(Href("https://www.nuget.org/packages/NwUi.Browser"), "NuGet"),
                            A(Href("/changelog/"), "Changelog"),
                            A(Href("/llms.txt"), "llms.txt"),
                            A(Href("https://www.netwasm.com"), "NetWasm"),
                            Span("MIT licensed")))));

        private static Element NavItem(string href, string text, bool current) =>
            current ? A(Href(href), Class("active"), Attr("aria-current", "page"), text) : A(Href(href), text);
    }

    /// <summary>
    /// Opens the search dialog (site.js loads it on first use). Without JavaScript it is a link to a web search of the site.
    /// </summary>
    public static Element SearchButton() =>
        A(
            Href("https://duckduckgo.com/?q=site%3Anetui.dev"),
            Class("search-button"),
            Attr("data-search", ""),
            Attr("aria-label", "Search the docs"),
            Attr("aria-keyshortcuts", "Control+K /"),
            Span(Class("search-icon"), Attr("aria-hidden", "true")),
            Span(Class("search-label"), "Search"),
            El("kbd", "Ctrl K"));

    /// <summary>A guide: sidebar, breadcrumbs, its HTML (the slot), edit link, previous/next and table of contents.</summary>
    public static Node DocsLayout(SiteMap map, string currentUrl, string? group, IReadOnlyList<Heading> headings, string? editPath, DocEntry? previous, DocEntry? next, Node? content = null) =>
        Div(
            Class("container docs-layout"),
            El(
                "details",
                Class("docs-menu"),
                El("summary", "Docs menu"),
                DocsNav(map, currentUrl, "Docs (menu)")),
            El("aside", Class("docs-sidebar"), DocsNav(map, currentUrl, "Docs")),
            El(
                "article",
                Class("docs-main"),
                group is null
                    ? Nav(Class("breadcrumbs"), Attr("aria-label", "Breadcrumb"), A(Href("/"), "Home"))
                    : Nav(Class("breadcrumbs"), Attr("aria-label", "Breadcrumb"), A(Href("/docs/"), "Docs"), Span(Attr("aria-hidden", "true"), " / "), Span(group)),
                Div(Class("prose"), content ?? Slot()),
                Div(
                    Class("doc-footer"),
                    editPath is null ? Span() : A(Href(SiteLinks.Repo + "/edit/main/" + editPath), Class("edit-link"), "Edit this page on GitHub"),
                    Nav(
                        Class("pager"),
                        Attr("aria-label", "Previous and next guide"),
                        previous is null ? Span() : A(Href(previous.Url), Class("pager-prev"), Attr("rel", "prev"), Span(Class("pager-dir"), "← Previous"), Span(previous.Label)),
                        next is null ? Span() : A(Href(next.Url), Class("pager-next"), Attr("rel", "next"), Span(Class("pager-dir"), "Next →"), Span(next.Label))))),
            Toc(headings));

    private static Node DocsNav(SiteMap map, string currentUrl, string label)
    {
        var groups = new Content[map.Nav.Count];
        for (var g = 0; g < map.Nav.Count; g++)
        {
            var group = map.Nav[g];
            var items = new Content[group.Docs.Count];
            for (var i = 0; i < group.Docs.Count; i++)
            {
                var doc = group.Docs[i];
                items[i] = Li(doc.Url == currentUrl
                    ? A(Href(doc.Url), Class("active"), Attr("aria-current", "page"), doc.Label)
                    : A(Href(doc.Url), doc.Label));
            }

            groups[g] = Div(Class("nav-group"), P(Class("nav-group-title"), group.Title), Ul(Spread(items)));
        }

        return Nav(Class("docs-nav"), Attr("aria-label", label), Spread(groups));
    }

    private static Node Toc(IReadOnlyList<Heading> headings)
    {
        if (headings.Count < 2)
        {
            return El("aside", Class("docs-toc"));
        }

        var items = new Content[headings.Count];
        for (var i = 0; i < headings.Count; i++)
        {
            var h = headings[i];
            items[i] = Li(Class(h.Level == 3 ? "toc-sub" : "toc-top"), A(Href("#" + h.Id), h.Text));
        }

        return El(
            "aside",
            Class("docs-toc"),
            Nav(Attr("aria-label", "On this page"), P(Class("toc-title"), "On this page"), Ul(Spread(items))));
    }

    /// <summary>/docs/: every guide, by group.</summary>
    public static Node DocsIndex(SiteMap map)
    {
        var groups = new Content[map.Nav.Count];
        for (var g = 0; g < map.Nav.Count; g++)
        {
            var group = map.Nav[g];
            var cards = new Content[group.Docs.Count];
            for (var i = 0; i < group.Docs.Count; i++)
            {
                var doc = group.Docs[i];
                cards[i] = A(Href(doc.Url), Class("doc-card"), H3(doc.Label), P(Spread(InlineCode(doc.Summary))));
            }

            groups[g] = Section(Class("doc-group"), H2(Id(Slug(group.Title)), group.Title), Div(Class("doc-cards"), Spread(cards)));
        }

        return Div(
            H1("Documentation"),
            P(
                Class("lead"),
                "Everything about building browser apps with NetWasm.UI: signal-driven C# components compiled ahead-of-time to WebAssembly. New here? Start with ",
                A(Href(SiteLinks.Doc("getting-started")), "Getting started"), "."),
            Spread(groups),
            P(Class("muted"), "Working on the framework itself? See ", A(Href(SiteLinks.Repo + "/blob/main/CONTRIBUTING.md"), "CONTRIBUTING.md"), "."));
    }

    /// <summary>/404.html.</summary>
    public static Node NotFound() =>
        Section(
            Class("container page not-found"),
            H1("Page not found"),
            P("There is nothing at this address. It may have moved when the docs moved to netui.dev."),
            P(Class("cta"), A(Href("/docs/"), Class("btn btn-primary"), "Browse the docs"), A(Href("/"), Class("btn"), "Home")));

    // `code` in a docs/README.md summary as <code>.
    private static Content[] InlineCode(string text)
    {
        var parts = text.Split('`');
        var content = new Content[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            content[i] = i % 2 == 1 ? Html.Code(parts[i]) : Text(parts[i]);
        }

        return content;
    }

    internal static string Slug(string title) => title.ToLowerInvariant().Replace(' ', '-');
}
