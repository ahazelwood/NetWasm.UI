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
/// and doesn't ask. The reload link rebuilds the page, after asking.
/// </summary>
public static class Editor
{
    private static int builds;

    public static Node Page(string title, params Content[] content)
    {
        var build = ++builds;
        var dirty = new Signal<bool>(false);
        var asking = new Signal<TaskCompletionSource<bool>?>(null);
        var router = Router.Current!;

        router.BeforeLeave(nav =>
        {
            if (!dirty.Peek())
            {
                return new ValueTask<bool>(true);
            }

            var answer = new TaskCompletionSource<bool>();
            nav.CancellationToken.Register(() => answer.TrySetResult(false));
            asking.Value = answer;
            return new ValueTask<bool>(answer.Task);
        });
        router.BeforeUnload(() => dirty.Value);

        void Answer(bool leave)
        {
            var answer = asking.Peek();
            asking.Value = null;
            answer?.TrySetResult(leave);
        }

        return Div(
            H1(Id("page"), title),
            Span(Id("guard-build"), build.ToString(CultureInfo.InvariantCulture)),
            Label(Input(Type("checkbox"), Id("guard-dirty")).Add(Bind(dirty)), " Unsaved changes"),
            Span(content),
            new Show(() => asking.Value is not null, () => P(
                Id("guard-prompt"),
                "Discard your changes? ",
                Button(Id("guard-stay"), Type("button"), OnClick(() => Answer(false)), "Stay"),
                Button(Id("guard-leave"), Type("button"), OnClick(() => Answer(true)), "Leave"))));
    }

    public static void NextQuery()
    {
        var router = Router.Current!;
        var n = int.TryParse(router.Query.Value["n"], out var v) ? v + 1 : 1;
        router.Navigate(router.PathName, [("n", n.ToString(CultureInfo.InvariantCulture))]);
    }
}
