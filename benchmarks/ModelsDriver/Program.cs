using System.Globalization;
using Microsoft.Playwright;

// modelsdriver <ModelsBench publish dir> [runs] [chromium|firefox]: runs the ModelCases edits in a browser with the
// real DOM and times each, script only and script plus style and layout (a forced reflow). After each run the rows in
// the DOM are compared with the data, outside the timing. Pages are served from the publish folder at a localhost
// origin with COOP/COEP headers, so the page is cross-origin isolated and its timers are precise to 5 µs.
var root = args[0];
var runs = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 15;
var engine = args.Length > 2 ? args[2] : "chromium";
const int warmup = 3;
string[] cases =
[
    "create, signal", "create, signal list", "create, reactive items",
    "append, signal", "append, signal list",
    "insert middle, signal", "insert middle, signal list",
    "remove middle, signal", "remove middle, signal list",
    "move first to last, signal", "move first to last, signal list",
    "edit one, signal (new item, new list)", "edit one, signal list + Changed", "edit one, reactive items",
];

using var pw = await Playwright.CreateAsync();
var type = engine == "firefox" ? pw.Firefox : pw.Chromium;
await using var browser = await type.LaunchAsync(new() { Headless = true });
Console.WriteLine($"{engine} {browser.Version}, {runs} runs after {warmup} warm-up, microseconds: median (fastest), script then script + layout");

foreach (var n in new[] { 1000, 10000 })
{
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    await page.RouteAsync("http://localhost:5999/**", async route =>
    {
        var path = Path.Combine(root, new Uri(route.Request.Url).AbsolutePath.TrimStart('/'));
        if (!File.Exists(path))
        {
            await route.FulfillAsync(new() { Status = 404 });
            return;
        }

        var contentType = Path.GetExtension(path) switch
        {
            ".wasm" => "application/wasm",
            ".mjs" or ".js" => "text/javascript",
            ".html" => "text/html",
            ".json" => "application/json",
            _ => "application/octet-stream",
        };
        await route.FulfillAsync(new()
        {
            BodyBytes = await File.ReadAllBytesAsync(path),
            ContentType = contentType,
            Headers = new Dictionary<string, string> { ["Content-Type"] = contentType, ["Cross-Origin-Opener-Policy"] = "same-origin", ["Cross-Origin-Embedder-Policy"] = "require-corp" },
        });
    });
    await page.GotoAsync("http://localhost:5999/index.html");
    await page.WaitForFunctionAsync("() => window.__ready !== undefined", null, new() { Timeout = 60_000 });
    if (!await page.EvaluateAsync<bool>("() => crossOriginIsolated"))
    {
        throw new InvalidOperationException("not cross-origin isolated");
    }

    foreach (var name in cases)
    {
        var script = new List<double>();
        var total = new List<double>();
        for (var r = 0; r < warmup + runs; r++)
        {
            var res = await page.EvaluateAsync<double[]>("""
                async ([name, n]) => {
                  bench.prepare(name, n);
                  document.body.offsetHeight;
                  await new Promise(r => setTimeout(r, 20));
                  const t0 = performance.now();
                  bench.run(name, n);
                  const t1 = performance.now();
                  document.body.offsetHeight;
                  const t2 = performance.now();
                  const shown = Array.from(document.querySelectorAll('#' + bench.container(name) + ' > li'), li => li.textContent + '\n').join('');
                  return [t1 - t0, t2 - t0, shown === bench.expected(name) ? 1 : 0];
                }
                """, new object[] { name, n });
            if (res[2] != 1)
            {
                throw new InvalidOperationException($"{name} at {n}: the rows don't match the data");
            }

            if (r >= warmup)
            {
                script.Add(res[0] * 1000);
                total.Add(res[1] * 1000);
            }
        }

        static string F(List<double> v)
        {
            v.Sort();
            return $"{v[v.Count / 2]:0} ({v[0]:0})";
        }

        Console.WriteLine($"{n}\t{name}\t{F(script)}\t{F(total)}");
    }
}
