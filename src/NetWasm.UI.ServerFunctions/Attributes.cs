using System;

namespace NetWasm.UI.ServerFunctions;

/// <summary>
/// Marks an interface as a Server Functions contract: every method is a <see cref="QueryAttribute">query</see> that the
/// server implements and the browser calls over HTTP.
/// <code>
/// [ServerContract(typeof(ApiJson))]
/// public interface IWeatherApi
/// {
///     [Query("weather.forecast.v1", Path = "/api/weatherforecast", Transfer = true)]
///     Task&lt;WeatherForecast[]&gt; GetForecastAsync(CancellationToken ct);
/// }
/// </code>
/// </summary>
/// <remarks>
/// The source generator writes a static <c>…Operations</c> class next to the contract (<c>IWeatherApi</c> →
/// <c>WeatherApiOperations</c>) with one <see cref="ServerOperation{TResult}"/> per method, the HTTP proxy at each
/// <c>AddServerClient&lt;T&gt;()</c> and the guarded service and endpoints at each <c>AddServerService&lt;T, TImplementation&gt;()</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class ServerContractAttribute : Attribute
{
    /// <summary>Marks the contract and names its JSON context.</summary>
    /// <param name="jsonContext">
    /// The <c>System.Text.Json.Serialization.JsonSerializerContext</c> that declares (<c>[JsonSerializable]</c>) every result
    /// type. It serializes responses on the server, reads them in the browser and is the codec of transfer state.
    /// </param>
    public ServerContractAttribute(Type jsonContext) => JsonContext = jsonContext;

    /// <summary>The <c>JsonSerializerContext</c> of the contract's results.</summary>
    public Type JsonContext { get; }
}

/// <summary>
/// Exposes a contract method as a read: an HTTP <c>GET</c> that returns <c>Task&lt;T&gt;</c>, takes a final
/// <see cref="System.Threading.CancellationToken"/> and up to that only <see cref="int"/>, <see cref="long"/>,
/// <see cref="bool"/> (each optionally nullable) and <see cref="string"/> arguments.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class QueryAttribute : Attribute
{
    /// <summary>Exposes the method under <paramref name="id"/>.</summary>
    /// <param name="id">
    /// The operation's stable, versioned identity, unique in the app: lower-case ASCII letters and digits separated by
    /// <c>.</c>, <c>-</c> or <c>_</c>, ending in a version (<c>weather.forecast.v1</c>). Change the version when the
    /// arguments or the result change incompatibly.
    /// </param>
    public QueryAttribute(string id) => Id = id;

    /// <summary>The operation's identity.</summary>
    public string Id { get; }

    /// <summary>
    /// The route, relative to the app's base path (<c>/api/items/{id}</c>). A <c>{name}</c> segment takes the argument of
    /// that name (<see cref="int"/>, <see cref="long"/> or <see cref="bool"/>); other arguments go in the query string.
    /// Defaults to <c>/api/fn/{Id}</c>.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>
    /// Allows a successful result to be sent with a server-rendered page as transfer state, so the browser starts with it.
    /// It permits transferring the data; it does not grant access to it.
    /// </summary>
    public bool Transfer { get; set; }
}
