using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Server;

/// <summary>
/// Preview. Renders a NetWasm.UI app to HTML on the server, for the browser app to hydrate: the page shows the
/// content at once, and the app takes the server's DOM over when it starts instead of building its own. Works on
/// .NET (ASP.NET Core, see <c>MapNetWasmUI</c> in NwUi.AspNetCore) and in a NetWasm wasi:http service.
/// </summary>
/// <remarks>
/// <para>
/// The render runs the app's components as the browser does, with the router at <see cref="ServerRenderOptions.Path"/>.
/// <c>OnMount</c> callbacks and timers do not run (they run in the browser). Resources do load; the render waits
/// until they have (or <see cref="ServerRenderOptions.Timeout"/> passed), and the data of keyed resources
/// (<c>Resource.Create(key, fetcher, serialize, deserialize)</c>) goes into the page, so the browser app starts with
/// it instead of loading it again.
/// </para>
/// <para>
/// In a NetWasm server, NetWasm.UI's renderer is global (one app per Wasm instance); on .NET each render has its own
/// runtime state (renderer, scheduler, router, ids), and signals belong to the render they are used in (see
/// docs/ssr.md, "State ownership"). Calls to <see cref="RenderAsync"/> in one process run one at a time (ASP.NET
/// Core's <c>MapNetWasmUI</c> runs renders concurrently, behind a per-app limit; see <c>AddNetWasmUI</c>). A
/// render that waits longer than <see cref="ServerRenderOptions.QueueTimeout"/> for its turn is skipped
/// (<see cref="ServerRenderResult.Rendered"/> is false), and the browser renders that page.
/// </para>
/// <para>
/// <c>wasmtime serve</c> runs one request per instance at a time and reuses the instance for later requests: each
/// render resets the global state, and loads that land after their render ended are dropped (see docs/ssr.md,
/// "NetWasm servers under wasmtime serve").
/// </para>
/// </remarks>
public static class ServerRenderer
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    // hydrate.js (NwUi.Browser's hydration code) in a <script>: the browser app calls it when it mounts into a
    // server-rendered element.
    private static readonly Lazy<string> HydrateScript = new(static () => "<script>" + LoadHydrateScript() + "</script>");

    /// <summary>The attribute <see cref="InjectIntoPage"/> puts on the mount element; the browser app hydrates an element that has it.</summary>
    public const string HydrateAttribute = "data-nwui-hydrate";

    /// <summary>Renders the component <paramref name="root"/> creates and returns its HTML and transfer state.</summary>
    /// <param name="root">Creates the root component. It is called for this render, after the router is set up.</param>
    /// <param name="options">The request path, base path, services and timeout; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels waiting for the render's turn and for its resources.</param>
    public static async Task<ServerRenderResult> RenderAsync(
        Func<Component> root,
        ServerRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (root is null)
        {
            throw new ArgumentNullException(nameof(root));
        }

        options ??= new ServerRenderOptions();
        if (!await Gate.WaitAsync(options.QueueTimeout, cancellationToken).ConfigureAwait(false))
        {
            return new ServerRenderResult(string.Empty, null, timedOut: false, rendered: false);
        }

        try
        {
#if NETWASM
            // A wasi component runs on one thread; continuations come back on it.
            return await RenderCore(root, options, cancellationToken);
#else
            return await RenderIsolatedAsync(root, options, cancellationToken).ConfigureAwait(false);
#endif
        }
        finally
        {
            Gate.Release();
        }
    }

