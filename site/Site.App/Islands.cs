using NetWasm.UI;
using NetWasm.UI.Routing;
using Site.Pages;
using Site.Search;
using static NetWasm.UI.Html;

namespace Site;

/// <summary>
/// The interactive parts of the site. Every other part of a page is static HTML from the generator; these are
/// rendered into it at build time and hydrated by the client (search is mounted on demand instead).
/// </summary>
public static class Islands
{
    public const string Home = "home";
    public const string Examples = "examples";
    public const string Search = "search";

    /// <summary>The root component of the island <paramref name="name"/>, or null for an unknown name.</summary>
    public static Component? Create(string name) => name switch
    {
        Home => new HomePage(),
        Examples => new ExamplesIsland(),
        Search => new SearchDialog(),
        _ => null,
    };

    /// <summary>The examples section: a layout route with a nested route per demo, so moving between demos stays in the page.</summary>
    private sealed class ExamplesIsland : Component
    {
        protected override Node Build() =>
            Div(Routes(
                () => Div(H1("Unknown example"), P(A(Href("/examples/"), "See all examples"))),
                Route("/examples/*", () => new ExamplesPage().Render())));
    }
}
