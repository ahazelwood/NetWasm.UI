using System;
using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetWasm.UI.ServerFunctions;

/// <summary>Registers Server Functions proxies in a browser app.</summary>
public static class ServerClientExtensions
{
    /// <summary>
    /// Registers <typeparamref name="T"/>, a <see cref="ServerContractAttribute">[ServerContract]</see> interface, as an app
    /// singleton that calls the server over HTTP. The NwUi.ServerFunctions source generator rewrites each call at compile
    /// time into a typed proxy; there is no reflection.
    /// </summary>
    /// <remarks>
    /// Requests go to the operation's route under <see cref="NetWasmAppServices.BaseUri"/> with an
    /// <see cref="HttpClient"/> registered in the app services, if any (its <see cref="HttpClient.BaseAddress"/>, when set,
    /// replaces the base URI), or else one client the app creates on first use and disposes when it stops.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static NetWasmAppServices AddServerClient<T>(this NetWasmAppServices services)
        where T : class => throw new InvalidOperationException(
            "AddServerClient<T>() is rewritten at compile time by the NwUi.ServerFunctions source generator, which did not run for this call. " +
            "Reference the NwUi.ServerFunctions package and include NetWasm.UI.Generated in InterceptorsNamespaces.");
}

/// <summary>
/// Sends server function calls over HTTP and maps the responses: the transport of the generated proxies. One per app,
/// shared by every contract registered with <see cref="ServerClientExtensions.AddServerClient{T}"/>.
/// </summary>
public sealed class ServerClient : IDisposable
{
    private readonly HttpClient http;
    private readonly bool ownsHttp;

    /// <summary>Creates a client that sends requests with <paramref name="http"/>, which the caller owns, under <paramref name="baseUri"/>.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="baseUri">The absolute URL the routes are relative to; a trailing slash is added when missing.</param>
    public ServerClient(HttpClient http, string baseUri)
        : this(http ?? throw new ArgumentNullException(nameof(http)), baseUri ?? throw new ArgumentNullException(nameof(baseUri)), owns: false)
    {
    }

    private ServerClient(HttpClient http, string baseUri, bool owns)
    {
        this.http = http;
        ownsHttp = owns;
        BaseUri = baseUri.Length > 0 && baseUri[baseUri.Length - 1] == '/' ? baseUri : baseUri + "/";
    }

    /// <summary>The absolute URL the routes are relative to, with a trailing slash.</summary>
    public string BaseUri { get; }

    /// <summary>
    /// Registers the generated proxy of <typeparamref name="T"/>, created by <paramref name="create"/> with the app's
    /// <see cref="ServerClient"/>. Called by the code the generator writes for <see cref="ServerClientExtensions.AddServerClient{T}"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWasmAppServices Register<T>(NetWasmAppServices services, Func<ServerClient, T> create)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (create is null)
        {
            throw new ArgumentNullException(nameof(create));
        }

