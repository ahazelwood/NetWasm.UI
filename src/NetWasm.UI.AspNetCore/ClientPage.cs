using System.Buffers;
using System.Text;
using System.Text.Unicode;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NetWasm.UI.Server;

namespace NetWasm.UI.AspNetCore;

/// <summary>
/// A client page (shell.html, index.html or a prerendered route), read once and split where a request changes it:
/// the path base in <c>&lt;base href="/"&gt;</c>, the render and its scripts (<see cref="ServerRenderer.InjectIntoPage"/>)
/// and the live-reload tag. The parts in between are encoded once; a request writes them and its own values to the
/// response (a shell with its exact length; a render chunked). The bytes are those of
/// <c>InjectReloadClient(InjectIntoPage(WithPathBase(page)))</c>, the render's title included.
/// </summary>
internal sealed class ClientPage
{
    private const string BaseRoot = "<base href=\"/\"";

    private static readonly byte[] StateStart = Encoding.UTF8.GetBytes(ServerRenderer.StateScriptStart);
    private static readonly byte[] StateEnd = Encoding.UTF8.GetBytes(ServerRenderer.StateScriptEnd);

    private readonly string html;
    private readonly bool reload;
    // The page's own title (between <title> and </title>), and the whole element as bytes for a render without a title.
    private readonly string ownTitle = string.Empty;
    private readonly byte[] titleElement = [];
    private readonly Layout plain;
    // Null when the page has no mount element, or an edit the split cannot place exactly: a render goes through
    // the string path, which also throws InjectIntoPage's exception.
    private readonly Layout? rendered;

    public ClientPage(string html, bool reload, int version)
    {
        this.html = html;
        this.reload = reload;
        Version = version;

        var at = html.IndexOf(BaseRoot, StringComparison.Ordinal);
        // Before the '/' of href="/", as WithPathBase.
        var baseAt = at < 0 ? -1 : at + BaseRoot.Length - 2;
        var reloadEnd = reload ? html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase) : -1;
        var reloadAt = reloadEnd >= 0 ? reloadEnd : html.Length;

        var edits = new List<Edit>();
        if (baseAt >= 0)
        {
            edits.Add(new Edit(baseAt, 0, Rank.PathBase, null, Hole.PathBase));
        }

        if (reload)
        {
            edits.Add(new Edit(reloadAt, 0, Rank.Reload, ClientDevServer.ReloadTag, Hole.None));
        }

        plain = Build(html, edits);
        var title = ServerRenderer.FindTitle(html);
        if (title.Start >= 0)
        {
            ownTitle = html.Substring(title.OwnStart, title.OwnEnd - title.OwnStart);
            titleElement = Encoding.UTF8.GetBytes(html.Substring(title.Start, title.End - title.Start));
        }

