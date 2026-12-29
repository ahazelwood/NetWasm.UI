using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace NetWasm.UI.AspNetCore;

/// <summary>
/// The client files <c>dotnet publish</c> compressed ahead of time (<c>app.wasm.br</c> next to <c>app.wasm</c>): a
/// browser that accepts Brotli gets that file, smaller than what a server compresses per request and at no cost to it.
/// They are looked up once, at startup: only a publish writes them, never a development build.
/// </summary>
internal sealed class PrecompressedFiles : IContentTypeProvider
{
    private const string Extension = ".br";
    private readonly FrozenSet<string> paths;
    private readonly IContentTypeProvider types;

    private PrecompressedFiles(FrozenSet<string> paths, IContentTypeProvider types)
    {
        this.paths = paths;
        this.types = types;
    }

    /// <summary>
    /// The compressed files in <paramref name="root"/>; null when there are none. One that isn't its file compressed is
    /// left out: a later publish without compression, into the same folder, leaves the old one beside the new file. So is
    /// one that can't be read, as the app works without it.
    /// </summary>
    public static PrecompressedFiles? Find(string root, IContentTypeProvider types)
    {
        var everywhere = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var paths = Directory.EnumerateFiles(root, "*" + Extension, everywhere)
            .Select(file => file[..^Extension.Length])
            .Where(IsCurrent)
            .Select(file => "/" + Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))
            .ToFrozenSet(StringComparer.Ordinal);
        return paths.Count == 0 ? null : new PrecompressedFiles(paths, types);
    }

    /// <summary>Has the static files middleware behind this one send the compressed file, if the request accepts it.</summary>
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var path = request.Path;
        return path.Value is { } value && paths.Contains(value)
            && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && context.GetEndpoint()?.RequestDelegate is null
            // A range counts bytes of the file the client already has part of.
            && request.Headers.Range.Count == 0
            && AcceptsBrotli(request)
                ? SendAsync(context, path, next)
                : next(context);
    }

    /// <summary>Sets the headers of a file that has a compressed twin, or is one.</summary>
    public void Prepare(HttpContext context)
    {
        var path = context.Request.Path.Value!;
        var compressed = TryStrip(path, out _);
        if (compressed)
        {
            // Also keeps the response compression middleware from compressing it again.
            context.Response.Headers.ContentEncoding = "br";
        }

        if (compressed || paths.Contains(path))
        {
            context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
        }
    }

    public bool TryGetContentType(string subpath, [MaybeNullWhen(false)] out string contentType) =>
        types.TryGetContentType(TryStrip(subpath, out var original) ? original : subpath, out contentType);

    private static async Task SendAsync(HttpContext context, PathString path, RequestDelegate next)
    {
        context.Request.Path = path + Extension;
        try
        {
            await next(context);
        }
        finally
        {
            context.Request.Path = path;
        }
    }

    // Decompressed and compared, not judged by its date, which a deployment may change. It takes milliseconds.
    private static bool IsCurrent(string file)
    {
        if (!File.Exists(file))
        {
            return false;
        }

        try
        {
            using var original = File.OpenRead(file);
            using var compressed = new BrotliStream(File.OpenRead(file + Extension), CompressionMode.Decompress);
            var expected = new byte[32 * 1024];
            var actual = new byte[expected.Length];
            int read;
            do
            {
                read = original.ReadAtLeast(expected, expected.Length, throwOnEndOfStream: false);
                var got = compressed.ReadAtLeast(actual, actual.Length, throwOnEndOfStream: false);
                if (!expected.AsSpan(0, read).SequenceEqual(actual.AsSpan(0, got)))
                {
                    return false;
                }
            }
            while (read == expected.Length);

            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false; // not Brotli, or locked or not allowed to be read
        }
    }

    private static bool AcceptsBrotli(HttpRequest request)
    {
        if (StringWithQualityHeaderValue.TryParseList(request.Headers.AcceptEncoding, out var accepted))
        {
            foreach (var encoding in accepted)
            {
                if (encoding.Value.Equals("br", StringComparison.OrdinalIgnoreCase))
                {
                    return encoding.Quality is not 0;
                }
            }
        }

        return false;
    }

    private bool TryStrip(string path, out string original)
    {
        original = path.EndsWith(Extension, StringComparison.Ordinal) ? path[..^Extension.Length] : path;
        return original.Length != path.Length && paths.Contains(original);
    }
}