#if !NETWASM
    /// <summary>
    /// One render with its own <see cref="RenderState"/>, without the gate (tests run two of these interleaved): returns
    /// its result as soon as it is ready (see <see cref="StartIsolated"/>). An error after the result (from its unmount,
    /// or a callback posted to it) goes to standard error.
    /// </summary>
    internal static Task<ServerRenderResult> RenderIsolatedAsync(Func<Component> root, ServerRenderOptions options, CancellationToken cancellationToken = default)
    {
        var run = StartIsolated(root, options, cancellationToken);
        _ = run.Completion.ContinueWith(static t => ErrorHandling.Unobserved(t.Exception!.InnerException!), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return run.Result;
    }

    /// <summary>
    /// Starts one render with its own <see cref="RenderState"/>. Its continuations run one at a time on a
    /// <see cref="SerialContext"/>, which binds the state while they run. <see cref="SerialRun{T}.Completion"/> completes
    /// once the loads it started have finished too (after a timeout, a cancellation or an error, those that ignore
    /// cancellation run on): then no code of the render can run, and the state goes back for the next render, cleared.
    /// It faults with what the render's unmount threw (<c>OnCleanup</c> callbacks, disposed services), after the state
    /// went back. NwUi.AspNetCore holds the request (its services) and the render's permit until then.
    /// </summary>
    /// <param name="root">Creates the component to render.</param>
    /// <param name="options">How to render it.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <param name="unobserved">
    /// Gets the render's errors that nothing handled and nothing can rethrow (see <c>ErrorHandling.Unobserved</c>), which
    /// otherwise go to standard error: NwUi.AspNetCore logs them. It is called with <paramref name="unobservedTarget"/>,
    /// so a caller can pass a static callback instead of allocating a closure for every render.
    /// </param>
    /// <param name="unobservedTarget">The first argument of <paramref name="unobserved"/>; both or neither.</param>
    internal static SerialRun<ServerRenderResult> StartIsolated(
        Func<Component> root,
        ServerRenderOptions options,
        CancellationToken cancellationToken = default,
        Action<object, Exception>? unobserved = null,
        object? unobservedTarget = null)
    {
        var state = RenderState.Rent();
        state.UnobservedError = unobserved;
        state.UnobservedErrorTarget = unobservedTarget;
        var run = SerialContext.Start(state, () => RenderCore(root, options, cancellationToken));
        return new SerialRun<ServerRenderResult>(run.Result, ReturnWhenDone(state, run.Completion));
    }

    /// <summary>
    /// Lets up to <paramref name="renders"/> concurrent isolated renders (see <see cref="StartIsolated"/>) reuse their
    /// runtime state instead of allocating it: NwUi.AspNetCore calls it with an app's permit limit. It never shrinks;
    /// states are kept only once renders have used them.
    /// </summary>
    internal static void ReserveConcurrentRenders(int renders) => RenderState.EnsurePoolCapacity(renders);

    private static async Task ReturnWhenDone(RenderState state, Task completion)
    {
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch (Exception ex) when (state.CleanupError is { } cleanup)
        {
            // A render whose context failed is not reused; both errors are reported.
            throw new AggregateException(ex, cleanup);
        }

        // A render whose context failed is not reused; one whose unmount threw is: Return clears everything.
        var error = state.CleanupError;
        RenderState.Return(state);
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    /// <summary>A render on <paramref name="state"/>, which the caller owns; returns once it is done (see <see cref="StartIsolated"/>).</summary>
    internal static Task<ServerRenderResult> RenderOnAsync(RenderState state, Func<Component> root, ServerRenderOptions options, CancellationToken cancellationToken = default) =>
        SerialContext.Run(state, () => RenderCore(root, options, cancellationToken));
#endif

    private static async Task<ServerRenderResult> RenderCore(Func<Component> root, ServerRenderOptions options, CancellationToken cancellationToken)
    {
        var host = new HtmlDomHost { Page = options.Page, BasePath = options.BasePath };
#if NETWASM
        // One app per Wasm instance: the render uses (and resets) the global state.
        ResetGlobals();
#endif
        try
        {
            Timers.Schedule = static (_, _) => { };
            Renderer.Initialize(host);
            var history = new MemoryHistory(string.IsNullOrEmpty(options.Path) ? "/" : options.Path);
            Router.Install(history, options.BasePath);
            ServerRendering.Active = true;
            TransferState.BeginRecording();
            var idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ServerRendering.Idle = () => idle.TrySetResult(true);

            var component = root() ?? throw new InvalidOperationException("The root factory returned null.");
            if (options.Services is { } services)
            {
                App.Mount(component, "#app", services);
            }
            else
            {
                App.Mount(component, "#app");
            }

            var timedOut = false;
            if (ServerRendering.PendingLoads > 0)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(options.Timeout);
                var expired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (timeout.Token.Register(() => expired.TrySetResult(true)))
                {
                    // A load that finishes can start others (a resource that depends on another), so wait until none is left.
                    while (ServerRendering.PendingLoads > 0)
                    {
                        if (await Task.WhenAny(idle.Task, expired.Task) == expired.Task)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            timedOut = true;
                            break;
                        }

                        idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                }
            }

            var html = host.Html();
            var state = TransferState.EndRecording();
            // Read after the loads: a PageTitle from loaded data sets it last, as in the browser.
            return new ServerRenderResult(html, state, timedOut, title: history.Title);
        }
        finally
        {
            Exception? cleanup;
            try
            {
                ServerRendering.Active = false;
                cleanup = Unmount();
            }
            catch (Exception ex)
            {
                cleanup = ex;
            }

            if (cleanup is not null)
            {
                // The render's result (or its exception) is what the caller gets; a cleanup error is reported apart, so
                // it never hides a render error. On .NET it faults the render's Completion (see ReturnWhenDone).
#if NETWASM
                ErrorHandling.Unobserved(cleanup);
#else
                RenderState.Current.CleanupError = cleanup;
#endif
            }

#if NETWASM
            ResetGlobals();
#endif
        }
    }

#if !NETWASM
    [ThreadStatic]
#endif
    private static System.Collections.Generic.List<Exception>? cleanupErrors;

    private static readonly Action<Exception> CollectCleanupError = static ex => (cleanupErrors ??= new()).Add(ex);

    /// <summary>
    /// Unmounts the render's app and returns what its cleanups threw: the one error, all of them in an
    /// <see cref="AggregateException"/>, or null. Every cleanup runs, not only those before the first error. An app that
    /// set <see cref="App.OnError"/> gets the errors there instead.
    /// </summary>
    private static Exception? Unmount()
    {
        if (ErrorHandling.Global is not null)
        {
            App.Unmount();
            return null;
        }

        // Unmount runs synchronously on this thread, so the collected errors are this render's.
        cleanupErrors = null;
        ErrorHandling.Global = CollectCleanupError;
        try
        {
            App.Unmount();
        }
        finally
        {
            ErrorHandling.Global = null;
        }

        var errors = cleanupErrors;
        cleanupErrors = null;
        return errors is null ? null : errors.Count == 1 ? errors[0] : new AggregateException(errors);
    }

    private static string LoadHydrateScript()
    {
        using var stream = typeof(ServerRenderer).Assembly.GetManifestResourceStream("NetWasm.UI.Server.hydrate.js")
            ?? throw new InvalidOperationException("hydrate.js is not embedded.");
        using var reader = new System.IO.StreamReader(stream);
        return MinifyScript(reader.ReadToEnd());
    }

    // Drops whole-line // comments, indentation and blank lines; hydrate.js keeps every statement on lines of its own.
    internal static string MinifyScript(string source)
    {
        var sb = new StringBuilder(source.Length);
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.Trim(' ', '\t', '\r');
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            sb.Append(line).Append('\n');
        }

        return sb.ToString();
    }

