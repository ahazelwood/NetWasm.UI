using System;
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
/// running again (a conditional, a list, a text binding). The content is built in its own scope, which every scope
/// created inside it records (<see cref="Scope.Region"/>), and <see cref="Effect.Reran"/> reports each effect that
/// runs again; one whose owner is inside the content marks its region. An effect outside every region costs one field
/// read, however deep its scope, and once the last region is disposed the hook is cleared, so reruns cost nothing. After the flush, only marked regions ask the host (one call each) and show or remove their fallback, before
/// the browser paints. So the cost follows what changed, not how many regions are shown.
/// </para>
/// <para>
/// The slot's content stays in place while the fallback shows (it is empty), so its state survives and it can fill
/// in later. The fallback goes before the start anchor and is built in its own scope, under the slot's owner.
/// A host that can't answer keeps the simple rule: the fallback shows only when the slot isn't passed.
/// </para>
/// </remarks>
internal sealed class FallbackSlot : Fragment, IDisposable
{
    private readonly Fragment slot;
    private readonly Func<Node> fallback;
    private Scope? owner;
    private Scope? content;
    private Anchor? start;
    private Anchor? end;
    private Scope? fallbackScope;
    private Node? shown;
    private bool isDirty;
    // While live, the renderer generation this region was built for; -1 once disposed. A region of an earlier renderer
    // (tests and dev reload reset it) is not live either: its node ids name nothing or another renderer's nodes, so it
    // must never ask the host about them. One field for both keeps the checks to one comparison.
    private int life = -1;

    // How many regions of the current renderer generation are live. Effect.Reran is set while there is at least one
    // and cleared when the last is disposed, so effect reruns stop paying for the hook once no region is left. A new
    // renderer generation starts the count again; regions of an earlier one no longer count.
    private static int live;
    private static int liveGeneration = -1;

    public FallbackSlot(Fragment slot, Func<Node> fallback)
    {
        this.slot = slot;
        this.fallback = fallback;
    }

    protected override void Apply(Element parent)
    {
        owner = Scope.Current;
        start = new Anchor();
        Renderer.AppendChild(parent.Id, start.Id);

        // The content's own scope: every scope created inside it (however deep) copies this region from its parent.
        content = new Scope(owner) { Region = this };
        content.Run(() =>
        {
            ((IContent)slot).ApplyTo(parent);
            return 0;
        });
        end = new Anchor();
        Renderer.AppendChild(parent.Id, end.Id);

        owner?.Register(this);
        life = Renderer.Generation;
        if (liveGeneration != life)
        {
            liveGeneration = life;
            live = 0;
        }

        live++;
        Effect.Reran = MarkChanged;

        // The first answer needs the DOM, which exists after this build's flush.
        MarkDirty();
    }

    public void Dispose()
    {
        // Only a live region of the current generation counts, once: a second Dispose, or one from an earlier
        // renderer, leaves the count alone.
        if (life == Renderer.Generation && --live == 0)
        {
            Effect.Reran = null;
        }

        life = -1;
        Hide();
    }

    // An effect ran again: mark every region whose content contains its owner (nested regions all may change). For an
    // effect outside every region (the usual case) this is one field read, however deep its scope; inside, it walks
    // the regions, not the scopes between them.
    private static void MarkChanged(Scope? scope)
    {
        // The nearest region around the scope, then the next one around that region (its owner's), and so on.
        for (var region = scope?.Region; region is not null; region = region.owner?.Region)
        {
            if (region.life == Renderer.Generation)
            {
                region.MarkDirty();
            }
        }
    }

    // The check runs after the flush as an OnMount callback of the slot's owner, which gives it what it needs: it is
    // skipped once the owner is gone, runs untracked (the fallback's reads must not subscribe whatever computation was
    // running when the flush began), and an exception (the fallback throwing while building, or the host read) goes
    // to the owner's error boundary without stopping the other regions' checks.
    private void MarkDirty()
    {
        if (!isDirty)
        {
            isDirty = true;
            var previous = Tracker.CurrentOwner;
            Tracker.CurrentOwner = owner;
            Lifecycle.OnMount(Check);
            Tracker.CurrentOwner = previous;
        }
    }

    // Showing or removing a fallback changes the DOM around enclosing regions, so Check marks those, and their checks
    // run next. It settles: a region's fallback goes before its start anchor, outside its own content, so its answer
    // never depends on its own fallback and marks only go outwards, one check per level of nesting. (Only app code can
    // loop, e.g. a fallback whose OnMount fills the slot and whose cleanup empties it again, like any OnMount that
    // undoes itself.)
    private void Check()
    {
        isDirty = false;
        if (start is null || end is null || life != Renderer.Generation)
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
            // Detached: only this region disposes it (in Hide). Registered with the owner, it would be disposed
            // before this region on teardown (scopes dispose in reverse order) and its nodes released before Hide
            // removes them, which the host rejects. Set before building: if the fallback throws, Hide still disposes
            // what it built (effects, listeners, timers), which nothing else owns.
            fallbackScope = Scope.Detached(owner);
            try
            {
                shown = fallbackScope.Run(fallback);
            }
            finally
            {
                if (shown is null)
                {
                    Hide();
                }
            }

            Renderer.InsertBefore(start.Id, shown.Id);
            MarkChanged(owner);
        }
    }

    private void Hide()
    {
        shown?.Remove();
        fallbackScope?.Dispose();
        shown = null;
        fallbackScope = null;
    }
}
