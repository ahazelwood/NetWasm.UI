using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// A slot with fallback content (<c>@render(Header) { &lt;h3&gt;Untitled&lt;/h3&gt; }</c>) whose slot was passed: shows the
/// fallback whenever the slot's content renders nothing, anywhere inside it.
/// </summary>
/// <remarks>
/// <para>
/// The slot's content sits between two anchors. <c>@if</c>, <c>@foreach</c> and components add no wrapper nodes, so
/// "renders nothing" means: between the anchors there is no element and no text other than whitespace, only the
/// anchors of empty conditionals and lists. (A component always renders its root element, so it counts as content.)
/// The renderer keeps no tree on the .NET side, so the host answers that (<see cref="IDomContentQueries"/>).
/// </para>
/// <para>
/// The answer can only change when something inside the slot's content updates the DOM, which is always an effect
/// running again (a conditional, a list, a text binding). The content is built in its own scope, and
/// <see cref="Effect.Reran"/> reports each effect that runs again; one whose owner is inside the content marks its
/// region. After the flush, only marked regions ask the host (one call each) and show or remove their fallback in a
/// follow-up batch, before the browser paints. So the cost follows what changed, not how many regions are shown.
/// </para>
/// <para>
/// The slot's content stays in place while the fallback shows (it is empty), so its state survives and it can fill
/// in later. The fallback goes before the start anchor and is built in its own scope, under the slot's owner.
/// A host that can't answer keeps the simple rule: the fallback shows only when the slot isn't passed.
/// </para>
/// </remarks>
internal sealed class FallbackSlot : Fragment, IDisposable
{
    // The content scope of each live region holds it as a context entry under this key, so finding the regions around
    // a scope reuses the context lookup every app already has (a dictionary of its own would cost about 0.7 KB).
    private static readonly object Key = new();
    private static readonly List<FallbackSlot> dirty = new();
    private static int live;
    private static bool checkQueued;
    private static int generation = -1;

    private readonly Fragment slot;
    private readonly Func<Node> fallback;
    private Scope? owner;
    private Scope? content;
    private Anchor? start;
    private Anchor? end;
    private Scope? fallbackScope;
    private Node? shown;
    private bool isDirty;
    private bool alive;

    public FallbackSlot(Fragment slot, Func<Node> fallback)
    {
        this.slot = slot;
        this.fallback = fallback;
    }

    protected override void Apply(Element parent)
    {
        if (generation != Renderer.Generation)
        {
            // A new renderer (tests and dev reload reset it, with the scheduler): regions of the old one are gone, and
            // so is any queued check.
            generation = Renderer.Generation;
            live = 0;
            dirty.Clear();
            checkQueued = false;
        }

        owner = Scope.Current;
        start = new Anchor();
        Renderer.AppendChild(parent.Id, start.Id);

        // The content's own scope: effects inside it (however deep) have it as an ancestor of their owner.
        content = new Scope(owner);
        content.SetContext(Key, this);
        content.Run(() =>
        {
            ((IContent)slot).ApplyTo(parent);
            return 0;
        });
        end = new Anchor();
        Renderer.AppendChild(parent.Id, end.Id);

        owner?.Register(this);
        alive = true;
        live++;
        Effect.Reran = MarkChanged;

        // The first answer needs the DOM, which exists after this build's flush.
        MarkDirty();
    }

    public void Dispose()
    {
        if (alive)
        {
            alive = false;
            live--;
        }

        Hide();
    }

    // An effect ran again: mark every region whose content contains its owner (nested regions all may change).
    private static void MarkChanged(Scope? scope)
    {
        if (live == 0)
        {
            return;
        }

        // The nearest region around the scope, then the next one around that region, and so on.
        for (var s = scope; s is not null && s.TryGetContext(Key, out var found);)
        {
            var region = (FallbackSlot)found!;
            if (region.alive)
            {
                region.MarkDirty();
            }

            s = region.content!.Parent;
        }
    }

    private void MarkDirty()
    {
        if (!isDirty)
        {
            isDirty = true;
            dirty.Add(this);
        }

        if (!checkQueued)
        {
            checkQueued = true;
            Scheduler.AfterFlush(CheckDirty);
        }
    }

    private static void CheckDirty()
    {
        checkQueued = false;

        // Showing or removing a fallback changes the DOM around enclosing regions, so Check marks those, and the
        // follow-up flush checks them; it settles because a region whose answer didn't change marks nothing.
        var batch = dirty.ToArray();
        dirty.Clear();
        foreach (var region in batch)
        {
            region.isDirty = false;
            region.Check();
        }
    }

    private void Check()
    {
        if (start is null || end is null || !alive)
        {
            return;
        }

        if (Renderer.HasContent(start.Id, end.Id))
        {
            if (shown is not null)
            {
                Hide();
                MarkChanged(owner);
            }
        }
        else if (shown is null)
        {
            // Built in its own scope under the slot's owner: it sees the same context, and is disposed when hidden.
            fallbackScope = new Scope(owner);
            shown = fallbackScope.Run(fallback);
            Renderer.InsertBefore(start.Id, shown.Id);
            MarkChanged(owner);
        }
    }

    private void Hide()
    {
        if (shown is not null)
        {
            shown.Remove();
            fallbackScope!.Dispose();
            shown = null;
            fallbackScope = null;
        }
    }
}
