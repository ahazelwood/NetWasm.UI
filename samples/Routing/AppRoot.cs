using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace Routing;

/// <summary>
/// A small app for the router's browser tests: route titles (also in prerendered pages), page titles from the route's
/// parameters and from a signal, meta and <see cref="Router.Match"/>, with a layout and a sidebar beside the main area,
/// and guards (<see cref="Editor"/>).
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
                    NavLink("/edit", "active", Id("nav-edit"), "Editor"))),
            Main(Routes(
                () => H1(Id("page"), "Not found"),
                Route("/", () => H1(Id("page"), "Home"), title: "Routing", meta: Public),
                Route("/about", () => H1(Id("page"), "About"), title: "About", meta: Public),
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
                Route("/edit/done", () => Editor.Page("Done"), title: "Done"))),
            El("aside", Routes(
                Route("/docs/*", () => P(Id("side"), "Docs help")),
                Route("/*", () => P(Id("side"), "Help")))),
            Footer(P(Id("match"), Text(ShownPatterns))));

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

    private static Node Docs() =>
        Section(Routes(
            Route("/intro", () => H1(Id("page"), "Introduction"), title: "Introduction"),
            Route("/api", () => H1(Id("page"), "API"))));
}
