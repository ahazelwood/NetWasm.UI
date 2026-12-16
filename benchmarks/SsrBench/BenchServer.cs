using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using NetWasm.UI;
using NetWasm.UI.AspNetCore;
using NetWasm.UI.Server;

namespace SsrBench;

/// <summary>
/// The ASP.NET Core endpoint under test: <c>MapNetWasmUI</c> with a root component and <c>AddNetWasmUI</c> admission
/// limits, on Kestrel over loopback. A request picks its page by path (<c>/io</c>) and its user, I/O delay and barriers
/// by query (<c>?user=u1x&amp;io=5&amp;manual=1</c>); the configure callback turns those into the render's own services.
/// </summary>
internal static class BenchServer
{
    private static long aborts;
    private static long errors;

    private static readonly ConcurrentDictionary<string, TaskCompletionSource<BenchRequest>> Arrivals = new();

    /// <summary>A manual request of <paramref name="user"/> once it has arrived, so the harness can wait for and release its loads.</summary>
    public static Task<BenchRequest> Arrival(string user) => ArrivalSource(user).Task;

    private static TaskCompletionSource<BenchRequest> ArrivalSource(string user) =>
        Arrivals.GetOrAdd(user, static _ => new TaskCompletionSource<BenchRequest>(TaskCreationOptions.RunContinuationsAsynchronously));

    public static async Task<(WebApplication App, Uri Address)> StartAsync(Action<NetWasmUIOptions>? limits = null)
    {
        var client = Path.Combine(Path.GetTempPath(), "ssrbench-client-" + Environment.ProcessId);
        Directory.CreateDirectory(client);
        await File.WriteAllTextAsync(Path.Combine(client, "index.html"),
            "<!doctype html>\n<html lang=\"en\">\n<head><meta charset=\"utf-8\"><title>SsrBench</title></head>\n" +
            "<body><div id=\"app\"></div><script type=\"module\" src=\"app.mjs\"></script></body>\n</html>\n");

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddNetWasmUI(limits);
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
                Finish(context, "done");
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                Interlocked.Increment(ref aborts);
                Finish(context, "abort");
            }
            catch (Exception)
            {
                Interlocked.Increment(ref errors);
                Finish(context, "error");
                throw;
            }
        });

        app.MapGet("/_bench/stats", () =>
            Results.Json(ProcessSnapshot.Take(Interlocked.Read(ref aborts), Interlocked.Read(ref errors)), BenchJson.Default.ProcessSnapshot));
        app.MapGet("/_bench/idle", async () =>
            Results.Json(await ProcessSnapshot.TakeIdleAsync(Interlocked.Read(ref aborts), Interlocked.Read(ref errors)), BenchJson.Default.ProcessSnapshot));

        app.MapNetWasmUI(Workloads.Root, client, Configure);

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new Uri(address.TrimEnd('/') + "/"));
    }

    private static void Configure(HttpContext context, ServerRenderOptions options)
    {
        var query = context.Request.Query;
        var workload = context.Request.Path.Value!.Trim('/');
        var request = new BenchRequest(query["user"].ToString(), workload)
        {
            DelayMs = Number(query["io"], 0),
            Rows = (int)Number(query["rows"], 1000),
            Manual = query.ContainsKey("manual"),
            Fail = query.ContainsKey("fail"),
        };
        options.Services = new Services().Add(request);
        if (query.TryGetValue("queue", out var queue))
        {
            options.QueueTimeout = TimeSpan.FromMilliseconds(Number(queue, 0));
        }

        if (query.TryGetValue("timeout", out var timeout))
        {
            options.Timeout = TimeSpan.FromMilliseconds(Number(timeout, 0));
        }

        context.Items[typeof(BenchRequest)] = request;
        if (request.Manual)
        {
            ArrivalSource(request.User).TrySetResult(request);
        }

        // The response starts after the render; its queue time goes out as a Server-Timing header.
        context.Response.OnStarting(static state =>
        {
            var (ctx, req) = ((HttpContext, BenchRequest))state;
            if (req.Admitted != 0)
            {
                ctx.Response.Headers["Server-Timing"] = "queue;dur=" + req.QueueMs.ToString("0.###", CultureInfo.InvariantCulture);
            }

            return Task.CompletedTask;
        }, (context, request));
    }

    private static void Finish(HttpContext context, string outcome)
    {
        if (context.Items.TryGetValue(typeof(BenchRequest), out var value) && value is BenchRequest request)
        {
            request.Finished.TrySetResult(outcome);
        }
    }

    private static double Number(Microsoft.Extensions.Primitives.StringValues value, double fallback) =>
        double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    /// <summary><c>SsrBench serve</c>: runs the endpoint in this process until stdin closes or it is killed.</summary>
    public static async Task<int> ServeAsync(Options options)
    {
        var admission = options.Admission();
        var (app, address) = await StartAsync(o => (o.PermitLimit, o.QueueLimit) = (admission.PermitLimit, admission.QueueLimit));
        Console.WriteLine("SSRBENCH_LISTENING " + address);
        await Console.In.ReadLineAsync();
        await app.StopAsync();
        return 0;
    }
}
