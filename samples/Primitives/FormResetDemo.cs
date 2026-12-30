using NetWasm.UI;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace Primitives;

/// <summary>
/// Controls that keep their value in a signal and follow their form's reset (<see cref="Html.OnFormReset"/>): one in the
/// form, one tied to it with the <c>form</c> attribute, one tied to a form that doesn't exist, and one in another form.
/// The last form listens for itself. The log is what the E2E tests read.
/// </summary>
public sealed class FormResetDemo : Component
{
    private readonly Signal<string> log = new("");
    private readonly Signal<bool> keep = new(false);
    private readonly Signal<bool> shown = new(true);

    protected override Node Build()
    {
        Element form = null!;
        // A script reads a control's name as a property of its form: self.form is this input.
        var self = Form(Id("fr-self"), Input(Attr("name", "form"), Attr("aria-label", "Form name")));
        OnFormReset(self, () => Log("fr-self"));
        return Section(Id("form-reset-demo"),
            H2("Form reset"),
            form = Form(Id("fr-form"),
                On("reset", e =>
                {
                    if (keep.Value)
                    {
                        e.PreventDefault();
                    }
                }),
                Input(Id("fr-text"), Attr("name", "text"), Attr("value", "start"), Attr("aria-label", "Text")),
                When(() => shown.Value, () => new Stars("fr-stars", Log).Render()),
                new Stars("fr-dangling", Log, form: "fr-missing"),
                Button(Id("fr-reset"), Type("reset"), "Reset")),
            new Stars("fr-outside", Log, form: "fr-form"),
            Form(Id("fr-other"), new Stars("fr-other-stars", Log)),
            self,
            Button(Id("fr-code"), Type("button"), "Reset in code", OnClick(() => form.Call("reset"))),
            Button(Id("fr-keep"), Type("button"), "Prevent resets", OnClick(() => keep.Value = true)),
            Button(Id("fr-hide"), Type("button"), "Remove the first stars", OnClick(() => shown.Value = false)),
            Pre(Id("fr-log"), Text(() => log.Value)));
    }

    private void Log(string line) => log.Value += line + "\n";

    /// <summary>One to five stars, submitted by a hidden input.</summary>
    private sealed class Stars(string id, System.Action<string> log, string? form = null) : Component
    {
        private const int Initial = 3;
        private readonly Signal<int> value = new(Initial);

        protected override Node Build()
        {
            // The form attribute ties a <fieldset> to a form elsewhere on the page. Not an <output>: a reset replaces its
            // children with text.
            var root = new Element("fieldset", Id(id), form is null ? Spread() : (Content)Attr("form", form),
                Input(Type("hidden"), Attr("name", id), Attr("value", () => value.Value.ToString())),
                Button(Id(id + "-more"), Type("button"), "More", OnClick(() => value.Value++)),
                Span(Class("value"), Text(() => value.Value.ToString())));
            OnFormReset(root, () =>
            {
                value.Value = Initial;
                log(id);
            });
            return root;
        }
    }
}
