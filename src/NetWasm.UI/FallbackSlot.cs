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
/// running again (a conditional, a list, a text binding). The content is built in its own scope, which every scope
/// created inside it records (<see cref="Scope.Region"/>), and <see cref="Effect.Reran"/> reports each effect that
/// runs again; one whose owner is inside the content marks its region. An effect outside every region costs one field
/// read, however deep its scope, and once the last region is disposed the hook is cleared, so reruns cost nothing. After the flush, the marked regions ask the host, all in one call, and show or remove their fallback, before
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
    // While live, the renderer generation this region was built for; -1 once disposed. A region of an earlier renderer
    // (tests and dev reload reset it) is not live either: its node ids name nothing or another renderer's nodes, so it
    // must never ask the host about them. One field for both keeps the checks to one comparison.
    private int life = -1;

    // How many regions of the current renderer generation are live. Effect.Reran is set while there is at least one
    // and cleared when the last is disposed, so effect reruns stop paying for the hook once no region is left. A new
    // renderer generation starts the count again; regions of an earlier one no longer count.
#if NWUI_ISOLATED
    // Per server render (see RenderState); the fields below mirror the static fields of the other builds.
    internal sealed class State
    {
        internal int Live;
        internal int LiveGeneration = -1;
        internal List<FallbackSlot> Pending = new();
        internal List<FallbackSlot> Batch = new();
        internal int[] Anchors = new int[16];
        internal bool[] Answers = new bool[8];
        internal int BatchCount;
        internal bool RoundQueued;
        internal bool Queried;
    }

    private static int live
    {
        get => RenderState.Current.FallbackSlots.Live;
        set => RenderState.Current.FallbackSlots.Live = value;
    }

    private static int liveGeneration
    {
        get => RenderState.Current.FallbackSlots.LiveGeneration;
        set => RenderState.Current.FallbackSlots.LiveGeneration = value;
    }

    private static List<FallbackSlot> pending
    {
        get => RenderState.Current.FallbackSlots.Pending;
        set => RenderState.Current.FallbackSlots.Pending = value;
    }

    private static List<FallbackSlot> batch
    {
        get => RenderState.Current.FallbackSlots.Batch;
        set => RenderState.Current.FallbackSlots.Batch = value;
    }

    private static int[] anchors
    {
        get => RenderState.Current.FallbackSlots.Anchors;
        set => RenderState.Current.FallbackSlots.Anchors = value;
    }

    private static bool[] answers
    {
        get => RenderState.Current.FallbackSlots.Answers;
        set => RenderState.Current.FallbackSlots.Answers = value;
    }

    private static int batchCount
    {
        get => RenderState.Current.FallbackSlots.BatchCount;
        set => RenderState.Current.FallbackSlots.BatchCount = value;
    }

    private static bool roundQueued
    {
        get => RenderState.Current.FallbackSlots.RoundQueued;
        set => RenderState.Current.FallbackSlots.RoundQueued = value;
    }

    private static bool queried
    {
        get => RenderState.Current.FallbackSlots.Queried;
        set => RenderState.Current.FallbackSlots.Queried = value;
    }
#else
    private static int live;
    private static int liveGeneration = -1;
#endif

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

    // Checks run in rounds after the flush: every region marked since the last round is asked about in one host call
    // (one Wasm→JS crossing however many regions changed), then each shows or removes its fallback. A round is one
    // after-flush callback, queued by the first mark; regions marked while a round runs (the enclosing regions of one
    // whose fallback changed) go to the next round, so nesting settles one level per round.
    private const byte Clean = 0;
    private const byte Pending = 1;    // in `pending`, waiting for the next round
    private const byte Answered = 2;   // in this round's batch, with its answer in `answers`

#if !NWUI_ISOLATED
    private static List<FallbackSlot> pending = new();
    private static List<FallbackSlot> batch = new();
    private static int[] anchors = new int[16];
    private static bool[] answers = new bool[8];
    private static int batchCount;
    private static bool roundQueued;
    private static bool queried;
