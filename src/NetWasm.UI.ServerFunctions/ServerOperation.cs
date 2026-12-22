using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// One operation of a <see cref="IServerContract">Server Functions contract</see>: its identity, route,
/// arguments and transfer policy. The source generator creates one per contract method, in the contract's
/// <c>…Operations</c> class; the HTTP proxy, the server endpoint and query helpers all read it.
/// </summary>
public abstract class ServerOperation
{
    /// <summary>The HTTP header that carries <see cref="Signature"/> in requests and responses.</summary>
    public const string SignatureHeader = "NwUi-Contract";

    private static readonly string[] NoInvalidations = [];


    private protected ServerOperation(string id, string route, ServerMethod method, bool idempotent, bool transfer, string signature, ServerParameter[] parameters, string[]? invalidates, int retries)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Route = route ?? throw new ArgumentNullException(nameof(route));
        Method = method;
        Idempotent = idempotent;
        Transfer = transfer;
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
        Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
        Invalidates = invalidates ?? NoInvalidations;
        Retries = retries < 0 ? null : retries;
        foreach (var parameter in parameters)
        {
            HasBody |= parameter.InBody;
        }
    }

    /// <summary>The identity (<c>orders-api.list</c>, or the one given to <see cref="QueryAttribute(string)"/>).</summary>
    public string Id { get; }

    /// <summary>The route template, relative to the app's base path (<c>/api/items/{id}</c>).</summary>
    public string Route { get; }

    /// <summary>The HTTP method: <see cref="ServerMethod.Get"/> for a query, otherwise the command's.</summary>
    public ServerMethod Method { get; }

    /// <summary>Whether this is a <see cref="QueryAttribute">query</see> rather than a command.</summary>
    public bool IsQuery => Method == ServerMethod.Get;

    /// <summary>
    /// Whether a failed call may be sent again with the same effect: always for a query, for a command when
    /// <see cref="CommandAttribute.Idempotent"/> says so (by default <see cref="ServerMethod.Put"/> and <see cref="ServerMethod.Delete"/>).
    /// The browser retries only these operations, and sends an idempotent command with an
    /// <see cref="IdempotencyKeyHeader"/> so the server runs it once.
    /// </summary>
    public bool Idempotent { get; }

    /// <summary>
    /// How many times the browser sends a failed call again (<see cref="QueryAttribute.Retries"/>,
    /// <see cref="CommandAttribute.Retries"/>), or <c>null</c> for the <see cref="ServerRetryFilter.MaxRetries"/> of the
    /// client. Only <see cref="Idempotent"/> operations are retried.
    /// </summary>
    public int? Retries { get; }

    /// <summary>
    /// Whether this is a streaming query: the contract method returns <see cref="IAsyncEnumerable{T}"/>, the server sends
    /// each item as it is produced and the browser reads them as they arrive. The type argument of
    /// <see cref="ServerOperation{TResult}"/> is then <c>IAsyncEnumerable&lt;TItem&gt;</c>.
    /// </summary>
    public bool IsStream => ReferenceEquals(Invalidates, StreamMarker.Invalidates);

    /// <summary>The HTTP header that carries the idempotency key of an <see cref="Idempotent"/> command.</summary>
    public const string IdempotencyKeyHeader = "NwUi-Idempotency-Key";

    /// <summary>Whether a successful result may be sent with a server-rendered page (<see cref="QueryAttribute.Transfer"/>).</summary>
    public bool Transfer { get; }

    /// <summary>
    /// <see cref="Id"/> and a hash of the contract this was built from: method, route, argument names and types, and the
    /// result's shape (<c>orders-api.list@1f3a9c2e</c>). The browser sends it with each request and the server answers a
    /// different one with <see cref="ServerFunctionError.ContractMismatch"/>, so an old client never reads new data as valid.
    /// </summary>
    public string Signature { get; }

    /// <summary>
    /// The <see cref="Id"/>s of the queries a successful call makes stale (<see cref="InvalidatesAttribute"/>), resolved at
    /// build time; empty for a query.
    /// </summary>
    public IReadOnlyList<string> Invalidates { get; }

    /// <summary>Whether the request has a body: a command with arguments that are not in the route.</summary>
    public bool HasBody { get; }

    /// <summary>The arguments, in declaration order, without the final <see cref="System.Threading.CancellationToken"/>.</summary>
    public IReadOnlyList<ServerParameter> Parameters { get; }

    /// <summary>The result type.</summary>
    public abstract Type ResultType { get; }

    /// <inheritdoc/>
    public override string ToString() => Id;
}

