using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// One operation of a <see cref="ServerContractAttribute">Server Functions contract</see>: its identity, route,
/// arguments and transfer policy. The source generator creates one per contract method, in the contract's
/// <c>…Operations</c> class; the HTTP proxy, the server endpoint and query helpers all read it.
/// </summary>
public abstract class ServerOperation
{
    /// <summary>The HTTP header that carries <see cref="Signature"/> in requests and responses.</summary>
    public const string SignatureHeader = "NwUi-Contract";

    private protected ServerOperation(string id, string route, bool transfer, string signature, ServerParameter[] parameters)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Route = route ?? throw new ArgumentNullException(nameof(route));
        Transfer = transfer;
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
        Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
    }

    /// <summary>The stable, versioned identity (<c>weather.forecast.v1</c>).</summary>
    public string Id { get; }

    /// <summary>The route template, relative to the app's base path (<c>/api/items/{id}</c>).</summary>
    public string Route { get; }

    /// <summary>Whether a successful result may be sent with a server-rendered page (<see cref="QueryAttribute.Transfer"/>).</summary>
    public bool Transfer { get; }

    /// <summary>
    /// <see cref="Id"/> and a hash of the contract this was built from: route, argument names and types, and the result's
    /// shape (<c>weather.forecast.v1@1f3a9c2e</c>). The browser sends it with each request and the server answers a
    /// different one with <see cref="ServerFunctionError.ContractMismatch"/>, so an old client never reads new data as valid.
    /// </summary>
    public string Signature { get; }

    /// <summary>The arguments, in declaration order, without the final <see cref="System.Threading.CancellationToken"/>.</summary>
    public IReadOnlyList<ServerParameter> Parameters { get; }

    /// <summary>The result type.</summary>
    public abstract Type ResultType { get; }

    /// <inheritdoc/>
    public override string ToString() => Id;
}

/// <summary>A <see cref="ServerOperation"/> that returns <typeparamref name="TResult"/>.</summary>
/// <typeparam name="TResult">The result type, declared in the contract's JSON context.</typeparam>
public sealed class ServerOperation<TResult> : ServerOperation
{
    private readonly JsonSerializerContext json;
    private JsonTypeInfo<TResult>? result;

    /// <summary>Called by generated code.</summary>
    public ServerOperation(string id, string route, bool transfer, string signature, ServerParameter[] parameters, JsonSerializerContext json, bool resultNullable)
        : base(id, route, transfer, signature, parameters)
    {
        this.json = json ?? throw new ArgumentNullException(nameof(json));
        ResultNullable = resultNullable;
    }

    /// <inheritdoc/>
    public override Type ResultType => typeof(TResult);

    /// <summary>Whether the contract declares the result nullable; otherwise a <c>null</c> response is invalid.</summary>
    public bool ResultNullable { get; }

    /// <summary>The result's source-generated JSON metadata, from the contract's JSON context: the codec of HTTP responses and transfer state.</summary>
    public JsonTypeInfo<TResult> Result => result ??= json.GetTypeInfo(typeof(TResult)) as JsonTypeInfo<TResult>
        ?? throw new InvalidOperationException($"The JSON context {json.GetType().Name} does not declare {typeof(TResult).Name}: add [JsonSerializable(typeof({typeof(TResult).Name}))].");

    /// <summary>Serializes a result to JSON with <see cref="Result"/>, for example for <c>Resource.Create</c>'s transfer state.</summary>
    public string Serialize(TResult value) => JsonSerializer.Serialize(value, Result);

    /// <summary>Reads a result serialized with <see cref="Serialize"/>.</summary>
    public TResult Deserialize(string json) => JsonSerializer.Deserialize(json, Result)!;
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
}

/// <summary>
/// An argument of a <see cref="ServerOperation"/>, and the validation the server runs on it before the implementation
/// (from <c>[Range]</c>, <c>[Required]</c>, <c>[StringLength]</c>, <c>[MinLength]</c> and <c>[MaxLength]</c> on the contract).
/// </summary>
public sealed class ServerParameter
{
    /// <summary>Called by generated code.</summary>
    public ServerParameter(string name, ServerParameterType type, bool nullable, bool inPath, long? minimum = null, long? maximum = null, int minLength = 0, int maxLength = -1, bool required = false)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Type = type;
        IsNullable = nullable;
        InPath = inPath;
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

    /// <summary>Checks a number against <see cref="Minimum"/>, <see cref="Maximum"/> and <see cref="IsNullable"/>.</summary>
    /// <exception cref="ServerFunctionException"><see cref="ServerFunctionError.InvalidArgument"/>.</exception>
    public void Validate(long? value)
    {
        if (value is null)
        {
            if (!IsNullable)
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
