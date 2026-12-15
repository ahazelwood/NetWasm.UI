using System;
using System.Threading;
using System.Threading.Tasks;

namespace Ssr.App;

/// <summary>
/// Where the quotes page gets its data. The servers read it directly (<see cref="QuoteStore"/>); the browser asks the
/// server's <c>/api/quotes</c> — but only on client-side navigation: after a server render, the data comes with the page.
/// </summary>
public interface IQuoteSource
{
    Task<string[]> GetQuotesAsync(CancellationToken ct);

    /// <summary>The quotes that contain <paramref name="term"/>.</summary>
    Task<string[]> SearchAsync(string term, CancellationToken ct);
}

/// <summary>The data, in the server.</summary>
public sealed class QuoteStore : IQuoteSource
{
    public static readonly string[] All =
    {
        "Simplicity is prerequisite for reliability. — Edsger W. Dijkstra",
        "Premature optimization is the root of all evil. — Donald Knuth",
        "Programs must be written for people to read. — Harold Abelson",
    };

    public Task<string[]> GetQuotesAsync(CancellationToken ct) => Task.FromResult(All);

    public Task<string[]> SearchAsync(string term, CancellationToken ct) => Task.FromResult(Search(term));

    public static string[] Search(string term) => Array.FindAll(All, q => q.IndexOf(term, StringComparison.Ordinal) >= 0);

    /// <summary>The text format of <c>/api/quotes</c> and of the page's transfer state: one quote per line.</summary>
    public static string Serialize(string[] quotes) => string.Join("\n", quotes);

    public static string[] Deserialize(string text) =>
        text.Length == 0 ? Array.Empty<string>() : text.Split('\n');
}
