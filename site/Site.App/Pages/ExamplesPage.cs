using System;
using NetWasm.UI;
using NetWasm.UI.Routing;
using Site.Code;
using Site.Demos;
using static NetWasm.UI.Html;

namespace Site.Pages;

/// <summary>"/examples/*": a layout route with a sidebar and a nested route per demo.</summary>
public sealed class ExamplesPage : Component
{
    private sealed class Demo(string slug, string title, string blurb, string[] files, Func<Node> render)
    {
        public string Slug { get; } = slug;
        public string Title { get; } = title;
        public string Blurb { get; } = blurb;
        public string[] Files { get; } = files;
        public Func<Node> Render { get; } = render;
    }

    private static readonly Demo[] Demos =
    [
        new("counter", "Counter", "A [Reactive] property, a Computed and an @if block. Only the text nodes that read the count change.",
            ["CounterDemo"], () => new CounterDemo().Render()),
        new("todos", "Todos", "A keyed @foreach with two-way binding. Adding or toggling an item touches only that item's nodes.",
            ["TodoDemo"], () => new TodoDemo().Render()),
        new("form", "Form validation", "Fields with validators, accessible error messages and an async submit with a server-side error.",
            ["FormDemo"], () => new FormDemo().Render()),
        new("async", "Async search", "A Resource keyed on a signal: each keystroke cancels the running search and starts a new one.",
            ["AsyncDemo"], () => new AsyncDemo().Render()),
        new("components", "Components", "Reusable components with reactive props, a two-way signal and named slots.",
            ["ComponentsDemo", "Stepper", "Card"], () => new ComponentsDemo().Render()),
        new("reactive-models", "Reactive models", "Plain classes marked [Reactive], with SignalList and SignalDictionary properties: moving or ticking a card updates only that card. The editor edits an [EditModel] of the card that tracks what changed.",
            ["BoardDemo", "BoardDemoModels.cs"], () => new BoardDemo().Render()),
        new("splatting", "Attribute splatting", "class, aria-*, data-* and @on… handlers written on a component tag land on its element, and a wrapper forwards them with @attributes.",
            ["SplatDemo", "AppButton", "IconButton", "TextField"], () => new SplatDemo().Render()),
    ];

    /// <summary>Every page of the examples section and its meta description, for the site generator to render.</summary>
    public static (string Path, string Description)[] Pages()
    {
        var pages = new (string, string)[Demos.Length + 2];
        pages[0] = ("/examples/", "Live NetWasm.UI examples with their source: counter, todos, form validation, async search, components and attribute splatting, running as C# compiled to WebAssembly.");
        pages[1] = ("/examples/community/", "Apps and libraries built with NetWasm.UI.");
        for (var i = 0; i < Demos.Length; i++)
        {
            pages[i + 2] = ("/examples/" + Demos[i].Slug + "/", Demos[i].Title + " example: " + Demos[i].Blurb);
        }

        return pages;
    }

    // samples/Tsp, published next to the site (/tsp/) by .github/workflows/site.yml. A plain <a>, not Link: it is
    // another app, so the browser loads it.
    private const string RouteOptimizer = "/tsp/";

    protected override Node Build()
    {
        var routes = new Route[Demos.Length + 2];
        routes[0] = Route("/", Index);
        routes[1] = Route("/community", ShowCommunity);
        for (var i = 0; i < Demos.Length; i++)
        {
            var demo = Demos[i];
            routes[i + 2] = Route("/" + demo.Slug, () => ShowDemo(demo));
        }

        return Div(
            Class("container page examples"),
            El(
                "aside",
                Class("examples-nav"),
                P(Class("eyebrow"), "Examples"),
                Nav(
                    Attr("aria-label", "Examples"),
                    Link("/examples/", Class(() => Router.Current!.IsActive("/examples", exact: true) ? "active" : null), "Overview"),
                    Spread(NavItems()),
                    A(Href(RouteOptimizer), "Route optimizer ↗"),
                    NavLink("/examples/community/", "active", "Community"))),
            Div(Class("examples-main"), Routes(NotFound, routes)));
    }

    private static Content[] NavItems()
    {
        var items = new Content[Demos.Length];
        for (var i = 0; i < Demos.Length; i++)
        {
            items[i] = NavLink("/examples/" + Demos[i].Slug + "/", "active", Demos[i].Title);
        }

        return items;
    }

