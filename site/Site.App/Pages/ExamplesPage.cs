using System;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using Site.Code;
using Site.Demos;
using static NetWasm.UI.Html;

namespace Site.Pages;

/// <summary>"/examples/*": a layout route with a sidebar and a nested route per demo.</summary>
public sealed class ExamplesPage : Component
{
    private sealed class Demo(string slug, string title, string blurb, string[] files, Func<Node> render, string? plain = null)
    {
        public string Slug { get; } = slug;
        public string Title { get; } = title;
        public string Blurb { get; } = blurb;
        public string[] Files { get; } = files;
        public Func<Node> Render { get; } = render;

        /// <summary>A template that does the same with plain signals: shown on request, never run.</summary>
        public string? Plain { get; } = plain;
    }

    private static readonly Demo[] Demos =
    [
        new("counter", "Counter", "A [Reactive] property, a Computed and an @if block. Only the text nodes that read the count change.",
            ["CounterDemo"], () => new CounterDemo().Render()),
        new("todos", "Todos", "A keyed @foreach with two-way binding. Adding or toggling an item touches only that item's nodes.",
            ["TodoDemo"], () => new TodoDemo().Render(), plain: "TodoSignals"),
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
        new("js-interop", "JS interop", "A three.js scene in a component. Signals set the cube's color and speed through [JSImport], a click on the cube calls back into C#, and the render loop stays in JavaScript.",
            ["JsInteropDemo", "ThreeCube.cs", "three-cube.mjs"], () => new JsInteropDemo().Render()),
    ];

    /// <summary>Every page of the examples section and its meta description, for the site generator to render.</summary>
    public static (string Path, string Description)[] Pages()
    {
        var pages = new (string, string)[Demos.Length + 2];
        pages[0] = ("/examples/", "Live NetWasm.UI examples with their source: counter, todos, form validation, async search, components, attribute splatting and three.js through JS interop, running as C# compiled to WebAssembly.");
        pages[1] = ("/examples/community/", "Component libraries, apps and packages built with NetWasm.UI: NetWasm.UI Kit, Cloudflare Workers .NET samples and more.");
        for (var i = 0; i < Demos.Length; i++)
        {
            pages[i + 2] = ("/examples/" + Demos[i].Slug + "/", Demos[i].Title + " example: " + Demos[i].Blurb);
        }

        return pages;
    }

    // samples/Tsp and samples/KeptPages, published next to the site by .github/workflows/site.yml. A plain <a>, not
    // Link: each is another app, so the browser loads it.
    private const string RouteOptimizer = "/tsp/";
    private const string KeptPages = "/kept-pages/";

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
                    A(Href(KeptPages), "Kept pages ↗"),
                    A(Href(RouteOptimizer), "Route optimizer ↗"),
                    NavLink("/examples/community/", "active", "Built with NetWasm.UI"))),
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
        var cards = new Content[Demos.Length + 2];
        for (var i = 0; i < Demos.Length; i++)
        {
            var demo = Demos[i];
            cards[i] = Link("/examples/" + demo.Slug + "/", Class("example-card"), H3(demo.Title), P(demo.Blurb), Span(Class("feature-more"), "Try it →"));
        }

        cards[^2] = A(
            Href(KeptPages),
            Class("example-card"),
            H3("Kept pages"),
            P("Pages that are just as you left them when you come back: what you typed, how far you scrolled, an open dialog. Three ways to refresh one when its data changed. A separate app."),
            Span(Class("feature-more"), "Open it ↗"));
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
                "Most examples are .nwui components compiled into this site's Wasm. The source shown next to each is the actual file, fetched with a Resource inside Suspense. The ones marked ↗ are separate apps that open on their own page."),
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
                "Component libraries, apps and packages.",
                "People are building components and apps on NetWasm.UI and putting its performance to the test. These projects live in their own repositories. Built something? Open a pull request and add it to the README."),
            H3(Class("showcase-group"), "Component libraries"),
            Div(Class("example-grid"), Spread(Showcase.Cards(Showcase.ComponentLibraries))),
            H3(Class("showcase-group"), "Apps and samples"),
            Div(Class("example-grid"), Spread(Showcase.Cards(Showcase.AppsAndSamples))),
            H3(Class("showcase-group"), "Community packages"),
            Div(Class("example-grid"), Spread(Showcase.Cards(Showcase.Packages))));
    private static Node ShowDemo(Demo demo)
    {
        SiteLinks.SetTitle(demo.Title + " example");
        return Div(
            Class("example"),
            P(Class("eyebrow"), "Example"),
            H1(demo.Title),
            P(Class("lead"), demo.Blurb),
            Div(
                Class("example-split"),
                Div(Class("live"), Div(Class("live-label"), Span(Class("pulse")), "Live"), Div(Class("live-body"), demo.Render())),
                demo.Plain is null ? Sources(demo.Files) : SourceChoice(demo.Files, demo.Plain)));
    }

    private static Node Sources(params string[] files)
    {
        var sources = new Content[files.Length];
        for (var i = 0; i < files.Length; i++)
        {
            // A name with an extension is that file (a demo's .cs or .mjs); a bare name is a .nwui template.
            var file = files[i].Contains('.') ? files[i] : files[i] + ".nwui";
            var lang = Highlighter.LanguageOf(file.Substring(file.LastIndexOf('.') + 1));
            sources[i] = new SourceView { Path = "/source/" + file + ".txt", Lang = lang, Caption = file }.Render();
        }

        return Div(Class("sources"), Spread(sources));
    }

    // Two toggle buttons over the source. The plain version's file is fetched only when it is chosen.
    private static Node SourceChoice(string[] files, string plain)
    {
        var showPlain = new Signal<bool>(false);
        Node Choice(string text, bool value) => Button(
            Class("btn btn-sm"),
            Type("button"),
            Attr("aria-pressed", () => showPlain.Value == value ? "true" : "false"),
            OnClick(() => showPlain.Value = value),
            text);

        return Div(
            Class("sources"),
            Div(Class("row"), Attr("role", "group"), Attr("aria-label", "Source version"), Choice("Live version", false), Choice("Plain signals", true)),
            When(() => showPlain.Value, () => Sources(plain), () => Sources(files)));
    }

    private static Node NotFound() =>
        Div(H1("Unknown example"), P(Link("/examples/", "See all examples")));
}