        rendered = BuildRendered(html, baseAt, reload, reloadEnd, title.Start, title.End);
    }

    /// <summary>The page as it was read.</summary>
    public string Html => html;

    /// <summary>The dev server's <see cref="ClientDevServer.Version"/> when the page was read; 0 without one.</summary>
    public int Version { get; }

    /// <summary>
    /// Writes the page for the request: with the render when <paramref name="result"/> is
    /// <see cref="ServerRenderResult.Rendered"/>, otherwise as it is (the client shell).
    /// </summary>
    public Task WriteAsync(HttpContext context, ServerRenderResult? result)
    {
        var response = context.Response;
        response.ContentType = "text/html; charset=utf-8";
        // Rendered pages can carry per-user query results for hydration: never store them in a shared cache.
        response.Headers.CacheControl = "private, no-cache";

        var render = result is { Rendered: true } ? result : null;
        if (render is not null && rendered is null)
        {
            var page = ServerRenderer.InjectIntoPage(NetWasmUIWebApplicationExtensions.WithPathBase(html, context.Request.PathBase), render);
            return response.WriteAsync(reload ? ClientDevServer.InjectReloadClient(page) : page, context.RequestAborted);
        }

        var layout = render is null ? plain : rendered!;
        var pathBase = layout.HasPathBase && context.Request.PathBase.HasValue ? context.Request.PathBase.ToUriComponent() : null;
        // A shell's length is known up front. A render is written chunked: an exact length needs a second pass over
        // its HTML and state, and measured no faster, with a higher peak working set (#216).
        if (render is null)
        {
            response.ContentLength = pathBase is null ? layout.Length : layout.Length + Encoding.UTF8.GetByteCount(pathBase);
        }

        var writer = response.BodyWriter;
        foreach (var part in layout.Parts)
        {
            switch (part.Hole)
            {
                case Hole.None:
                    writer.Write(part.Bytes);
                    break;
                case Hole.PathBase when pathBase is not null:
                    WriteUtf8(writer, pathBase);
                    break;
                case Hole.Html:
                    WriteUtf8(writer, render!.Html);
                    break;
                case Hole.Title when string.IsNullOrEmpty(render!.Title):
                    writer.Write(titleElement);
                    break;
                case Hole.Title:
                {
                    var sb = new StringBuilder(render!.Title!.Length + ownTitle.Length + 64);
                    ServerRenderer.AppendTitle(sb, render.Title, ownTitle);
                    WriteUtf8(writer, sb.ToString());
                    break;
                }

                case Hole.State when render!.State is { } state:
                    writer.Write(StateStart);
                    WriteUtf8(writer, state);
                    writer.Write(StateEnd);
                    break;
            }
        }

        var flush = writer.FlushAsync(context.RequestAborted);
        if (flush.IsCompletedSuccessfully)
        {
            _ = flush.Result;
            return Task.CompletedTask;
        }

        return flush.AsTask();
    }

    // Encodes into the writer's current block, block by block. Encoding.GetBytes(text, writer) asks for one span of the
    // whole text's size, which for a large render is a large array per request instead of the server's pooled blocks.
    private static void WriteUtf8(IBufferWriter<byte> writer, ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            // Room for any one scalar, so every round makes progress; the last one is final, as Encoding.UTF8 is.
            var span = writer.GetSpan(4);
            Utf8.FromUtf16(text, span, out var read, out var written);
            writer.Advance(written);
            text = text[read..];
        }
    }

    private static Layout? BuildRendered(string html, int baseAt, bool reload, int reloadEnd, int titleStart, int titleEnd)
    {
        PageMount mount;
        try
        {
            mount = ServerRenderer.FindMount(html, "app");
        }
        catch (ArgumentException)
        {
            return null;
        }

        // The reload tag goes before the last "</body>" of the rendered page: the page's own when it follows the
        // mount element (the render and its scripts come before it); otherwise it can be one in the render.
        if (reload && reloadEnd < mount.ContentEnd)
        {
            return null;
        }

        var edits = new List<Edit>();
        if (baseAt >= mount.AttributeAt && baseAt < mount.ContentStart)
        {
            return null;
        }

        var scriptsAt = mount.BodyEnd < 0 ? html.Length : mount.BodyEnd;
        if (titleStart >= 0)
        {
            // A title that overlaps the mount element, or with another edit inside it, is left to the string path, which
            // puts the title in before it finds the mount (InjectIntoPage).
            bool Inside(int at) => at > titleStart && at < titleEnd;
            if ((titleStart < mount.ContentEnd && titleEnd > mount.AttributeAt) || Inside(baseAt) || Inside(scriptsAt) || (reload && Inside(reloadEnd)))
            {
                return null;
            }

            edits.Add(new Edit(titleStart, titleEnd - titleStart, Rank.Title, null, Hole.Title));
        }

        // A <base> in the mount element's content is replaced by the render, as InjectIntoPage replaces it.
        if (baseAt >= 0 && (baseAt < mount.AttributeAt || baseAt >= mount.ContentEnd))
        {
            edits.Add(new Edit(baseAt, 0, Rank.PathBase, null, Hole.PathBase));
        }

        edits.Add(new Edit(mount.AttributeAt, 0, Rank.Attribute, " " + ServerRenderer.HydrateAttribute, Hole.None));
        edits.Add(new Edit(mount.ContentStart, mount.ContentEnd - mount.ContentStart, Rank.Html, null, Hole.Html));
        edits.Add(new Edit(scriptsAt, 0, Rank.Scripts, ServerRenderer.HydrateScriptTag, Hole.None));
        edits.Add(new Edit(scriptsAt, 0, Rank.State, null, Hole.State));
        if (reload)
        {
            edits.Add(new Edit(reloadEnd, 0, Rank.Reload, ClientDevServer.ReloadTag, Hole.None));
        }

        return Build(html, edits);
    }

    // Applies the edits (by offset; at the same offset by rank) and merges the text between holes into one part each.
    private static Layout Build(string html, List<Edit> edits)
    {
        edits.Sort(static (a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : a.Rank.CompareTo(b.Rank));
        var parts = new List<Part>();
        var text = new StringBuilder();
        var length = 0L;
        var hasPathBase = false;
        var pos = 0;

        void Flush()
        {
            if (text.Length > 0)
            {
                var bytes = Encoding.UTF8.GetBytes(text.ToString());
                parts.Add(new Part(bytes, Hole.None));
                length += bytes.Length;
                text.Clear();
            }
        }

        foreach (var edit in edits)
        {
            text.Append(html, pos, edit.Offset - pos);
            text.Append(edit.Text);
            if (edit.Hole != Hole.None)
            {
                Flush();
                parts.Add(new Part([], edit.Hole));
                hasPathBase |= edit.Hole == Hole.PathBase;
            }

            pos = edit.Offset + edit.Remove;
        }

        text.Append(html, pos, html.Length - pos);
        Flush();
        return new Layout([.. parts], length, hasPathBase);
    }

    private enum Hole : byte
    {
        None,
        PathBase,
        Html,
        State,
        Title,
    }

    // The order of edits at the same offset: the hydrate scripts and the state go before the reload tag.
    private enum Rank : byte
    {
        PathBase,
        Title,
        Attribute,
        Html,
        Scripts,
        State,
        Reload,
    }

    private readonly record struct Edit(int Offset, int Remove, Rank Rank, string? Text, Hole Hole);

    private readonly record struct Part(byte[] Bytes, Hole Hole);

    private sealed record Layout(Part[] Parts, long Length, bool HasPathBase);
}
