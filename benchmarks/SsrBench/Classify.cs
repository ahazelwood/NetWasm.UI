using System.Text.RegularExpressions;

namespace SsrBench;

/// <summary>What became of one request, told apart by inspecting what it returned.</summary>
public enum Outcome
{
    /// <summary>Server-rendered with all of the request user's data (and transfer state for keyed loads).</summary>
    Full,

    /// <summary>Server-rendered, but a load was still pending when the render timed out (loading markup, no data).</summary>
    Partial,

    /// <summary>Not rendered: the request never got a turn and the client shell was returned for the browser to render.</summary>
    Fallback,

    /// <summary>The request was cancelled (client gone) before it finished.</summary>
    Abort,

    /// <summary>The render threw, or the server answered with an error status.</summary>
    Error,

    /// <summary>The response contained another request's user: the one result that must never happen.</summary>
    Foreign,
}

internal static partial class Classify
{
    public const string HydrateAttribute = "data-nwui-hydrate";

    [GeneratedRegex(@"u\d+x")]
    private static partial Regex UserPattern();

    [GeneratedRegex("<script type=\"application/json\" id=\"nwui-state\">(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex StatePattern();

    public static string UserId(long n) => "u" + n + "x";

    /// <summary>Classifies a <c>ServerRenderer.RenderAsync</c> result.</summary>
    public static Outcome Render(string user, string workload, bool rendered, bool timedOut, string html, string? state)
    {
        if (HasForeign(user, html) || (state is not null && HasForeign(user, state)))
        {
            return Outcome.Foreign;
        }

        if (!rendered)
        {
            return Outcome.Fallback;
        }

        var done = html.Contains("class=\"done\" data-user=\"" + user + "\"", StringComparison.Ordinal);
        if (timedOut || !done)
        {
            return Outcome.Partial;
        }

        if (Workloads.Loads(workload) && (state is null || !state.Contains("\"" + user + ".", StringComparison.Ordinal)))
        {
            return Outcome.Partial;
        }

        return Outcome.Full;
    }

    /// <summary>Classifies an HTML page served by <c>MapNetWasmUI</c>.</summary>
    public static Outcome Page(string user, string workload, int status, string body)
    {
        if (status >= 500)
        {
            return Outcome.Error;
        }

        var rendered = body.Contains(HydrateAttribute, StringComparison.Ordinal);
        var match = StatePattern().Match(body);
        var state = match.Success ? match.Groups[1].Value : null;
        return Render(user, workload, rendered, timedOut: false, body, state);
    }

    private static bool HasForeign(string user, string text)
    {
        foreach (Match m in UserPattern().Matches(text))
        {
            if (!m.ValueSpan.SequenceEqual(user))
            {
                return true;
            }
        }

        return false;
    }
}
