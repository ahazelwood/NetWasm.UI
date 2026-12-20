using System.Globalization;
using System.Threading.Tasks;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace Routing;

/// <summary>
/// Router guards: with "Unsaved changes" ticked, leaving the page (by a link or the back and forward buttons) asks
/// first and waits for Stay or Leave, and closing the tab makes the browser ask. Changing the query keeps the page
/// and doesn't ask. The reload link rebuilds the page, after asking. With "Ask on every step" ticked, every navigation
/// asks, even one to the "Notes" fragment link. "Fail" stands for a check that gives up (its own timeout, say): the
/// guard's answer is cancelled, the navigation is dropped, and on back or forward the URL returns to this page.
/// </summary>
public static class Editor
{
    private static int builds;

    public static Node Page(string title, params Content[] content)
    {
        var build = ++builds;
        var dirty = new Signal<bool>(false);
        var strict = new Signal<bool>(false);
        var asking = new Signal<TaskCompletionSource<bool>?>(null);
        var router = Router.Current!;

        ValueTask<bool> Ask(NavigationRequest nav)
        {
            var answer = new TaskCompletionSource<bool>();
            nav.CancellationToken.Register(() =>
            {
                // A newer navigation replaced this one: the question is moot.
                if (asking.Peek() == answer)
                {
                    asking.Value = null;
                }

                answer.TrySetResult(false);
            });
            asking.Value = answer;
            return new ValueTask<bool>(answer.Task);
        }

        router.BeforeLeave(nav => dirty.Peek() ? Ask(nav) : new ValueTask<bool>(true));
        router.BeforeNavigate(nav => strict.Peek() ? Ask(nav) : new ValueTask<bool>(true));
        router.BeforeUnload(() => dirty.Value);

        void Answer(bool leave)
        {
            var answer = asking.Peek();
            asking.Value = null;
            answer?.TrySetResult(leave);
        }

        void Fail()
        {
            var answer = asking.Peek();
            asking.Value = null;
            // Cancelled rather than faulted: a guard's fault goes to App.OnError, which this sample doesn't set.
            answer?.TrySetCanceled();
        }

        return Div(
            H1(Id("page"), title),
            Span(Id("guard-build"), build.ToString(CultureInfo.InvariantCulture)),
            Label(Input(Type("checkbox"), Id("guard-dirty")).Add(Bind(dirty)), " Unsaved changes"),
            Label(Input(Type("checkbox"), Id("guard-strict")).Add(Bind(strict)), " Ask on every step"),
            A(Href("#notes"), Id("guard-hash"), "Notes"),
            Span(content),
            new Show(() => asking.Value is not null, () => P(
                Id("guard-prompt"),
                "Discard your changes? ",
                Button(Id("guard-stay"), Type("button"), OnClick(() => Answer(false)), "Stay"),
                Button(Id("guard-leave"), Type("button"), OnClick(() => Answer(true)), "Leave"),
                Button(Id("guard-fail"), Type("button"), OnClick(Fail), "Fail"))));
    }

    public static void NextQuery()
    {
        var router = Router.Current!;
        var n = int.TryParse(router.Query.Value["n"], out var v) ? v + 1 : 1;
        router.Navigate(router.PathName, [("n", n.ToString(CultureInfo.InvariantCulture))]);
    }
}
