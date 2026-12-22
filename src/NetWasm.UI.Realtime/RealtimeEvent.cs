using System;

namespace NetWasm.UI.Realtime;

/// <summary>
/// Marks a plain DTO as a realtime event: the server publishes it (<c>IRealtimePublisher.PublishAsync</c>) and browser
/// apps receive it through <see cref="Reactive.EventChannel{T}"/>, like a local event. The NwUi source generator writes
/// its JSON and MessagePack codecs (the same plain-DTO rules as server function results) and, in every app that calls
/// <see cref="RealtimeAppServicesExtensions.AddRealtime(NetWasmAppServices)"/>, registers its channel.
/// <code>
/// public sealed record OrderUpdated(int OrderId, string Status) : IRealtimeEvent;
/// </code>
/// </summary>
/// <remarks>
/// Event types must be concrete, non-generic classes, records or structs (error NWUI216). Declare them in a project the
/// browser app and the server both reference, so both sides compute the same <see cref="RealtimeEventAttribute.Id"/>
/// and signature.
/// </remarks>
public interface IRealtimeEvent
{
}

/// <summary>
/// Sets the wire ID of a realtime event; without it the ID is the type's full name (<c>Shop.Events.OrderUpdated</c>).
/// Set it to keep the ID when the type is renamed or moved: <c>[RealtimeEvent("order.updated")]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class RealtimeEventAttribute : Attribute
{
    /// <summary>Sets the ID.</summary>
    /// <param name="id">1 to 128 ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c>; unique in the app (error NWUI215 otherwise).</param>
    public RealtimeEventAttribute(string id)
    {
        Id = id;
    }

    /// <summary>The wire ID.</summary>
    public string Id { get; }
}

/// <summary>
/// Published on the app's <c>EventChannel&lt;RealtimeReconnected&gt;</c> when the realtime connection is back after a
/// drop (or after <see cref="RealtimeClient.Reconnect"/>). Delivery is at most once and nothing is replayed, so events
/// published while the app was disconnected are lost: refetch what they would have changed.
/// </summary>
public sealed class RealtimeReconnected
{
    internal RealtimeReconnected()
    {
    }
}
