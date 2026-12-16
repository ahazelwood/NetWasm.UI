using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using NetWasm.UI.Server;

namespace NetWasm.UI.WasiRender;

/// <summary>
/// The wasi:http handler. Each endpoint runs server renders on NetWasm.UI's global render state (NetWasm has no
/// AsyncLocal isolation) and answers <c>ok</c>, or <c>fail</c> and what leaked:
/// <list type="bullet">
/// <item><c>/interleave?n=&amp;ms=</c>: n renders started at once inside this instance, each with its own user and
/// loads that suspend for a real timer, so they overlap across their awaits.</item>
/// <item><c>/late?ms=</c>: a render times out while its loads (which ignore cancellation) are still running, and the
/// next render must not see their results when they land.</item>
/// <item><c>/render?user=&amp;ms=</c>: one render, for concurrent HTTP requests, which must show nothing of the
/// previous render in this instance.</item>
/// </list>
/// </summary>
public static partial class ServiceExports
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static string? lastUser;

    public static async partial Task<HttpResponseMessage> Handle(HttpRequestMessage request)
    {
        // An undisposed request keeps the wasi:http task, and so the instance, alive (see samples/Ssr/Ssr.Wasi).
        using var _ = request;
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        var query = uri.Query;
        if (path == "/interleave")
        {
            return Reply(await InterleaveAsync(Number(query, "n", 16), Number(query, "ms", 20)));
        }

        if (path == "/late")
        {
            return Reply(await LateAsync(Number(query, "ms", 100)));
        }

        if (path == "/render")
        {
            var user = Value(query, "user") ?? "anon";
            var result = await RenderAsync(new Visit(user, Number(query, "ms", 20)), Long);

            // When wasmtime reuses this instance, nothing of its previous render may reach this one.
            var previous = lastUser;
            lastUser = user;
            return Reply(Check(result, user, null, previous));
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static Task<ServerRenderResult> RenderAsync(Visit visit, TimeSpan timeout) =>
        ServerRenderer.RenderAsync(
            () => new VisitPage(),
            new ServerRenderOptions
            {
                Services = new Services().Add(visit),
                Timeout = timeout,
                QueueTimeout = Long,
            });

    private static async Task<string> InterleaveAsync(int count, int delayMs)
    {
        // Different delays per user, so the loads land in another order than the renders started.
        var renders = new Task<ServerRenderResult>[count];
        for (var i = 0; i < count; i++)
        {
            renders[i] = RenderAsync(new Visit(User(i), delayMs * (1 + ((count - i) % 3))), Long);
        }

        var results = await Task.WhenAll(renders);
        var report = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            Append(report, Check(results[i], User(i), count, null));
        }

        return report.ToString();
    }

    private static async Task<string> LateAsync(int delayMs)
    {
        // The first render gives up long before its loads finish; they keep running and land (under the same keys) after
        // the second render's first loads (0.7 × delay) and before its last one (1.4 × delay), so nothing overwrites them.
        var early = RenderAsync(new Visit("[late]", delayMs, ignoreCancellation: true), TimeSpan.FromMilliseconds(1));
        var next = RenderAsync(new Visit("[next]", delayMs * 7 / 10), Long);
        var results = await Task.WhenAll(early, next);
        var report = new StringBuilder();
        if (!results[0].TimedOut)
        {
            report.Append(" [late] did not time out;");
        }

        Append(report, Check(results[1], "[next]", null, "[late]"));
        return report.ToString();
    }

    /// <summary>
    /// Empty if <paramref name="result"/> rendered with all of <paramref name="user"/>'s values and nothing of another
    /// user (<c>[u0]</c>…<c>[u{others - 1}]</c>, or <paramref name="other"/>) in its HTML or state.
    /// </summary>
    private static string Check(ServerRenderResult result, string user, int? others, string? other)
    {
        if (!result.Rendered || result.TimedOut)
        {
            return " " + user + " rendered=" + result.Rendered + " timedOut=" + result.TimedOut + ";";
        }

        var text = result.Html + "\n" + result.State;
        var report = new StringBuilder();
        foreach (var expected in new[]
        {
            "\"user\">" + user + "<", "\"local\">" + user + "<", "\"after\">" + user + "<",
            ">" + user + ".io<", ">" + user + ".query<", ">" + user + ".child<",
        })
        {
            if (text.IndexOf(expected, StringComparison.Ordinal) < 0)
            {
                report.Append(' ').Append(user).Append(" missing ").Append(expected).Append(';');
            }
        }

        for (var j = 0; j < (others ?? 0); j++)
        {
            Foreign(report, text, user, User(j));
        }

        if (other is not null)
        {
            Foreign(report, text, user, other);
        }

        if (report.Length > 0)
        {
            report.Append(" html=").Append(result.Html).Append(" state=").Append(result.State);
        }

        return report.ToString();
    }

    private static void Foreign(StringBuilder report, string text, string user, string foreign)
    {
        if (foreign != user && text.IndexOf(foreign, StringComparison.Ordinal) >= 0)
        {
            report.Append(' ').Append(user).Append(" saw ").Append(foreign).Append(';');
        }
    }

    private static void Append(StringBuilder report, string failure)
    {
        if (failure.Length > 0)
        {
            report.Append(failure);
        }
    }

    private static string User(int i) => "[u" + i + "]";

    private static string? Value(string query, string name)
    {
        var key = name + "=";
        var at = query.IndexOf(key, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var start = at + key.Length;
        var end = query.IndexOf('&', start);
        return Uri.UnescapeDataString(end < 0 ? query.Substring(start) : query.Substring(start, end - start));
    }

    private static int Number(string query, string name, int fallback) =>
        Value(query, name) is { } text && int.TryParse(text, out var value) ? value : fallback;

    private static HttpResponseMessage Reply(string failures) =>
        new(HttpStatusCode.OK) { Content = new StringContent(failures.Length == 0 ? "ok" : "fail" + failures, Encoding.UTF8, "text/plain") };
}
