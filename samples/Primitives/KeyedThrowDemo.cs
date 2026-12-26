using System;
using System.Collections.Generic;
using System.Linq;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Two keyed lists of the same items, in which a row can fail to draw: one of <c>Each</c>, and one of template rows, which
/// take a new item in place. The row that throws is left out, the others show the new list, and the next change tries
/// it again. <c>App.OnError</c> is set on the first click, so the other demos of the page keep the default.
/// </summary>
public sealed class KeyedThrowDemo : Component
{
    private sealed record Item(int Id, string Text);

    private static readonly Template RowTemplate = new("<li><!--$--></li>");

    private readonly Signal<IReadOnlyList<Item>> items = new(Array.Empty<Item>());
    private readonly Signal<string> errors = new("");
    private int bad;

    protected override Node Build() =>
        Section(Id("throw-demo"),
            H2("Rows that throw"),
            Button(Id("throw-add"), Type("button"), "Add 3 rows, row 2 throws", OnClick(() => Show("a", 2))),
            Button(Id("throw-change"), Type("button"), "New items, row 1 throws", OnClick(() => Show("b", 1))),
            Button(Id("throw-fix"), Type("button"), "The same items, none throws", OnClick(() =>
            {
                bad = 0;
                items.Value = items.Value.ToArray();
            })),
            Span(Id("throw-errors"), Text(() => errors.Value)),
            Ul(Id("throw-each"), Each(items, item => item.Id, item => Li(Check(item)))),
            Ul(Id("throw-rows"), TemplateRuntime.Rows(() => (IReadOnlySignal<IReadOnlyList<Item>>)items, item => item.Id, RowTemplate, 1,
                null, (row, item) => row.Text(0, 1, Check(item)))));

    private void Show(string version, int throws)
    {
        // Peek, as the handler runs inside the list's effect: reading Value there would make every error run the list again.
        // The full name, because App is this sample's own component.
        NetWasm.UI.App.OnError = ex => errors.Value = errors.Peek() + ex.Message + ";";
        bad = throws;
        items.Value = Enumerable.Range(1, 3).Select(id => new Item(id, id + version)).ToArray();
    }

    private string Check(Item item) =>
        item.Id == bad ? throw new InvalidOperationException("row " + item.Text) : item.Text;
}
