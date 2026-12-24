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
/// </remarks>
internal sealed class RouteTables
{
    /// <summary>
    /// Not null once a route or outlet has a table function. An object and not a bool: the compiler drops the code behind
    /// a reference that nothing sets, so other apps don't carry it.
    /// </summary>
    internal static object? InUse;

    /// <summary>Called by each route and outlet with a table function.</summary>
    internal static void Enable() => InUse ??= new object();

    private readonly List<Seen> seen;

    // Null while every function still returns the routes the names were made from; otherwise a new object each time it's
    // worked out, so whoever follows it runs again after each change until the names are made again.
    private readonly Computed<object?> change;
    private RouteTables? next;

    private RouteTables(List<Seen> seen, RouteTables? next)
    {
        this.seen = seen;
        this.next = next;
        change = Router.Unowned(() => new Computed<object?>(Compare));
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
            any |= link.change.Value is not null;
        }

        return any;
    }

    private object? Compare()
    {
        object? found = null;
        foreach (var one in seen)
        {
            // No early exit: each function's signals have to be read for the lookup to follow them.
            try
            {
                var table = Call(one.Source);
                if (one.Table is null || !Same(table, one.Table))
                {
                    found = this;
                }
            }
            catch (Exception)
            {
                // Counts as a change. The names are then made again, which calls the function and throws to the caller.
                found = this;
            }
        }

        return found is null ? null : new object();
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

    internal sealed class Seen
    {
        public readonly Func<IReadOnlyList<Route>> Source;

        /// <summary>What it returned, or null when it threw.</summary>
        public IReadOnlyList<Route>? Table;

        public Seen(Func<IReadOnlyList<Route>> source) => Source = source;
    }
}
