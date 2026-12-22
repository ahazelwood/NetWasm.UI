using NetWasm.UI.Realtime;

namespace NetWasm.UI.ServerFunctions.Realtime;

/// <summary>
/// The realtime event the server pushes when queries changed: <c>{ "op": "orders.get", "key": ... }</c>. It names the
/// query operation and, optionally, one argument combination (<see cref="Data.QueryKey"/>); it never carries data, so each
/// app refetches through its own server function call, with its own authorization. Apps don't publish or subscribe to it
/// themselves: <c>AddServerInvalidation()</c> does, on both sides.
/// </summary>
/// <param name="Op">The query operation ID (<c>[Query("orders.get")]</c>).</param>
/// <param name="Key">The query key (<see cref="Data.QueryKey.ToString"/>), or <c>null</c> for every argument combination.</param>
[RealtimeEvent("nwui.invalidate")]
public sealed record ServerInvalidated(string Op, string? Key) : IRealtimeEvent;
