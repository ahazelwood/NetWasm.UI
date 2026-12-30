using System.Globalization;
using Microsoft.Playwright;
using NetWasm.UI.Server;
using NetWasmBench;

// scalingdriver <ScalingBench publish dir> [runs] [chromium|firefox] [filter]: the "scaling" cases in a browser with
// the real DOM. The cases of ScalingCases first, then those that need a page: typing, keys, navigation and hydration of
// a page rendered here, script only and script plus style and layout. The page checks what each case left. Pages are
// served from the publish folder at a localhost origin with COOP/COEP headers, so the page is cross-origin isolated and
// its timers are precise to 5 µs.
var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0])) + Path.DirectorySeparatorChar;
var runs = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 15;
var engine = args.Length > 2 ? args[2] : "chromium";
var filter = args.Length > 3 ? args[3] : "";
var index = await File.ReadAllTextAsync(Path.Combine(root, "index.html"));

using var pw = await Playwright.CreateAsync();
var type = engine == "firefox" ? pw.Firefox : pw.Chromium;
await using var browser = await type.LaunchAsync(new() { Headless = true });
Console.WriteLine($"{engine} {browser.Version}, {runs} runs, microseconds");

// All the cases: a page for each kind. With a filter: the cases whose name has it, as in WasmBench, in one page.
var ran = false;
foreach (var cases in filter.Length == 0 ? new[] { "subscribers:", "channel:", "list:", "memory:", "menu:" } : [filter])
{
    await using var context = await browser.NewContextAsync();
    var page = await Open(context, "/", index);
    var lines = await page.EvaluateAsync<string>("([name, runs]) => bench.cases(name, runs)", new object[] { cases, runs });
    ran |= lines.Length > 0;
    Console.Write(lines);
}

foreach (var (name, path, sizes) in new (string, string, int[])[]
{
    ("typing", "/text", [100, 10_000, 1_000_000]),
    ("arrow", "/", [100, 1_000, 4_000]),
    ("navigate", "/", [1_000, 10_000]),
    ("leave", "/", [1_000, 10_000]),
})
{
    foreach (var size in Wanted(name) ? sizes : [])
    {
        await using var context = await browser.NewContextAsync();
        var page = await Open(context, path, index);
        var times = await page.EvaluateAsync<Times>("([name, runs, size]) => bench[name](runs, size)", new object[] { name, runs, size });
        Console.WriteLine($"{size}\t{name}\t{Line(times.Script)}\twith layout {Line(times.Total)}");
    }
}

foreach (var size in Wanted("hydration") ? new[] { 1_000, 10_000 } : [])
{
    var path = "/rows/" + size.ToString(CultureInfo.InvariantCulture);
    var result = await ServerRenderer.RenderAsync(() => new ScalingApp(), new ServerRenderOptions { Path = path, BasePath = "/" });
    var html = ServerRenderer.InjectIntoPage(index, result, "#main");
    var times = new List<double>();
    for (var run = 0; run < runs; run++)
    {
        // A page each: a page hydrates once.
        await using var context = await browser.NewContextAsync();
        var page = await Open(context, path, html);
        times.Add(await page.EvaluateAsync<double>("() => bench.hydration()"));
    }

    Console.WriteLine($"{size}\thydration\t{Line(times)}");
}

if (!ran)
{
    Console.Error.WriteLine($"No case has \"{filter}\" in its name.");
    return 1;
}

return 0;

bool Wanted(string name)
{
    var wanted = name.Contains(filter, StringComparison.Ordinal);
    ran |= wanted;
    return wanted;
}

static string Line(IEnumerable<double> times)
{
    var sorted = times.Order().ToArray();
    return string.Create(CultureInfo.InvariantCulture, $"{sorted[sorted.Length / 2]:0} ({sorted[0]:0})");
}

async Task<IPage> Open(IBrowserContext context, string path, string html)
{
    context.SetDefaultTimeout(600_000);
    var page = await context.NewPageAsync();
    string? error = null;
    page.PageError += (_, e) => error ??= e;
    await page.RouteAsync("http://localhost:5999/**", async route =>
    {
        var requested = new Uri(route.Request.Url).AbsolutePath;
        var file = Path.GetFullPath(Path.Combine(root, requested.TrimStart('/')));
        if (requested != path && !(file.StartsWith(root, StringComparison.Ordinal) && File.Exists(file)))
        {
            await route.FulfillAsync(new() { Status = 404 });
            return;
        }

        var contentType = Path.GetExtension(file) switch
        {
            _ when requested == path => "text/html; charset=utf-8",
            ".wasm" => "application/wasm",
            ".mjs" or ".js" => "text/javascript",
            ".json" => "application/json",
            _ => "application/octet-stream",
        };
        await route.FulfillAsync(new()
        {
            BodyBytes = requested == path ? System.Text.Encoding.UTF8.GetBytes(html) : await File.ReadAllBytesAsync(file),
            ContentType = contentType,
            Headers = new Dictionary<string, string> { ["Content-Type"] = contentType, ["Cross-Origin-Opener-Policy"] = "same-origin", ["Cross-Origin-Embedder-Policy"] = "require-corp" },
        });
    });
    await page.GotoAsync("http://localhost:5999" + path);
    try
    {
        await page.WaitForFunctionAsync("() => window.__ready", null, new() { Timeout = 60_000 });
    }
    catch (TimeoutException) when (error is not null)
    {
        throw new InvalidOperationException(error);
    }

    if (!await page.EvaluateAsync<bool>("() => crossOriginIsolated"))
    {
        throw new InvalidOperationException("not cross-origin isolated");
    }

    return page;
}

internal sealed class Times
{
    public double[] Script { get; set; } = [];

    public double[] Total { get; set; } = [];
}