#endif
    private static readonly Action checkRound = CheckRound;
    private static readonly Action queryHost = QueryHost;

    private byte state;
    private bool answer;
    private Action? settle;

    private void MarkDirty()
    {
        if (state == Pending)
        {
            return;
        }

        // Answered (asked in the round that is running, not settled yet): something it contains changed after the
        // host answered, so the answer is stale; it is asked again next round instead.
        state = Pending;
        if (ServerRendering.Active)
        {
            // No document; the region checks itself once the page has hydrated in the browser.
            return;
        }

        pending.Add(this);
        if (!roundQueued)
        {
            roundQueued = true;
            Scheduler.QueueAfterFlush(checkRound);
        }
    }

    private static void CheckRound()
    {
        roundQueued = false;
        (batch, pending) = (pending, batch);
        var generation = Renderer.Generation;
        var count = 0;
        for (var i = 0; i < batch.Count; i++)
        {
            var region = batch[i];
            // Skipped once its owner is gone, as an OnMount callback is, and once it is disposed or of an earlier
            // renderer: its node ids name nothing or another renderer's nodes.
            if (region.state != Pending || region.life != generation || region.start is null || region.end is null || region.owner is { IsDisposed: true })
            {
                if (region.state == Pending)
                {
                    region.state = Clean;
                }

                continue;
            }

            region.state = Answered;
            batch[count++] = region;
        }

        batch.RemoveRange(count, batch.Count - count);
        if (count == 0)
        {
            return;
        }

        if (answers.Length < count)
        {
            answers = new bool[Math.Max(count, answers.Length * 2)];
            anchors = new int[answers.Length * 2];
        }

        for (var i = 0; i < count; i++)
        {
            anchors[2 * i] = batch[i].start!.Id;
            anchors[(2 * i) + 1] = batch[i].end!.Id;
        }

        var next = 0;
        try
        {
            // Untracked, with an error going to the first region's boundary; if the host read fails, no region changes.
            batchCount = count;
            queried = false;
            Lifecycle.Invoke(queryHost, batch[0].owner);
            if (!queried)
            {
                return;
            }

            while (next < count)
            {
                var region = batch[next++];
                // Marked again (stale), or disposed by an earlier region's fallback in this round.
                if (region.state != Answered)
                {
                    continue;
                }

                region.state = Clean;
                if (region.life != Renderer.Generation)
                {
                    continue;
                }

                region.answer = answers[next - 1];
                // With the slot's owner as the handler owner, untracked (the fallback's reads must not subscribe
                // whatever computation was running when the flush began), and an exception (the fallback throwing
                // while building) goes to the owner's error boundary without stopping the other regions.
                Lifecycle.Invoke(region.settle ??= region.Settle, region.owner);
            }
        }
        finally
        {
            // An error handler that rethrew (App.OnError) stops the loop: the regions not settled yet are asked again
            // in the next round. A failed host read leaves the batch as it was: nothing is asked again until it changes.
            for (var i = next; i < count; i++)
            {
                var region = batch[i];
                if (region.state == Answered)
                {
                    region.state = Clean;
                    if (queried)
                    {
                        region.MarkDirty();
                    }
                }
            }

            batch.Clear();
        }
    }

    private static void QueryHost()
    {
        Renderer.HasContent(anchors.AsSpan(0, 2 * batchCount), answers.AsSpan(0, batchCount));
        queried = true;
    }

    /// <summary>Forgets queued checks along with the scheduler's after-flush queue. Intended for tests.</summary>
    internal static void ResetChecks()
    {
        foreach (var region in pending)
        {
            region.state = Clean;
        }

        foreach (var region in batch)
        {
            region.state = Clean;
        }

        pending.Clear();
        batch.Clear();
        roundQueued = false;
    }

    // Showing or removing a fallback changes the DOM around enclosing regions, so Settle marks those, and they are
    // checked next round. It settles: a region's fallback goes before its start anchor, outside its own content, so
    // its answer never depends on its own fallback and marks only go outwards, one round per level of nesting. (Only
    // app code can loop, e.g. a fallback whose OnMount fills the slot and whose cleanup empties it again, like any
    // OnMount that undoes itself.)
    private void Settle()
    {
        if (answer)
        {
            if (shown is not null)
            {
                try
                {
                    Hide();
                }
                finally
                {
                    MarkChanged(owner);
                }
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
                    // The fallback's own error goes on, also when a cleanup of what it built throws. No scope is left when
                    // the fallback disposed this region.
                    _ = fallbackScope?.DisposeAll();
                    fallbackScope = null;
                }
            }

            Renderer.InsertBefore(start!.Id, shown.Id);
            MarkChanged(owner);
        }
    }

    private void Hide()
    {
        shown?.Remove();
        var error = fallbackScope?.DisposeAll();
        shown = null;
        fallbackScope = null;
        error?.Throw();
    }
}