/// <summary>A <see cref="ServerOperation"/> that returns <typeparamref name="TResult"/>.</summary>
/// <typeparam name="TResult">The result type.</typeparam>
public sealed class ServerOperation<TResult> : ServerOperation
{
    /// <summary>Called by generated code.</summary>
    public ServerOperation(string id, string route, ServerMethod method, bool idempotent, bool transfer, string signature, ServerParameter[] parameters, bool resultNullable, string[]? invalidates, int retries = -1)
        : base(id, route, method, idempotent, transfer, signature, parameters, invalidates, retries) => ResultNullable = resultNullable;

    /// <summary>Called by generated code for a <see cref="ServerOperation.IsStream">streaming query</see> when <paramref name="stream"/> is <c>true</c>.</summary>
    public ServerOperation(string id, string route, ServerMethod method, bool idempotent, bool transfer, string signature, ServerParameter[] parameters, bool resultNullable, string[]? invalidates, int retries, bool stream)
        : base(id, route, method, idempotent, transfer, signature, parameters, stream ? StreamMarker.Invalidates : invalidates, retries) => ResultNullable = resultNullable;

    /// <inheritdoc/>
    public override Type ResultType => typeof(TResult);

    /// <summary>Whether the contract declares the result (the item of a stream) nullable; otherwise a <c>null</c> response is invalid.</summary>
    public bool ResultNullable { get; }
}

/// <summary>The type of a <see cref="ServerParameter"/>.</summary>
public enum ServerParameterType
{
    /// <summary><see cref="int"/>.</summary>
    Int32,

    /// <summary><see cref="long"/>.</summary>
    Int64,

    /// <summary><see cref="bool"/>.</summary>
    Boolean,

    /// <summary><see cref="string"/>.</summary>
    String,

    /// <summary><see cref="System.Guid"/>, written as <c>D</c> (<c>00000000-0000-0000-0000-000000000000</c>).</summary>
    Guid,

    /// <summary>An enum, written as its number.</summary>
    Enum,

    /// <summary><see cref="System.DateTime"/>, written round-trip (<c>O</c>).</summary>
    DateTime,

    /// <summary><see cref="System.DateOnly"/>, written <c>yyyy-MM-dd</c>.</summary>
    DateOnly,

    /// <summary><see cref="System.TimeOnly"/>, written round-trip (<c>O</c>).</summary>
    TimeOnly,

    /// <summary><see cref="System.TimeSpan"/>, written constant (<c>c</c>).</summary>
    TimeSpan,

    /// <summary><see cref="decimal"/>, written with the invariant culture.</summary>
    Decimal,

    /// <summary>An object: in the body of a command, or flattened into the query string of a query.</summary>
    Object,
}

/// <summary>
/// The result type of a command that returns <c>Task</c> or <c>ValueTask</c>: the server answers <c>204 No Content</c>.
/// Used by generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct ServerVoid
{
}

