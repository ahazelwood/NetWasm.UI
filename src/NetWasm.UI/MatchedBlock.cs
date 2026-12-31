using System;
using System.Runtime.ExceptionServices;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// The blocks of an <c>@if</c> that use variables of its conditions (<see cref="TemplateRuntime.Match"/>): like
/// <see cref="Show"/>, and the block shown is also built again when the value of a variable it uses changes. A class of its
/// own, so that an app without such an <c>@if</c> doesn't download it.
/// </summary>
internal sealed class MatchedBlock : Fragment
{
    private readonly Func<object?[]?> selector;
    private readonly Func<Node>[] branches;
    private readonly bool animateExit;

    public MatchedBlock(Func<object?[]?> selector, Func<Node>[] branches, bool animateExit)
    {
        this.selector = selector;
        this.branches = branches;
        this.animateExit = animateExit;
    }

    protected override void Apply(Element parent)
    {
        var owner = Scope.Current;
        var anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);

        Scope? branch = null;
        Node? current = null;
        Effect? self = null; // out here, so that a run that changes nothing allocates nothing for it
        object?[]? shown = null;

        _ = new Effect(() =>
        {
            var next = selector();
            if (Same(shown, next))
            {
                return;
            }

            shown = next;
            self = (Effect)Tracker.Current!;
            Tracker.Untracked(() =>
            {
                ExceptionDispatchInfo? error = null;
                if (branch is not null)
                {
                    // A block that failed to build has a scope but no node.
                    if (current is not null)
                    {
                        Show.Leave(current, animateExit);
                    }

                    error = branch.DisposeAll();
                    current = null;
                    branch = null;
                }

                if (next is not null)
                {
                    branch = new Scope(owner);
                    branch.DrivenBy(self);
                    current = branch.Run(branches[(int)next[0]!]);
                    Show.Enter(current, animateExit);
                    Renderer.InsertBefore(anchor.Id, current.Id);
                }

                error?.Throw();
            });
        });
    }

    // The rule for the items of a list (the list's SameItem): an object is the same only when it is that object, as an
    // Equals of its own may ignore what changed; a string or a value type is the same when it is equal.
    private static bool Same(object?[]? shown, object?[]? next)
    {
        if (shown is null || next is null || shown.Length != next.Length)
        {
            return shown == next;
        }

        for (var i = 0; i < next.Length; i++)
        {
            if (!ReferenceEquals(shown[i], next[i]) && !(next[i] is string or ValueType && next[i]!.Equals(shown[i])))
            {
                return false;
            }
        }

        return true;
    }
}
