using System;

namespace NetWasm.UI.ServerFunctions.Realtime;

/// <summary>Who the server pushes a command's invalidations to, inside the caller's partition.</summary>
public enum InvalidationAudience
{
    /// <summary>Every connection in the partition (the default): every user who may be looking at the data.</summary>
    All,

    /// <summary>Only the calling user's other connections (other tabs and devices): for per-user data, such as a cart.</summary>
    User,

    /// <summary>Nobody: only the calling app refetches, as without NwUi.ServerFunctions.Realtime.</summary>
    None,
}

/// <summary>
/// Sets who the server pushes this command's <c>[Invalidates]</c> to (NwUi.ServerFunctions.Realtime); without it, every
/// connection in the caller's partition. Put it on the contract method, next to <c>[Command]</c>:
/// <code>
/// [Command("cart.add"), Invalidates(nameof(GetCartAsync))]
/// [BroadcastInvalidations(InvalidationAudience.User)]
/// Task AddToCartAsync(int productId, CancellationToken cancellationToken);
/// </code>
/// </summary>
/// <remarks>
/// Only a command that invalidates queries can have it (error NWUI217). For audiences that depend on the data (a group,
/// one other user), set <see cref="InvalidationAudience.None"/> and push with <c>IServerInvalidator</c> from the command.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class BroadcastInvalidationsAttribute : Attribute
{
    /// <summary>Sets the audience.</summary>
    /// <param name="audience">Who receives the invalidations.</param>
    public BroadcastInvalidationsAttribute(InvalidationAudience audience) => Audience = audience;

    /// <summary>Who receives the invalidations.</summary>
    public InvalidationAudience Audience { get; }
}
