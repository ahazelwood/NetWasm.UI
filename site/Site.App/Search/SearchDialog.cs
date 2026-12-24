using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Site.Search;

/// <summary>
/// The search dialog. Docs pages ship no Wasm: site.js loads the client the first time someone opens search (the
/// button, Ctrl+K or /), mounts this island into <c>#search-root</c> and opens it.
/// </summary>
public sealed class SearchDialog : Component
{
    /// <summary>Whether the dialog shows. The client's <c>openSearch</c> export sets it.</summary>
    public static readonly Signal<bool> Open = new(false);

    protected override Node Build()
    {
        var index = new Signal<SearchIndex?>(null);
        var failed = new Signal<bool>(false);
        var query = new Signal<string>("");
        var selected = new Signal<int>(0);
        var hits = new Computed<IReadOnlyList<Hit>>(() => index.Value is { } i ? i.Find(query.Value) : Array.Empty<Hit>());

        _ = Load(index, failed);

        void Go(int at)
        {
            var list = hits.Value;
            if (at >= 0 && at < list.Count)
            {
                Open.Value = false;
                SiteHost.Current.Navigate(list[at].Url);
            }
        }

        return Div(
            Class("search"),
            Attr("hidden", () => Open.Value ? null : ""),
            Div(Class("search-backdrop"), OnClick(() => Open.Value = false)),
            Div(
                Class("search-panel"),
                Attr("role", "dialog"),
                Attr("aria-modal", "true"),
                Attr("aria-label", "Search the docs"),
                Div(
                    Class("search-bar"),
                    Input(
                        Id("search-input"),
                        Type("search"),
                        Placeholder("Search the docs"),
                        Attr("autocomplete", "off"),
                        Attr("spellcheck", "false"),
                        Attr("aria-controls", "search-results"),
                        Value(() => query.Value),
                        OnInput(e =>
                        {
                            query.Value = e.Value;
                            selected.Value = 0;
                        }),
                        OnKeyDown(e =>
                        {
                            switch (e.Key)
                            {
                                case "Escape":
                                    Open.Value = false;
                                    break;
                                case "ArrowDown":
                                    selected.Value = Math.Min(selected.Value + 1, hits.Value.Count - 1);
                                    break;
                                case "ArrowUp":
                                    selected.Value = Math.Max(selected.Value - 1, 0);
                                    break;
                                case "Enter":
                                    Go(selected.Value);
                                    break;
                            }
                        })),
                    Button(Class("search-close"), Type("button"), Attr("aria-label", "Close search"), OnClick(() => Open.Value = false), "Esc")),
                When(
                    () => query.Value.Trim().Length == 0,
                    () => P(Class("search-note"), Text(() => failed.Value ? "Search is unavailable right now." : "Type to search every guide.")),
                    () => Div(When(
                        () => hits.Value.Count == 0,
                        () => P(Class("search-note"), Text(() => index.Value is null && !failed.Value ? "Loading…" : "No results for “" + query.Value.Trim() + "”.")),
                        () => Ul(
                            Id("search-results"),
                            Class("search-results"),
                            Each(
                                () => hits.Value,
                                static h => h.Url,
                                h => Li(A(
                                    Href(h.Url),
                                    Class(() => IndexOf(hits.Value, h) == selected.Value ? "hit selected" : "hit"),
                                    OnClick(() => Open.Value = false),
                                    Span(Class("hit-title"), h.Heading.Length == 0 ? h.Page : h.Page + " › " + h.Heading),
                                    Span(Class("hit-text"), h.Snippet)))))))),
                P(Class("search-keys"), El("kbd", "↑"), El("kbd", "↓"), " to move, ", El("kbd", "Enter"), " to open, ", El("kbd", "Esc"), " to close")));
    }

    private static int IndexOf(IReadOnlyList<Hit> list, Hit hit)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], hit))
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task Load(Signal<SearchIndex?> index, Signal<bool> failed)
    {
        try
        {
            var text = await SiteHost.Current.FetchText(SearchIndex.Path);
            Scheduler.Batch(() => index.Value = SearchIndex.Parse(text));
        }
        catch (Exception)
        {
            Scheduler.Batch(() => failed.Value = true);
        }
    }
}
