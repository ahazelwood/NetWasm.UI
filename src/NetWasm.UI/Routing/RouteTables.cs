using System;
using System.Collections.Generic;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Routing;

/// <summary>
/// The table functions the router's route names were made from, so that a name lookup notices when one of them now
/// returns other routes, also for a layout that isn't shown, whose table no outlet reads. Created by the first table
/// function a lookup meets, so an app without them keeps none of this code.
/// </summary>
/// <remarks>
/// A link holds the functions one walk of the tables met. Links are merged like the digits of a binary counter: a list
/// whose rows each add a function and ask for a path then reads a few links per lookup, not one per row.
/// <para>
/// A link is worked out like a <see cref="Computed{T}"/>, but one the router no longer uses (see <see cref="Release"/>)
/// follows its functions only while something follows it. The signals they read often live as long as the app, and would
/// keep every old link alive. It isn't disposed: a follower that looked a name up before the router got other links has
/// read only this one, and still has to hear from it.
/// </para>
/// </remarks>
internal sealed class RouteTables : Computation
{
    /// <summary>
    /// Not null once a route or outlet has a table function. An object and not a bool: the compiler drops the code behind
    /// a reference that nothing sets, so other apps don't carry it.
    /// </summary>
    internal static object? InUse;

    /// <summary>Called by each route and outlet with a table function.</summary>
    internal static void Enable() => InUse ??= new object();

    private readonly List<Seen> seen;

    private readonly Node followers;

    // Whether a function returned other routes, when last worked out, than the names were made from.
    private bool differs;
    private bool released;
    private RouteTables? next;

    private RouteTables(List<Seen> seen, RouteTables? next)
    {
        this.seen = seen;
        this.next = next;
        followers = new Node(this);
        State = Dirty;
    }

    /// <summary>Calls a table function, and notes it when the router's names are being made.</summary>
    internal static IReadOnlyList<Route> Read(Func<IReadOnlyList<Route>> source)
    {
        if (Router.Current is not { Naming: true } router)
        {
            return Call(source);
        }

        // Noted first: a function that throws has to be followed too, or nobody would ask again once it works.
        var one = new Seen(source);
        (router.Met ??= new List<Seen>()).Add(one);
        return one.Table = Call(source);
    }

    // The names come from the functions, so one that looks a name up would ask for its own result, without end: marked,
    // so that the lookup throws instead (see Router.NamesWithTables).
    private static IReadOnlyList<Route> Call(Func<IReadOnlyList<Route>> source)
    {
        if (Router.Current is not { } router)
        {
            return source();
        }

        var outer = router.InTable;
        router.InTable = true;
        try
        {
            return source();
        }
        finally
        {
            router.InTable = outer;
        }
    }

    /// <summary>After a walk: links the functions it met, and has the caller follow all of them.</summary>
    internal static void Walked(Router router)
    {
        if (router.Met is { } met)
        {
            router.Met = null;
            var top = new RouteTables(met, router.Tables);
            while (top.next is { } below && below.seen.Count <= top.seen.Count)
            {
                below.LetGo();
                below.seen.AddRange(top.seen);
                top = new RouteTables(below.seen, below.next);
            }

            router.Tables = top;
        }

        _ = Changed(router);
    }

    /// <summary>True when a table function returns other routes than when the names were made. Reads them all, so the caller follows them.</summary>
    internal static bool Changed(Router router)
    {
        var any = false;
        for (var link = router.Tables; link is not null; link = link.next)
        {
            any |= link.Differs();
        }

        return any;
    }

    /// <summary>The router no longer uses its links: it makes new ones with the names, or it was itself replaced.</summary>
    internal static void Release(Router router)
    {
        for (var link = router.Tables; link is not null; link = link.next)
        {
            link.LetGo();
        }
    }

    private void LetGo()
    {
        released = true;
        Unfollow();
    }

    // Dirty, so that reading it again would work it out again.
    private void Unfollow()
    {
        if (followers.Observers.Count == 0)
        {
            ClearSources();
            State = Dirty;
        }
    }

    // As Computed<T>.Value.
    private bool Differs()
    {
        if (Tracker.PendingSettles != 0)
        {
            Scheduler.SettleFirst();
        }

        Update();
        followers.Track();
        var result = differs;
        if (released)
        {
            Unfollow();     // a lookup on a router that was replaced
        }

        return result;
    }

    private void Update()
    {
        if (State == Check)
        {
            ResolveCheck();
        }

        if (State == Clean)
        {
            return;
        }

        var before = differs;
        ClearSources();
        var previous = Tracker.Current;
        Tracker.Current = this;
        differs = Compare();    // catches what a function throws
        Tracker.Current = previous;
        State = Clean;

        // Also when it differed before: whoever follows it runs again after each change until the names are made again.
        if (before || differs)
        {
            followers.NotifyChanged();
        }
    }

    internal override void MarkDirty()
    {
        var before = State;
        State = Dirty;
        if (before == Clean)
        {
            followers.NotifyCheck();
        }
    }

    internal override void MarkCheck()
    {
        if (State == Clean)
        {
            State = Check;
            followers.NotifyCheck();
        }
    }

    private bool Compare()
    {
        var found = false;
        foreach (var one in seen)
        {
            // No early exit: each function's signals have to be read for the lookup to follow them.
            try
            {
                var table = Call(one.Source);
                if (one.Table is null || !Same(table, one.Table))
                {
                    found = true;
                }
            }
            catch (Exception)
            {
                // Counts as a change. The names are then made again, which calls the function and throws to the caller.
                found = true;
            }
        }

        return found;
    }

    // By element: a function usually makes a new array each time, of the same routes.
    private static bool Same(IReadOnlyList<Route> a, IReadOnlyList<Route> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    private sealed class Node : SourceNode
    {
        private readonly RouteTables owner;

        public Node(RouteTables owner) => this.owner = owner;

        internal override void Refresh() => owner.Update();

        internal override void Unobserved()
        {
            if (owner.released)
            {
                owner.Unfollow();
            }
        }
    }

    internal sealed class Seen
    {
        public readonly Func<IReadOnlyList<Route>> Source;

        /// <summary>What it returned, or null when it threw.</summary>
        public IReadOnlyList<Route>? Table;

        public Seen(Func<IReadOnlyList<Route>> source) => Source = source;
    }
}
