using NetWasm.UI;
using static NetWasm.UI.Html;

namespace Ssr.App.Pages;

/// <summary>
/// Two components read the same query (generated from <see cref="IQuoteApi"/>, NwUi.Data): the server searches once and
/// writes one result into the page, and the browser starts with it. On client-side navigation the browser makes one
/// request for both.
/// </summary>
public sealed class SharedPage : Component
{
    // Punctuation and a non-ASCII dash: the query key and the query string encode any string.
    public const string Term = "read. — H";

    protected override Node Build() =>
        Section(
            H1("Shared query"),
            P("Both lists below read the same query: one search, one transferred result."),
            new Matches("first").Render(),
            new Matches("second").Render());

    private sealed class Matches(string id) : Component
    {
        protected override Node Build()
        {
            var matches = Inject<IQuoteApi>().SearchQuery(Term);
            return P(Id(id), Text(() => matches.Value is { } found ? found.Length + ": " + string.Join(" | ", found) : "Loading…"));
        }
    }
}