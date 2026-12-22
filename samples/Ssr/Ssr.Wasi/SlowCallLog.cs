using System;
using System.Diagnostics;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace Ssr.Wasi;

/// <summary>
/// A server filter: runs around every server function call, after the caller was authorized and the arguments were
/// validated, for HTTP calls and for calls from a server render alike. This one writes slow calls to standard error,
/// which <c>wasmtime serve</c> shows.
/// </summary>
public sealed class SlowCallLog(TimeSpan threshold) : IServerFunctionFilter
{
    public async ValueTask InvokeAsync(ServerCallContext context, ServerFunctionDelegate next)
    {
        var started = Stopwatch.GetTimestamp();
        await next(context);
        var elapsed = Stopwatch.GetElapsedTime(started);
        if (elapsed >= threshold)
        {
            Console.Error.WriteLine($"{context.Operation.Id} took {elapsed.TotalMilliseconds:0} ms ({(context.IsHttp ? "HTTP" : "server render")}).");
        }
    }
}