    private static Node Index()
    {
        SiteLinks.SetTitle("Examples");
        var cards = new Content[Demos.Length + 1];
        for (var i = 0; i < Demos.Length; i++)
        {
            var demo = Demos[i];
            cards[i] = Link("/examples/" + demo.Slug + "/", Class("example-card"), H3(demo.Title), P(demo.Blurb), Span(Class("feature-more"), "Try it →"));
        }

        cards[^1] = A(
            Href(RouteOptimizer),
            Class("example-card"),
            H3("Route optimizer"),
            P("A traveling-salesman solver in C# Web Workers (NwUi.Workers): a pool of workers streams shorter and shorter tours of up to 10,000 points while the page stays responsive. A separate app."),
            Span(Class("feature-more"), "Open it ↗"));
        return Div(
            HomePage.SectionHead(
                "Live examples",
                "Real components, running in your browser.",
                "Every example below is a .nwui component compiled into this site's Wasm. The source shown next to it is the actual file, fetched with a Resource inside Suspense."),
            Div(Class("example-grid"), Spread(cards)),
            Div(Class("community"), Community()));
    }

    private static Node ShowCommunity()
    {
        SiteLinks.SetTitle("Built with NetWasm.UI");
        return Community();
    }

    private static Node Community() =>
        Div(
            HomePage.SectionHead(
                "Built with NetWasm.UI",
                "Component libraries and apps from the community.",
                "People are building components on NetWasm.UI and putting its performance to the test. These projects live in their own repositories. Built something? Open a pull request and add it to the README."),
            Div(
                Class("example-grid"),
                CommunityItem(
                    "Dnet.NetWasm",
                    "The Datalnet component library, with Dnet.Blazor's look, tokens and themes ported natively to signals, including the BlgGrid data grid.",
                    "https://github.com/ValdtechSSO/DnetNetWasmUI",
                    "https://www.datalnet.com/netwasm/BlGrid?theme=liquid-glass&lang=en"),
                CommunityItem(
                    "BlaizioNw",
                    "77 components, a chart for 10 million points, a data grid for 1 million rows and a scheduler.",
                    "https://github.com/james-j-li/blaizio-netwasm",
                    "https://james-j-li.github.io/blaizio-netwasm/"),
                CommunityItem(
                    "NetWasm.UI.Magic",
                    "A NetWasm.UI client hosted in ASP.NET Core that calls the server with MagicOnion over gRPC-Web and MessagePack.",
                    "https://github.com/matengo/NetWasm.UI.Magic",
                    null),
                CommunityItem(
                    "NwUi.Contrib.RawHtml",
                    "Raw HTML, sanitized by default: Html.Raw(html) in place and Html.InnerHtml(html) as an element's content, with allowlist policies, prerendering and Trusted Types support. A community package.",
                    "https://github.com/ahazelwood/NetWasm.UI.Contrib.RawHtml",
                    "https://ahazelwood.github.io/NetWasm.UI.Contrib.RawHtml/"),
                CommunityItem(
                    "NwUi.Contrib.Styles",
                    "Scoped component styles: a .nwui.css or .nwui.scss file next to a component, its classes renamed for that component and exposed as C# constants. Opt-in companions for full Sass and for older browsers. A community package.",
                    "https://github.com/ahazelwood/NetWasm.UI.Contrib.Styles",
                    "https://ahazelwood.github.io/NetWasm.UI.Contrib.Styles/")));

    private static Node CommunityItem(string title, string text, string repo, string? demo) =>
        Div(
            Class("example-card"),
            H3(title),
            P(text),
            P(
                Class("community-links"),
                SiteLinks.External(repo, Class("feature-more"), "Source ↗"),
                demo is null ? Text("") : SiteLinks.External(demo, Class("feature-more"), "Live demo ↗")));

    private static Node ShowDemo(Demo demo)
    {
        SiteLinks.SetTitle(demo.Title + " example");
        var sources = new Content[demo.Files.Length];
        for (var i = 0; i < demo.Files.Length; i++)
        {
            // A name with an extension is that file (a .cs next to the demo); a bare name is a .nwui template.
            var file = demo.Files[i].Contains('.') ? demo.Files[i] : demo.Files[i] + ".nwui";
            var lang = file.EndsWith(".cs", StringComparison.Ordinal) ? "cs" : "nwui";
            sources[i] = new SourceView { Path = "/source/" + file + ".txt", Lang = lang, Caption = file }.Render();
        }

        return Div(
            Class("example"),
            P(Class("eyebrow"), "Example"),
            H1(demo.Title),
            P(Class("lead"), demo.Blurb),
            Div(
                Class("example-split"),
                Div(Class("live"), Div(Class("live-label"), Span(Class("pulse")), "Live"), Div(Class("live-body"), demo.Render())),
                Div(Class("sources"), Spread(sources))));
    }

    private static Node NotFound() =>
        Div(H1("Unknown example"), P(Link("/examples/", "See all examples")));
}