#if NETWASM
    private static void ResetGlobals()
    {
        Router.Reset();
        Renderer.Reset();
        Scheduler.Reset();
        ErrorHandling.Reset();
        Timers.Reset();
        TransferState.Reset();
        ServerRendering.Reset();
    }
#endif

    /// <summary>
    /// Puts a render into a page: the element with the id of <paramref name="selector"/> (<c>#app</c>) gets
    /// <see cref="ServerRenderResult.Html"/> as its content and the <see cref="HydrateAttribute"/>, and the transfer
    /// state goes into a <c>&lt;script type="application/json" id="nwui-state"&gt;</c> before <c>&lt;/body&gt;</c>, after
    /// an inline script that hydrates the page (with a Content-Security-Policy, allow it by its hash or
    /// <c>'unsafe-inline'</c>). A title the render set (a route's title or a <c>PageTitle</c>) replaces the page's
    /// <c>&lt;title&gt;</c>, as prerendering does. A result that was not <see cref="ServerRenderResult.Rendered"/> leaves
    /// the page as it is.
    /// </summary>
    /// <param name="page">The page's HTML (index.html).</param>
    /// <param name="result">The render.</param>
    /// <param name="selector">An id selector (<c>#app</c>) for the element the app mounts into.</param>
    /// <exception cref="ArgumentException">The selector is not an id selector, or the page has no such element.</exception>
    public static string InjectIntoPage(string page, ServerRenderResult result, string selector = "#app")
    {
        if (page is null)
        {
            throw new ArgumentNullException(nameof(page));
        }

        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        if (selector is null || selector.Length < 2 || selector[0] != '#')
        {
            throw new ArgumentException("Use an id selector such as #app.", nameof(selector));
        }

        if (!result.Rendered)
        {
            return page;
        }

        // The title goes in first, so the mount is found in the page as it is written.
        page = WithTitle(page, result.Title);
        var mount = FindMount(page, selector.Substring(1));
        var sb = new StringBuilder(page.Length + result.Html.Length + (result.State?.Length ?? 0) + HydrateScriptTag.Length + 96);
        sb.Append(page, 0, mount.AttributeAt).Append(' ').Append(HydrateAttribute)
            .Append(page, mount.AttributeAt, mount.ContentStart - mount.AttributeAt);
        sb.Append(result.Html);
        var scriptsAt = mount.BodyEnd < 0 ? page.Length : mount.BodyEnd;
        sb.Append(page, mount.ContentEnd, scriptsAt - mount.ContentEnd).Append(HydrateScriptTag);
        if (result.State is { } state)
        {
            sb.Append(StateScriptStart).Append(state).Append(StateScriptEnd);
        }

        sb.Append(page, scriptsAt, page.Length - scriptsAt);
        return sb.ToString();
    }

    /// <summary>The start of the element that keeps the page's own title next to a render's (see <see cref="WithTitle"/>).</summary>
    internal const string TitleMetaStart = "<meta name=\"nwui-title\" content=\"";

    internal const string TitleMetaEnd = "\">";

    /// <summary>
    /// The page's <c>&lt;title&gt;</c> element as prerender.mjs finds it: the first <c>&lt;title&gt;</c> and the
    /// <c>&lt;/title&gt;</c> after it, case ignored. <c>Start</c> is -1 when the page has none.
    /// </summary>
    internal static (int Start, int OwnStart, int OwnEnd, int End) FindTitle(string page)
    {
        const string open = "<title>";
        const string close = "</title>";
        var start = page.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return (-1, -1, -1, -1);
        }

        var ownStart = start + open.Length;
        var ownEnd = page.IndexOf(close, ownStart, StringComparison.OrdinalIgnoreCase);
        return ownEnd < 0 ? (-1, -1, -1, -1) : (start, ownStart, ownEnd, ownEnd + close.Length);
    }

    /// <summary>
    /// The page with <paramref name="title"/> in its <c>&lt;title&gt;</c>, and the page's own title after it in
    /// <c>&lt;meta name="nwui-title"&gt;</c>, which the browser app restores when no title applies: the output of
    /// prerender.mjs. A null or empty title, or a page without a <c>&lt;title&gt;</c>, leaves the page as it is.
    /// </summary>
    internal static string WithTitle(string page, string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return page;
        }

        var (start, ownStart, ownEnd, end) = FindTitle(page);
        if (start < 0)
        {
            return page;
        }

        var sb = new StringBuilder(page.Length + title.Length + TitleMetaStart.Length + 16);
        sb.Append(page, 0, start);
        AppendTitle(sb, title, page.AsSpan(ownStart, ownEnd - ownStart));
        sb.Append(page, end, page.Length - end);
        return sb.ToString();
    }

    /// <summary>
    /// Writes <c>&lt;title&gt;</c> with <paramref name="title"/> as text, then the meta with <paramref name="own"/>, the
    /// page's title as written (already HTML, so only its quotes are escaped for the attribute, as prerender.mjs does).
    /// </summary>
    internal static void AppendTitle(StringBuilder sb, string title, ReadOnlySpan<char> own)
    {
        sb.Append("<title>");
        HtmlText.EscapeText(sb, title);
        sb.Append("</title>").Append(TitleMetaStart);
        foreach (var c in own)
        {
            if (c == '"')
            {
                sb.Append("&quot;");
            }
            else
            {
                sb.Append(c);
            }
        }

        sb.Append(TitleMetaEnd);
    }

    /// <summary>The inline script <see cref="InjectIntoPage"/> puts before <c>&lt;/body&gt;</c>.</summary>
    internal static string HydrateScriptTag => HydrateScript.Value;

    internal const string StateScriptStart = "<script type=\"application/json\" id=\"" + TransferState.ElementId + "\">";

    internal const string StateScriptEnd = "</script>";

    /// <summary>
    /// Where <see cref="InjectIntoPage"/> edits a page: the hydrate attribute goes in at <see cref="PageMount.AttributeAt"/>,
    /// the render replaces <c>[ContentStart, ContentEnd)</c> and the scripts go in at <see cref="PageMount.BodyEnd"/>
    /// (the page's end when it is -1).
    /// </summary>
    /// <exception cref="ArgumentException">The page has no element with the id, or it has no end tag.</exception>
    internal static PageMount FindMount(string page, string id)
    {
        var (start, openEnd, tag) = FindElementById(page, id);
        if (start < 0)
        {
            throw new ArgumentException($"The page has no element with id=\"{id}\".", "selector");
        }

        var close = FindClose(page, tag, openEnd);
        if (close < 0)
        {
            throw new ArgumentException($"The element with id=\"{id}\" has no end tag.", "selector");
        }

        // Before the tag's '>' (or "/>"): " data-nwui-hydrate".
        var attrAt = page[openEnd - 2] == '/' ? openEnd - 2 : openEnd - 1;
        // The last "</body" after the element; one that starts before its end tag cannot reach past that '<'.
        var body = HtmlTemplate.LastIndexOfAsciiIgnoreCase(page, "</body");
        return new PageMount(attrAt, openEnd, close, body >= close ? body : -1);
    }

    // Finds the start tag with id="<id>": its start, the index after its '>', and its tag name.
    private static (int Start, int OpenEnd, string Tag) FindElementById(string page, string id)
    {
        var i = 0;
        while ((i = page.IndexOf('<', i)) >= 0)
        {
            if (string.CompareOrdinal(page, i, "<!--", 0, 4) == 0)
            {
                var endComment = CommentEnd(page, i);
                if (endComment < 0)
                {
                    break;
                }

                i = endComment;
                continue;
            }

            var p = i + 1;
            if (p >= page.Length || !IsAsciiLetter(page[p]))
            {
                i++;
                continue;
            }

            var nameStart = p;
            while (p < page.Length && !IsSpace(page[p]) && page[p] != '>' && page[p] != '/')
            {
                p++;
            }

            var tag = HtmlTemplate.ToLowerAscii(page.Substring(nameStart, p - nameStart));
            var found = false;
            while (p < page.Length && page[p] != '>')
            {
                if (IsSpace(page[p]) || page[p] == '/')
                {
                    p++;
                    continue;
                }

                var attrStart = p;
                while (p < page.Length && !IsSpace(page[p]) && page[p] != '>' && page[p] != '=' && page[p] != '/')
                {
                    p++;
                }

                var name = page.Substring(attrStart, p - attrStart);
                string? value = null;
                if (p < page.Length && page[p] == '=')
                {
                    p++;
                    if (p < page.Length && page[p] is '"' or '\'')
                    {
                        var quote = page[p];
                        var endQuote = page.IndexOf(quote, p + 1);
                        if (endQuote < 0)
                        {
                            return (-1, -1, "");
                        }

                        value = page.Substring(p + 1, endQuote - p - 1);
                        p = endQuote + 1;
                    }
                    else
                    {
                        var valueStart = p;
                        while (p < page.Length && !IsSpace(page[p]) && page[p] != '>')
                        {
                            p++;
                        }

                        value = page.Substring(valueStart, p - valueStart);
                    }
                }

                if (value == id && HtmlTemplate.EqualsAsciiIgnoreCase(name, "id"))
                {
                    found = true;
                }
            }

            if (p >= page.Length)
            {
                break;
            }

            if (found)
            {
                return (i, p + 1, tag);
            }

            // What a script or style holds is not markup: id="app" in a script's string is not the mount element.
            i = IsRawTextTag(tag) ? SkipRawText(page, tag, p + 1) : p + 1;
        }

        return (-1, -1, "");
    }

    // Elements whose content the HTML parser reads as text up to their end tag: tags and comments in it are text.
    private static bool IsRawTextTag(string lowerTag) => lowerTag is "script" or "style" or "textarea" or "title";

    // The index of the end tag of a raw text element whose content starts at `from`, or the page's end without one
    // (as the parser, which then takes the rest of the page as its text). Each step moves forward, so a page is
    // scanned once whatever its scripts hold.
    private static int SkipRawText(string page, string lowerTag, int from)
    {
        var i = from;
        while ((i = page.IndexOf("</", i, StringComparison.Ordinal)) >= 0)
        {
            var after = i + 2 + lowerTag.Length;
            if (MatchesAt(page, i + 2, lowerTag) && (after >= page.Length || IsSpace(page[after]) || page[after] is '>' or '/'))
            {
                return i;
            }

            i += 2;
        }

        return page.Length;
    }

    // The index of the end tag that closes an element of `tag` whose content starts at `from`, counting nested ones.
    // Comments and the content of scripts and styles are skipped: a "</div>" in them closes nothing.
    private static int FindClose(string page, string tag, int from)
    {
        if (IsRawTextTag(tag))
        {
            var end = SkipRawText(page, tag, from);
            return end < page.Length ? end : -1;
        }

        var depth = 1;
        var i = from;
        while ((i = page.IndexOf('<', i)) >= 0)
        {
            if (string.CompareOrdinal(page, i, "<!--", 0, 4) == 0)
            {
                var endComment = CommentEnd(page, i);
                if (endComment < 0)
                {
                    return -1;
                }

                i = endComment;
                continue;
            }

            if (RawTextStartAt(page, i) is { } raw)
            {
                i = SkipRawText(page, raw.Tag, raw.ContentStart);
                continue;
            }

            var isClose = i + 1 < page.Length && page[i + 1] == '/';
            var nameAt = isClose ? i + 2 : i + 1;
            if (MatchesAt(page, nameAt, tag))
            {
                var after = nameAt + tag.Length;
                if (after < page.Length && (IsSpace(page[after]) || page[after] == '>' || page[after] == '/'))
                {
                    if (isClose)
                    {
                        if (--depth == 0)
                        {
                            return i;
                        }
                    }
                    else
                    {
                        depth++;
                    }
                }
            }

            // A start tag is skipped to its '>', so a '<' in a quoted attribute value (title="<script>") starts nothing.
            if (!isClose && nameAt < page.Length && IsAsciiLetter(page[nameAt]))
            {
                i = TagEnd(page, i);
                continue;
            }

            i++;
        }

        return -1;
    }

    // The index after the comment that starts at `at` ("<!--"), or -1 when it never ends. "<!-->" and "<!--->" are
    // empty comments, as the HTML parser reads them, not the start of one that runs to the next "-->".
    private static int CommentEnd(string page, int at)
    {
        var p = at + 4;
        if (p < page.Length && page[p] == '>')
        {
            return p + 1;
        }

        if (p + 1 < page.Length && page[p] == '-' && page[p + 1] == '>')
        {
            return p + 2;
        }

        var end = page.IndexOf("-->", p, StringComparison.Ordinal);
        return end < 0 ? -1 : end + 3;
    }

    // The index after the '>' that ends the start tag at `at`, past quoted attribute values; the page's end when none does.
    // Each character is read once. A quote starts a value only after '=', as in the parser; elsewhere it is part of a name.
    private static int TagEnd(string page, int at)
    {
        var afterEquals = false;
        for (var p = at + 1; p < page.Length; p++)
        {
            var c = page[p];
            if (c == '>')
            {
                return p + 1;
            }

            if (afterEquals && c is '"' or '\'')
            {
                var endQuote = page.IndexOf(c, p + 1);
                if (endQuote < 0)
                {
                    return page.Length;
                }

                p = endQuote;
                afterEquals = false;
                continue;
            }

            if (c == '=')
            {
                afterEquals = true;
            }
            else if (!IsSpace(c))
            {
                afterEquals = false;
            }
        }

        return page.Length;
    }

    // The raw text element whose start tag is at `at`, and where its content starts; null for any other markup.
    private static (string Tag, int ContentStart)? RawTextStartAt(string page, int at) =>
        RawTextStartAt(page, at, "script") ?? RawTextStartAt(page, at, "style") ?? RawTextStartAt(page, at, "textarea") ?? RawTextStartAt(page, at, "title");

    private static (string Tag, int ContentStart)? RawTextStartAt(string page, int at, string lowerTag)
    {
        var after = at + 1 + lowerTag.Length;
        if (after >= page.Length || !MatchesAt(page, at + 1, lowerTag) || !(IsSpace(page[after]) || page[after] is '>' or '/'))
        {
            return null;
        }

        // TagEnd, not the next '>': a quoted '>' in an attribute (<script data-x="a>b">) doesn't end the start tag, so the
        // raw text starts where the parser starts it.
        return (lowerTag, TagEnd(page, at));
    }

    private static bool MatchesAt(string s, int at, string lowerValue)
    {
        if (at + lowerValue.Length > s.Length)
        {
            return false;
        }

        for (var j = 0; j < lowerValue.Length; j++)
        {
            var c = s[at + j];
            if ((c is >= 'A' and <= 'Z' ? (char)(c + 32) : c) != lowerValue[j])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
}
