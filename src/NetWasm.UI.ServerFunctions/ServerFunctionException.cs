using System;

namespace NetWasm.UI.ServerFunctions;

/// <summary>Why a server function call failed. The HTTP status in brackets is what the server answers.</summary>
public enum ServerFunctionError
{
    /// <summary>An argument is missing, malformed or fails the contract's validation (400).</summary>
    InvalidArgument,

    /// <summary>The operation needs a signed-in user and there is none (401).</summary>
    Unauthenticated,

    /// <summary>The signed-in user does not satisfy the operation's policy (403).</summary>
    Forbidden,

    /// <summary>The implementation reported that the requested data does not exist (404).</summary>
    NotFound,

    /// <summary>The client and the server were built from different versions of the contract, or the server does not have the operation (409).</summary>
    ContractMismatch,

    /// <summary>The implementation failed (500). The details are logged on the server, never sent to the client.</summary>
    Failed,

    /// <summary>The server could not be reached or answered 502, 503 or 504.</summary>
    Unavailable,

    /// <summary>The response is not a server function result: wrong content type, malformed or unexpected JSON.</summary>
    InvalidResponse,

    /// <summary>
    /// The implementation refused a change because the data changed since the client read it, for example a version
    /// field that no longer matches (409). Thrown with <see cref="ServerConflictException"/>; never retried.
    /// </summary>
    Conflict,

    /// <summary>
    /// An earlier request with the same idempotency key is still running on the server (409, with <c>Retry-After</c>).
    /// The browser retries it like <see cref="Unavailable"/>, and then gets the first request's response.
    /// </summary>
    InProgress,
}

/// <summary>
/// A server function call failed. Thrown the same way by the guarded service during server rendering and by the HTTP
/// proxy in the browser. Cancellation is an <see cref="OperationCanceledException"/> instead.
/// </summary>
/// <remarks>
/// An implementation may throw one itself, for example with <see cref="ServerFunctionError.NotFound"/>; its message is
/// sent to the client. Any other exception is logged on the server and replaced by <see cref="ServerFunctionError.Failed"/>.
/// </remarks>
public class ServerFunctionException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ServerFunctionException(ServerFunctionError error, string message)
        : base(message)
    {
        Error = error;
    }

    /// <summary>Creates the exception for a response with <paramref name="statusCode"/>.</summary>
    public ServerFunctionException(ServerFunctionError error, string message, int statusCode)
        : base(message)
    {
        Error = error;
        StatusCode = statusCode;
    }

    /// <summary>The kind of failure.</summary>
    public ServerFunctionError Error { get; }

    /// <summary>The HTTP status the browser received, if any.</summary>
    public int? StatusCode { get; }

    /// <summary>
    /// How long to wait before trying again: the <c>Retry-After</c> header (in seconds) the browser received with
    /// <see cref="ServerFunctionError.Unavailable"/> or <see cref="ServerFunctionError.InProgress"/>. An implementation
    /// that throws <see cref="ServerFunctionError.Unavailable"/> can set it to send the header.
    /// </summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>
/// The data changed since the client read it (<see cref="ServerFunctionError.Conflict"/>, 409). Throw it from a command
/// when the version the client sent no longer matches; the message is sent to the client.
/// <code>
/// if (order.Version != stored.Version)
///     throw new ServerConflictException("The order was changed by someone else.");
/// </code>
/// </summary>
public class ServerConflictException : ServerFunctionException
{
    /// <summary>Creates the exception.</summary>
    public ServerConflictException(string message)
        : base(ServerFunctionError.Conflict, message)
    {
    }

    /// <summary>Creates the exception for a response with <paramref name="statusCode"/>.</summary>
    public ServerConflictException(string message, int statusCode)
        : base(ServerFunctionError.Conflict, message, statusCode)
    {
    }
}