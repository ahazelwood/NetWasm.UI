using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace Ssr.App;

/// <summary>
/// Where the quotes pages get their data: a Server Functions contract. The servers register <see cref="QuoteStore"/>
/// behind a guard (Ssr.AspNetCore with <c>AddServerService</c>, Ssr.Wasi with <c>ServerFunctionHost</c>) and serve
/// both operations over HTTP; the browser gets a generated client. A server render calls the guard in the process and
/// sends the result with the page (<c>Transfer</c>), so hydrating calls nothing.
/// </summary>
public interface IQuoteApi : IServerContract
{
    [Query("quotes.list.v1", Path = "/api/quotes", Transfer = true)]
    Task<string[]> GetQuotesAsync(CancellationToken ct);

    /// <summary>The quotes that contain <paramref name="term"/>.</summary>
    [Query("quotes.search.v1", Path = "/api/quotes/search", Transfer = true)]
    Task<string[]> SearchAsync([Required, StringLength(40)] string term, CancellationToken ct);
}

/// <summary>The data, in the server.</summary>
public sealed class QuoteStore : IQuoteApi
{
    public static readonly string[] All =
    {
        "Simplicity is prerequisite for reliability. — Edsger W. Dijkstra",
        "Premature optimization is the root of all evil. — Donald Knuth",
        "Programs must be written for people to read. — Harold Abelson",
    };

    public Task<string[]> GetQuotesAsync(CancellationToken ct) => Task.FromResult(All);

    public Task<string[]> SearchAsync(string term, CancellationToken ct) =>
        Task.FromResult(Array.FindAll(All, q => q.IndexOf(term, StringComparison.Ordinal) >= 0));
}