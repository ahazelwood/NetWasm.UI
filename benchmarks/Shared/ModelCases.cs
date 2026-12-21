using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NetWasm.UI.Reactive;

namespace NetWasmBench;

/// <summary>
/// The edits of the "models" benchmark, shared by WasmBench (Wasmtime, no DOM) and ModelsBench (a browser, real DOM),
/// so both time the same code. Each case edits one of ModelsApp's three lists:
/// - "signal": a Signal&lt;IReadOnlyList&lt;T&gt;&gt; given a copied list with the edit (how an app does it today);
/// - "signal list": a SignalList&lt;T&gt; of plain items, edited in place;
/// - "reactive items": a SignalList&lt;T&gt; of [Reactive] items, the item edited directly.
/// </summary>
public static class ModelCases
{
    public static readonly string[] Names =
    [
        "create, signal", "create, signal list", "create, reactive items",
        "append, signal", "append, signal list",
        "insert middle, signal", "insert middle, signal list",
        "remove middle, signal", "remove middle, signal list",
        "move first to last, signal", "move first to last, signal list",
        "edit one, signal (new item, new list)", "edit one, signal list + Changed", "edit one, reactive items",
    ];

    /// <summary>The id of the element of ModelsApp that shows the case's list.</summary>
    public static string Container(string name) =>
        name.EndsWith("reactive items", StringComparison.Ordinal) ? "live" : name.Contains("signal list") ? "rows" : "plain";

    /// <summary>Empties all three lists, then fills the case's list with n rows (except for "create", which starts empty).</summary>
    public static void Prepare(ModelsApp app, string name, int n)
    {
        Scheduler.Batch(() =>
        {
            app.Plain.Value = Array.Empty<ModelItem>();
            app.Rows.Clear();
            app.Live.Clear();
        });

        if (name.StartsWith("create", StringComparison.Ordinal))
        {
            return;
        }

        Scheduler.Batch(() =>
        {
            switch (Container(name))
            {
                case "plain":
                    app.Plain.Value = Plain(n);
                    break;
                case "rows":
                    app.Rows.ReplaceAll(Plain(n));
                    break;
                default:
                    app.Live.ReplaceAll(Live(n));
                    break;
            }
        });
    }

    /// <summary>The edit, as one update (an event handler's batch).</summary>
    public static void Run(ModelsApp app, string name, int n) => Scheduler.Batch(() =>
    {
        var mid = n / 2;
        switch (name)
        {
            case "create, signal": app.Plain.Value = Plain(n); break;
            case "create, signal list": app.Rows.ReplaceAll(Plain(n)); break;
            case "create, reactive items": app.Live.ReplaceAll(Live(n)); break;
            case "append, signal": app.Plain.Value = With(app.Plain.Peek(), l => l.Add(new ModelItem(-1, "new"))); break;
            case "append, signal list": app.Rows.Add(new ModelItem(-1, "new")); break;
            case "insert middle, signal": app.Plain.Value = With(app.Plain.Peek(), l => l.Insert(mid, new ModelItem(-1, "new"))); break;
            case "insert middle, signal list": app.Rows.Insert(mid, new ModelItem(-1, "new")); break;
            case "remove middle, signal": app.Plain.Value = With(app.Plain.Peek(), l => l.RemoveAt(mid)); break;
            case "remove middle, signal list": app.Rows.RemoveAt(mid); break;
            case "move first to last, signal":
                app.Plain.Value = With(app.Plain.Peek(), l =>
                {
                    var first = l[0];
                    l.RemoveAt(0);
                    l.Add(first);
                });
                break;
            case "move first to last, signal list": app.Rows.Move(0, n - 1); break;
            case "edit one, signal (new item, new list)": app.Plain.Value = With(app.Plain.Peek(), l => l[mid] = new ModelItem(mid, "edited")); break;
            case "edit one, signal list + Changed":
                app.Rows.Peek(mid).Title = "edited";
                app.Rows.Changed(mid);
                break;
            case "edit one, reactive items": app.Live.Peek(mid).Title = "edited"; break;
            default: throw new ArgumentException("Unknown case: " + name);
        }
    });

    /// <summary>The titles the case's list should show, one per line, for checking the DOM.</summary>
    public static string Expected(ModelsApp app, string name)
    {
        var b = new StringBuilder();
        switch (Container(name))
        {
            case "plain":
                foreach (var item in app.Plain.Peek())
                {
                    b.Append(item.Title).Append('\n');
                }

                break;
            case "rows":
                foreach (var item in app.Rows.Peek())
                {
                    b.Append(item.Title).Append('\n');
                }

                break;
            default:
                foreach (var item in app.Live.Peek())
                {
                    b.Append(item.Title).Append('\n');
                }

                break;
        }

        return b.ToString();
    }

    /// <summary>The number of rows the case's list should have after the edit.</summary>
    public static int ExpectedCount(string name, int n) =>
        name.StartsWith("append", StringComparison.Ordinal) || name.StartsWith("insert", StringComparison.Ordinal) ? n + 1
        : name.StartsWith("remove", StringComparison.Ordinal) ? n - 1 : n;

    public static int Count(ModelsApp app, string name) => Container(name) switch
    {
        "plain" => app.Plain.Peek().Count,
        "rows" => app.Rows.Peek().Count,
        _ => app.Live.Peek().Count,
    };

    private static ModelItem[] Plain(int n)
    {
        var items = new ModelItem[n];
        for (var i = 0; i < n; i++)
        {
            items[i] = new ModelItem(i, "row " + i.ToString(CultureInfo.InvariantCulture));
        }

        return items;
    }

    private static LiveItem[] Live(int n)
    {
        var items = new LiveItem[n];
        for (var i = 0; i < n; i++)
        {
            items[i] = new LiveItem(i, "row " + i.ToString(CultureInfo.InvariantCulture));
        }

        return items;
    }

    // A copied list with one edit: what an app gives a Signal<IReadOnlyList<T>> today.
    private static List<ModelItem> With(IReadOnlyList<ModelItem> items, Action<List<ModelItem>> edit)
    {
        var copy = new List<ModelItem>(items.Count + 1);
        for (var i = 0; i < items.Count; i++)
        {
            copy.Add(items[i]);
        }

        edit(copy);
        return copy;
    }
}
