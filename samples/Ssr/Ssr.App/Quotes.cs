using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace Ssr.App;

/// <summary>
/// Where the quotes pages get their data: a Server Functions contract. The servers register <see cref="QuoteStore"/>
/// behind a guard (Ssr.AspNetCore with <c>AddServerService</c>, Ssr.Wasi with <c>ServerFunctionHost</c>) and serve
/// the operations over HTTP; the browser gets a generated client. A server render calls the guard in the process and
/// sends the queries' results with the page (<c>Transfer</c>), so hydrating calls nothing.
/// </summary>
public interface IQuoteApi : IServerContract
{
    [Query("quotes.list.v1", Path = "/api/quotes", Transfer = true)]
    Task<string[]> GetQuotesAsync(CancellationToken ct);

    /// <summary>The quotes that contain <paramref name="term"/>.</summary>
    [Query("quotes.search.v1", Path = "/api/quotes/search", Transfer = true)]
    Task<string[]> SearchAsync([Required, StringLength(40)] string term, CancellationToken ct);

    /// <summary>
    /// Adds a quote. No attribute: a command, <c>POST /api/fn/quote-api.add</c> with <paramref name="quote"/> as the body.
    /// When it succeeds, the browser loads the queries it invalidates again, on every page that reads them.
    /// </summary>
    [Invalidates(nameof(GetQuotesAsync), nameof(SearchAsync))]
    Task AddAsync(NewQuote quote, CancellationToken ct);

    /// <summary>
    /// The quotes one at a time, as the server finds them: a streaming query, <c>GET /api/fn/quotes.stream.v1</c>. The
    /// browser shows each quote as it arrives (<c>await foreach</c>) instead of waiting for the whole list.
    /// </summary>
    [Query("quotes.stream.v1")]
    IAsyncEnumerable<string> StreamQuotesAsync(CancellationToken ct);
}

/// <summary>A quote to add; the guard checks the attributes on the server before <see cref="QuoteStore.AddAsync"/> runs.</summary>
public sealed record NewQuote([Required, StringLength(120, MinimumLength = 3)] string Text);

/// <summary>The data, in the server.</summary>
public sealed class QuoteStore : IQuoteApi
{
    public static readonly string[] All =
    {
        "Simplicity is prerequisite for reliability. — Edsger W. Dijkstra",
        "Premature optimization is the root of all evil. — Donald Knuth",
        "Programs must be written for people to read. — Harold Abelson",
    };

    // Added quotes live in the server process (the wasi host creates a QuoteStore per call), at most ten of them.
    private static readonly List<string> Added = new();

    public Task<string[]> GetQuotesAsync(CancellationToken ct) => Task.FromResult(Current());

    public Task<string[]> SearchAsync(string term, CancellationToken ct) =>
        Task.FromResult(Array.FindAll(Current(), q => q.IndexOf(term, StringComparison.Ordinal) >= 0));

    // A slow source, so the stream is visible: one quote every DelayMs. Leaving the loop on the client cancels ct here.
    public const int DelayMs = 400;

    public async IAsyncEnumerable<string> StreamQuotesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var quote in Current())
        {
            await Task.Delay(DelayMs, ct);
            yield return quote;
        }
    }

    public Task AddAsync(NewQuote quote, CancellationToken ct)
    {
        lock (Added)
        {
            // The page's lists have no @key, so a quote is its row's key, and a key can't be there twice.
            if (Array.IndexOf(Current(), quote.Text) >= 0)
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidArgument, "That quote is already in the list.");
            }

            if (Added.Count == 10)
            {
                Added.RemoveAt(0);
            }

            Added.Add(quote.Text);
        }

        return Task.CompletedTask;
    }

    private static string[] Current()
    {
        lock (Added)
        {
            return Added.Count == 0 ? All : [.. All, .. Added];
        }
    }
}