/// <summary>
/// An argument of a <see cref="ServerOperation"/>, and the validation the server runs on it before the implementation
/// (from <c>[Range]</c>, <c>[Required]</c>, <c>[StringLength]</c>, <c>[MinLength]</c> and <c>[MaxLength]</c> on the contract).
/// </summary>
public sealed class ServerParameter
{
    /// <summary>Called by generated code.</summary>
    public ServerParameter(string name, ServerParameterType type, bool nullable, bool inPath, long? minimum = null, long? maximum = null, int minLength = 0, int maxLength = -1, bool required = false, bool inBody = false)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Type = type;
        IsNullable = nullable;
        InPath = inPath;
        InBody = inBody;
        Minimum = minimum;
        Maximum = maximum;
        MinLength = minLength;
        MaxLength = maxLength;
        Required = required;
    }

    /// <summary>The C# parameter name; also the route placeholder or query-string key.</summary>
    public string Name { get; }

    /// <summary>The argument type.</summary>
    public ServerParameterType Type { get; }

    /// <summary>Whether <c>null</c> is allowed (<c>string?</c>, <c>int?</c>); a <c>null</c> argument is left out of the query string.</summary>
    public bool IsNullable { get; }

    /// <summary>Whether the argument is a route segment rather than a query-string value.</summary>
    public bool InPath { get; }

    /// <summary>Whether the argument is in the request body of a command.</summary>
    public bool InBody { get; }

    /// <summary>The smallest allowed number (<c>[Range]</c>).</summary>
    public long? Minimum { get; }

    /// <summary>The largest allowed number (<c>[Range]</c>).</summary>
    public long? Maximum { get; }

    /// <summary>The shortest allowed string (<c>[StringLength(MinimumLength = …)]</c>, <c>[MinLength]</c>).</summary>
    public int MinLength { get; }

    /// <summary>The longest allowed string, or -1 (<c>[StringLength]</c>, <c>[MaxLength]</c>).</summary>
    public int MaxLength { get; }

    /// <summary>Whether a string must have a non-whitespace character (<c>[Required]</c>).</summary>
    public bool Required { get; }

    /// <summary>Checks a number against <see cref="Minimum"/>, <see cref="Maximum"/>, <see cref="IsNullable"/> and <see cref="Required"/>.</summary>
    /// <exception cref="ServerFunctionException"><see cref="ServerFunctionError.InvalidArgument"/>.</exception>
    public void Validate(long? value)
    {
        if (value is null)
        {
            if (!IsNullable || Required)
            {
                throw Invalid("is required");
            }

            return;
        }

        if (value < Minimum || value > Maximum)
        {
            throw Invalid(Maximum is null ? $"must be at least {Minimum}" : Minimum is null ? $"must be at most {Maximum}" : $"must be between {Minimum} and {Maximum}");
        }
    }

    /// <summary>Checks a string against <see cref="IsNullable"/>, <see cref="Required"/>, <see cref="MinLength"/> and <see cref="MaxLength"/>.</summary>
    /// <exception cref="ServerFunctionException"><see cref="ServerFunctionError.InvalidArgument"/>.</exception>
    public void Validate(string? value)
    {
        if (value is null)
        {
            if (!IsNullable || Required)
            {
                throw Invalid("is required");
            }

            return;
        }

        if (Required && IsBlank(value))
        {
            throw Invalid("is required");
        }

        if (value.Length < MinLength)
        {
            throw Invalid($"must have at least {MinLength} characters");
        }

        if (MaxLength >= 0 && value.Length > MaxLength)
        {
            throw Invalid($"must have at most {MaxLength} characters");
        }
    }

    /// <summary>
    /// Checks an object or collection against <see cref="IsNullable"/> and <see cref="Required"/>, and the number of items
    /// of a collection against <see cref="MinLength"/> and <see cref="MaxLength"/>.
    /// </summary>
    /// <exception cref="ServerFunctionException"><see cref="ServerFunctionError.InvalidArgument"/>.</exception>
    public void Validate(object? value)
    {
        if (value is string text)
        {
            Validate(text);
            return;
        }

        if (value is null)
        {
            if (!IsNullable || Required)
            {
                throw Invalid("is required");
            }

            return;
        }

        if (value is System.Collections.ICollection collection)
        {
            if (collection.Count < MinLength)
            {
                throw Invalid($"must have at least {MinLength} items");
            }

            if (MaxLength >= 0 && collection.Count > MaxLength)
            {
                throw Invalid($"must have at most {MaxLength} items");
            }
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Name;

    internal ServerFunctionException Invalid(string problem) =>
        new(ServerFunctionError.InvalidArgument, $"'{Name}' {problem}.");

    // ASCII whitespace only: char.IsWhiteSpace pulls the Unicode tables into the Wasm module.
    private static bool IsBlank(string value)
    {
        foreach (var c in value)
        {
            if (c is not (' ' or '\t' or '\n' or '\r' or '\f' or '\v'))
            {
                return false;
            }
        }

        return true;
    }
}

// The Invalidates of a streaming query (queries invalidate nothing), so ServerOperation.IsStream needs no field: operations
// that don't stream are as small as before. A type of its own, so an app without streams has neither it nor its static
// constructor; a new array, not [], which is the Invalidates of other operations.
internal static class StreamMarker
{
    internal static readonly string[] Invalidates = new string[0];
}
