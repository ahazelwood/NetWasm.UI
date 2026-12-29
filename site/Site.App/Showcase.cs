using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Site;

/// <summary>Projects built with NetWasm.UI, for the home page and the "Built with NetWasm.UI" page.</summary>
public static class Showcase
{
    public sealed class Project(string title, string text, string? repo, string? demo)
    {
        public string Title { get; } = title;
        public string Text { get; } = text;
        public string? Repo { get; } = repo;
        public string? Demo { get; } = demo;
    }

    public static readonly Project Kit = new(
        "NetWasm.UI Kit",
        "Styled, accessible components inspired by shadcn/ui. Add the ones you need with a CLI and own the code: C#, Tailwind CSS, no Node.",
        "https://github.com/matengo/NetWasm.UI.Kit",
        "https://matengo.github.io/NetWasm.UI.Kit/");

    public static readonly Project Dnet = new(
        "Dnet.NetWasm",
        "The Datalnet component library, with Dnet.Blazor's look, tokens and themes ported natively to signals, including the BlgGrid data grid.",
        "https://github.com/ValdtechSSO/DnetNetWasmUI",
        "https://www.datalnet.com/netwasm/BlGrid?theme=liquid-glass&lang=en");

    public static readonly Project Blaizio = new(
        "BlaizioNw",
        "77 components, a chart for 10 million points, a data grid for 1 million rows and a scheduler.",
        "https://github.com/james-j-li/blaizio-netwasm",
        "https://james-j-li.github.io/blaizio-netwasm/");

    public static readonly Project CloudflareWorkers = new(
        "Cloudflare Workers .NET samples",
        "Cloudflare Workers in C# with SharpFlare: KV, R2, queues, cron, the Cache API and a Durable Object over WebSockets, with a NetWasm.UI client served by the same worker.",
        null,
        "https://netwasm-poc.mailpost.workers.dev/");

    public static readonly Project Magic = new(
        "NetWasm.UI.Magic",
        "A NetWasm.UI client hosted in ASP.NET Core that calls the server with MagicOnion over gRPC-Web and MessagePack.",
        "https://github.com/matengo/NetWasm.UI.Magic",
        null);

    public static readonly Project Metro = new(
        "Metro",
        "A live map of a made-up city's metro. Close a station, and a Web Worker plays a thousand days and streams how late the trains get.",
        "https://github.com/ahazelwood/NetWasm.UI.Showcase",
        "https://ahazelwood.github.io/NetWasm.UI.Showcase/metro/");

    public static readonly Project Darkroom = new(
        "Darkroom",
        "A photo editor: light, color, a tone curve and grain, worked out by a pool of Web Workers. Your photo stays in the browser.",
        "https://github.com/ahazelwood/NetWasm.UI.Showcase",
        "https://ahazelwood.github.io/NetWasm.UI.Showcase/darkroom/");

    public static readonly Project RawHtml = new(
        "NwUi.Contrib.RawHtml",
        "Raw HTML, sanitized by default: Html.Raw(html) in place and Html.InnerHtml(html) as an element's content, with allowlist policies, prerendering and Trusted Types support.",
        "https://github.com/ahazelwood/NetWasm.UI.Contrib.RawHtml",
        "https://ahazelwood.github.io/NetWasm.UI.Contrib.RawHtml/");

    public static readonly Project Styles = new(
        "NwUi.Contrib.Styles",
        "Scoped component styles: a .nwui.css or .nwui.scss file next to a component, its classes renamed for that component and exposed as C# constants. Opt-in companions for full Sass and for older browsers.",
        "https://github.com/ahazelwood/NetWasm.UI.Contrib.Styles",
        "https://ahazelwood.github.io/NetWasm.UI.Contrib.Styles/");

    public static readonly Project Virtualization = new(
        "NwUi.Contrib.Virtualization",
        "Virtual lists, grids and masonry for thousands of items: only what is in view is rendered, items can have any size, and what the user is reading stays in place while items load, resize or are added above it.",
        "https://github.com/ahazelwood/NetWasm.UI.Contrib.Virtualization",
        "https://ahazelwood.github.io/NetWasm.UI.Contrib.Virtualization/");

    public static readonly Project[] ComponentLibraries = [Kit, Dnet, Blaizio];
    public static readonly Project[] AppsAndSamples = [CloudflareWorkers, Magic, Metro, Darkroom];
    public static readonly Project[] Packages = [RawHtml, Styles, Virtualization];

    /// <summary>The projects the home page features.</summary>
    public static readonly Project[] Featured = [Kit, CloudflareWorkers, Dnet, Blaizio];

    public static Content[] Cards(Project[] projects)
    {
        var cards = new Content[projects.Length];
        for (var i = 0; i < projects.Length; i++)
        {
            cards[i] = Card(projects[i]);
        }

        return cards;
    }

    private static Node Card(Project project) =>
        Div(
            Class("example-card"),
            H3(project.Title),
            P(project.Text),
            P(
                Class("community-links"),
                project.Demo is null ? Text("") : SiteLinks.External(project.Demo, Class("feature-more"), "Live demo ↗"),
                project.Repo is null ? Text("") : SiteLinks.External(project.Repo, Class("feature-more"), "Source ↗")));
}
