using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace Routing;

/// <summary>
/// A small app for the router's browser tests: route titles (also in prerendered pages), page titles from the route's
/// parameters and from a signal, meta and <see cref="Router.Match"/>, with a layout and a sidebar beside the main area,
/// guards (<see cref="Editor"/>), and focus and announcements after a navigation (<see cref="RouterOptions"/>, set in
/// <see cref="Program"/>), with pages for the focus target: one that marks its own target, one with an h2 before its
/// h1, one without a heading, and tall pages to check that focusing doesn't scroll. The footer shows a service that
/// <see cref="Program"/> passes along with the router options.
/// </summary>
public sealed class AppRoot : Component
{
    private static readonly object Public = "public";

    protected override Node Build() =>
        Div(
            Header(
                Nav(
                    NavLink("/", "active", Id("nav-home"), "Home"),
                    NavLink("/about", "active", Id("nav-about"), "About"),
                    NavLink("/docs/intro", "active", Id("nav-intro"), "Intro"),
                    NavLink("/docs/api", "active", Id("nav-api"), "API"),
                    NavLink("/users/42", "active", Id("nav-user"), "User 42"),
                    NavLink("/clicks", "active", Id("nav-clicks"), "Clicks"),
                    NavLink("/missing", "active", Id("nav-missing"), "Missing"),
                    NavLink("/edit", "active", Id("nav-edit"), "Editor"),
                    NavLink("/heading", "active", Id("nav-heading"), "Heading"),
                    NavLink("/headings", "active", Id("nav-headings"), "Headings"),
                    NavLink("/plain", "active", Id("nav-plain"), "Plain"))),
            Main(Routes(
                () => H1(Id("page"), "Not found"),
                Route("/", () => H1(Id("page"), "Home"), title: "Routing", meta: Public),
                Route("/about", () => Div(H1(Id("page"), "About"), Link("/about?tab=2", Id("about-tab"), "Tab 2")), title: "About", meta: Public),
                Route("/docs/*", Docs, title: "Docs"),
                Route("/users/{id}", p => Div(PageTitle("User " + p.Get("id")), H1(Id("page"), "User " + p.Get("id")))),
                Route("/clicks", Clicks, title: "Clicks"),
                Route("/edit", () => Editor.Page(
                    "Editor",
                    Link("/edit/done", Id("guard-link"), "Done"),
                    " ",
                    Link("/edit", true, Id("guard-reload"), "Reload"),
                    " ",
                    Button(Id("guard-query"), Type("button"), OnClick(Editor.NextQuery), "Next query"),
                    Span(Id("guard-n"), Text(() => Router.Current!.Query.Value["n"].ToString()))), title: "Editor"),
                Route("/edit/done", () => Editor.Page("Done"), title: "Done"),
                // Program's FocusTarget, [data-focus-target], matches this heading, whose tabindex is its own.
                Route("/heading", () => H1(Id("page"), Attr("data-focus-target", ""), Attr("tabindex", "0"), "Heading"), title: "Heading"),
                Route("/headings", () => Div(H2(Id("sub"), "Section"), H1(Id("page"), "Headings")), title: "Headings"),
                Route("/plain", () => P(Id("page"), "No heading here"), title: "Plain"),
                Route("/tall/{n}", Tall, title: "Tall"))),
            El("aside", Routes(
                Route("/docs/*", () => P(Id("side"), "Docs help")),
                Route("/*", () => P(Id("side"), "Help")))),
            Footer(P(Id("match"), Text(ShownPatterns)), P(Id("site"), Inject<SiteName>().Name)));

    // The shown routes, outermost first: "/docs/* > /intro > /docs/*".
    private static string ShownPatterns()
    {
        var text = "";
        foreach (var match in Router.Current!.Match.Value)
        {
            text += (text.Length == 0 ? "" : " > ") + match.Route.Pattern.Pattern;
        }

        return text;
    }

    // The page title follows the count once there is one; until then the route's "Clicks" shows.
    private static Node Clicks()
    {
        var count = new Signal<int>(0);
        return Div(
            H1(Id("page"), "Clicks"),
            PageTitle(() => count.Value == 0 ? null : "Clicks: " + count.Value),
            Button(Id("click"), "Click", OnClick(_ => count.Value++)));
    }

    // Taller than the window, with a link at the bottom to the next one's end: a path with a #fragment keeps the scroll
    // position, so focusing the new page's heading at the top must not scroll there.
    private static Node Tall(RouteParams p)
    {
        var next = int.Parse(p.Get("n")) + 1;
        return Div(
            H1(Id("page"), "Tall " + p.Get("n")),
            Div(Style("height:3000px")),
            Link("/tall/" + next + "#end", Id("tall-next"), "Next"),
            P(Id("end"), "End"));
    }

    private static Node Docs() =>
        Section(Routes(
            Route("/intro", () => H1(Id("page"), "Introduction"), title: "Introduction"),
            Route("/api", () => H1(Id("page"), "API"))));
}

/// <summary>An app-wide service, passed to <c>BrowserApp.Start</c> together with the router options.</summary>
public sealed record SiteName(string Name);
