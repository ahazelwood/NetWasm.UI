using NetWasm.UI;
using NetWasm.UI.Data;
using static NetWasm.UI.Html;

namespace Ssr.App.Pages;

/// <summary>
/// Two components read the same query (NwUi.Data): the server searches once and writes one result into the page, and
/// the browser starts with it. On client-side navigation the browser makes one request for both.
/// </summary>
public sealed class SharedPage : Component
{
    // Punctuation and a non-ASCII dash: the query key encodes any string.
    public const string Term = "read. — H";

    private static readonly QueryKey SearchKey = QueryKey.Create("quotes.search.v1");

    // The version guards the format: a client that reads another one fetches instead.
    private static readonly QueryTransfer<string[]> Lines = new("lines1", QuoteStore.Serialize, QuoteStore.Deserialize);

    public static QueryRequest<string[]> Search(IQuoteSource source, string term) =>
        new(SearchKey.With(term), ct => source.SearchAsync(term, ct), source, Lines);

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
            var matches = Query.Create(Search(Inject<IQuoteSource>(), Term));
            return P(Id(id), Text(() => matches.Value is { } found ? found.Length + ": " + string.Join(" | ", found) : "Loading…"));
        }
    }
}