        // Every contract registers the same lazy client; the last registration wins and only it is ever created.
        var baseUri = services.BaseUri;
        services.AddSingleton(() => FromApp(baseUri));
        return services.AddSingleton(() => create(Html.Inject<ServerClient>()));
    }

    /// <summary>
    /// Calls <paramref name="operation"/> at <paramref name="path"/> (its route with the arguments filled in, relative to
    /// <see cref="BaseUri"/>) and reads the result. Called by generated proxies.
    /// </summary>
    /// <exception cref="ServerFunctionException">The call failed; <see cref="ServerFunctionException.Error"/> says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<TResult> GetAsync<TResult>(ServerOperation<TResult> operation, string path, CancellationToken cancellationToken)
    {
        if (operation is null)
        {
            throw new ArgumentNullException(nameof(operation));
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUri + path);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation(ServerOperation.SignatureHeader, operation.Signature);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"'{operation.Id}' timed out.");
        }
        catch (HttpRequestException)
        {
            throw new ServerFunctionException(ServerFunctionError.Unavailable, $"The server could not be reached for '{operation.Id}'.");
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            string? signature = null;
            if (response.Headers.TryGetValues(ServerOperation.SignatureHeader, out var values))
            {
                foreach (var value in values)
                {
                    signature = value;
                    break;
                }
            }

            if (signature is null)
            {
                // Not answered by a server function endpoint: a proxy, the auth middleware or another route.
                throw status switch
                {
                    404 => new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The server has no operation '{operation.Id}'.", status),
                    401 => new ServerFunctionException(ServerFunctionError.Unauthenticated, "Sign in to continue.", status),
                    403 => new ServerFunctionException(ServerFunctionError.Forbidden, "Access denied.", status),
                    >= 500 => new ServerFunctionException(ServerFunctionError.Unavailable, $"The server is unavailable ({status}).", status),
                    _ => new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is not a server function result ({status}).", status),
                };
            }

            if (!string.Equals(signature, operation.Signature, StringComparison.Ordinal))
            {
                throw new ServerFunctionException(ServerFunctionError.ContractMismatch, $"The server has a different version of '{operation.Id}'. Reload the page.", status);
            }

            var body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (status is < 200 or > 299)
            {
                throw Failure(operation, status, body);
            }

            if (!IsJson(response.Content.Headers.ContentType?.MediaType))
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is not JSON.", status);
            }

            TResult? result;
            try
            {
                result = JsonSerializer.Deserialize(body, operation.Result);
            }
            catch (JsonException)
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is malformed.", status);
            }

            if (result is null && !operation.ResultNullable)
            {
                throw new ServerFunctionException(ServerFunctionError.InvalidResponse, $"The response to '{operation.Id}' is empty.", status);
            }

            return result!;
        }
    }

    /// <summary>Disposes the <see cref="HttpClient"/> if this client created it.</summary>
    public void Dispose()
    {
        if (ownsHttp)
        {
            http.Dispose();
        }
    }

    // Runs in the app scope, on first use: a registered HttpClient is borrowed, otherwise the app owns a new one.
    private static ServerClient FromApp(string baseUri)
    {
        if (Html.TryInject<HttpClient>(out var http) && http is not null)
        {
            return new ServerClient(http, http.BaseAddress?.AbsoluteUri ?? baseUri, owns: false);
        }

        return new ServerClient(new HttpClient(), baseUri, owns: true);
    }

    private static ServerFunctionException Failure(ServerOperation operation, int status, byte[] body)
    {
        var error = status switch
        {
            400 => ServerFunctionError.InvalidArgument,
            401 => ServerFunctionError.Unauthenticated,
            403 => ServerFunctionError.Forbidden,
            404 => ServerFunctionError.NotFound,
            409 => ServerFunctionError.ContractMismatch,
            502 or 503 or 504 => ServerFunctionError.Unavailable,
            >= 500 => ServerFunctionError.Failed,
            _ => ServerFunctionError.InvalidResponse,
        };
        return new ServerFunctionException(error, Message(body) ?? $"'{operation.Id}' failed ({status.ToString(CultureInfo.InvariantCulture)}).", status);
    }

    // The "message" of the server's {"error": "...", "message": "..."} body, if it has one.
    private static string? Message(byte[] body)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isMessage = reader.ValueTextEquals("message"u8);
                if (!reader.Read())
                {
                    return null;
                }

                if (isMessage && reader.TokenType == JsonTokenType.String)
                {
                    return reader.GetString();
                }

                reader.Skip();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    // application/json or application/*+json, ASCII case-insensitive (ToLowerInvariant pulls the Unicode tables into Wasm).
    private static bool IsJson(string? mediaType)
    {
        if (mediaType is null)
        {
            return false;
        }

        return EqualsAscii(mediaType, "application/json")
            || (mediaType.Length > 17 && StartsWithAscii(mediaType, "application/") && EndsWithAscii(mediaType, "+json"));
    }

    private static bool EqualsAscii(string value, string lower) => value.Length == lower.Length && StartsWithAscii(value, lower);

    private static bool StartsWithAscii(string value, string lower)
    {
        if (value.Length < lower.Length)
        {
            return false;
        }

        for (var i = 0; i < lower.Length; i++)
        {
            if ((value[i] is >= 'A' and <= 'Z' ? (char)(value[i] | 0x20) : value[i]) != lower[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool EndsWithAscii(string value, string lower) =>
        StartsWithAscii(value.Substring(value.Length - lower.Length), lower);
}
