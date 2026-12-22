using System.Collections.Generic;
using System.Linq;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// A reactive cycle next to a 10,000-row keyed list: "Start loop" shows an effect that writes the list it reads. The
/// scheduler stops that effect, the error boundary shows the error, and the list and the counter keep working. The rows
/// are added on demand, so the rest of the page loads as fast as before.
/// </summary>
public sealed class CycleGuardDemo : Component
{
    private readonly Signal<IReadOnlyList<int>> rows = new(System.Array.Empty<int>());
    private readonly Signal<bool> looping = new(false);
    private readonly Signal<int> clicks = new(0);

    protected override Node Build() =>
        Section(Id("cycle-demo"),
            H2("Reactive cycle"),
            Button(Id("cycle-fill"), Type("button"), "Add 10,000 rows",
                OnClick(() => rows.Value = Enumerable.Range(0, 10_000).ToArray())),
            Button(Id("cycle-start"), Type("button"), "Start loop", OnClick(() => looping.Value = true)),
            Button(Id("cycle-count"), Type("button"), "Count", OnClick(() => clicks.Value++)),
            Button(Id("cycle-trim"), Type("button"), "Keep 3 rows", OnClick(() => rows.Value = new[] { 1, 2, 3 })),
            Span(Id("cycle-clicks"), Text(() => clicks.Value.ToString())),
            ErrorBoundary(
                () => Div(When(() => looping.Value, () => Div(new Loop(rows)), () => P(Id("cycle-idle"), "Idle"))),
                error => Div(Id("cycle-error"), Attr("role", "alert"),
                    P(error.Message),
                    Button(Id("cycle-reset"), Type("button"), "Dismiss", OnClick(() => { looping.Value = false; error.Reset(); })))),
            Ul(Id("cycle-rows"), Each(() => rows.Value, i => i, i => Li(i.ToString()))));

    /// <summary>Reads the rows and touches them on every run: a cycle the scheduler has to stop.</summary>
    private sealed class Loop(Signal<IReadOnlyList<int>> rows) : Component
    {
        protected override Node Build()
        {
            _ = new Effect(() =>
            {
                _ = rows.Value;
                rows.Touch();
            });
            return P("Looping");
        }
    }
}
