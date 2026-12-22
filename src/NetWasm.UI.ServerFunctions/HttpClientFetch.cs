using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.Browser;

namespace NetWasm.UI.ServerFunctions;

// The transport UseServerHttpClient registers: an HttpClient behind IFetchClient, and its BaseAddress. Only that method
// creates one, so an app that does not call it has no HttpClient code in its Wasm.
internal sealed class ServerTransport(IFetchClient fetch, string? baseUri)
{
    public IFetchClient Fetch { get; } = fetch;

    public string? BaseUri { get; } = baseUri;
}

// IFetchClient over an HttpClient: the transport on .NET, and in the browser with UseServerHttpClient. The response is
// returned once its headers have arrived and its body is read as it arrives, as with fetch. HttpClient's failures are
// reported as fetch's: FetchException when the server cannot be reached.
internal sealed class HttpClientFetch(HttpClient http) : IFetchClient
{
    public async Task<FetchResponse> SendAsync(FetchRequest request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(request.Url, UriKind.RelativeOrAbsolute));
        if (request.Content is { } content)
        {
            var body = new ByteArrayContent(content.ToByteArray());
            body.Headers.TryAddWithoutValidation("Content-Type", content.ContentType);
            message.Content = body;
        }

        foreach (var header in request.Headers)
        {
            if (!message.Headers.TryAddWithoutValidation(header.Key, header.Value) && message.Content is { } body)
            {
                // A content header (Content-Type, Content-Language, …) set on the request.
                body.Headers.Remove(header.Key);
                body.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            message.Dispose();
            throw new FetchException(e.Message, e);
        }
        catch
        {
            message.Dispose();
            throw;
        }

        var headers = new FetchHeaders();
        foreach (var header in response.Headers)
        {
            foreach (var value in header.Value)
            {
                headers.Add(header.Key, value);
            }
        }

        foreach (var header in response.Content.Headers)
        {
            foreach (var value in header.Value)
            {
                headers.Add(header.Key, value);
            }
        }

        return new FetchResponse(
            response.StatusCode,
            new Body(message, response),
            headers,
            response.RequestMessage?.RequestUri?.ToString() ?? request.Url,
            false,
            response.ReasonPhrase ?? "");
    }

    private sealed class Body(HttpRequestMessage request, HttpResponseMessage response) : FetchBody
    {
        protected override async Task<string> ReadStringCoreAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                throw new FetchException(e.Message, e);
            }
        }

        protected override async Task<byte[]> ReadBytesCoreAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                throw new FetchException(e.Message, e);
            }
        }

        protected override async Task<Stream> OpenStreamCoreAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                throw new FetchException(e.Message, e);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // Disposing the response aborts the request when the body is still being read.
                response.Dispose();
                request.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
