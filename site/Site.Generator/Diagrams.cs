using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Site.Generator;

/// <summary>
/// Mermaid diagrams as static SVG images, so a page shows them without loading Mermaid (about 1 MB of JavaScript).
/// An SVG is rendered once with mermaid-cli (Node.js) and kept in <c>site/diagrams/&lt;hash of the source&gt;.svg</c>,
/// committed, so the build needs Node.js only when a diagram changes. Without it, the diagram stays a code block.
/// </summary>
internal sealed partial class Diagrams(string root, string outDir)
{
    // Part of the hash: changing it re-renders every diagram.
    private const string Config = """
        {"theme":"base","themeVariables":{"darkMode":true,"background":"#10101c","fontFamily":"system-ui, -apple-system, Segoe UI, Roboto, sans-serif","fontSize":"15px","primaryColor":"#1d1d31","primaryBorderColor":"#7c5cff","primaryTextColor":"#e8e8f2","mainBkg":"#1d1d31","nodeBorder":"#7c5cff","nodeTextColor":"#e8e8f2","secondaryColor":"#161626","tertiaryColor":"#10101c","clusterBkg":"#161626","clusterBorder":"#2a2a42","lineColor":"#9a9ab5","textColor":"#e8e8f2","edgeLabelBackground":"#10101c","titleColor":"#2fd5c5"},"flowchart":{"htmlLabels":false,"curve":"basis","padding":12,"rankSpacing":36,"nodeSpacing":36}}
        """;

    private readonly string cache = Path.Combine(root, "site", "diagrams");
    private readonly HashSet<string> used = new(StringComparer.Ordinal);
    private bool failed;

    public List<string> Warnings { get; } = [];

    /// <summary>The diagram as <c>&lt;img&gt;</c> markup, or null when it could not be rendered.</summary>
    public string? Render(string source)
    {
        source = source.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Config + "\n" + source))).Substring(0, 12);
        var cached = Path.Combine(cache, hash + ".svg");
        if (!File.Exists(cached) && !TryRenderSvg(source, cached))
        {
            failed = true;
            return null;
        }

        used.Add(cached);
        var svg = File.ReadAllText(cached);
        var assets = Path.Combine(outDir, "assets");
        Directory.CreateDirectory(assets);
        File.Copy(cached, Path.Combine(assets, "diagram." + hash + ".svg"), overwrite: true);

        var box = ViewBox().Match(svg);
        var size = box.Success
            ? $" width=\"{Math.Ceiling(Number(box.Groups[1].Value))}\" height=\"{Math.Ceiling(Number(box.Groups[2].Value))}\""
            : "";
        return $"<img src=\"/assets/diagram.{hash}.svg\" alt=\"Diagram\"{size} loading=\"lazy\" decoding=\"async\">";
    }

    /// <summary>Deletes cached SVGs no diagram uses any more (when every diagram rendered).</summary>
    public void Prune()
    {
        if (failed || !Directory.Exists(cache))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(cache, "*.svg"))
        {
            if (!used.Contains(file))
            {
                File.Delete(file);
            }
        }
    }

    private bool TryRenderSvg(string source, string target)
    {
        var temp = Directory.CreateTempSubdirectory("site-mermaid-");
        try
        {
            var input = Path.Combine(temp.FullName, "in.mmd");
            var output = Path.Combine(temp.FullName, "out.svg");
            var config = Path.Combine(temp.FullName, "config.json");
            var puppeteer = Path.Combine(temp.FullName, "puppeteer.json");
            File.WriteAllText(input, source);
            File.WriteAllText(config, Config);
            // Ubuntu (GitHub runners) doesn't allow Chrome's sandbox for unprivileged users.
            File.WriteAllText(puppeteer, OperatingSystem.IsLinux() ? "{\"args\":[\"--no-sandbox\"]}" : "{}");

            // npx is npx.cmd on Windows, which finds npm relative to itself only when cmd starts it.
            var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "npx")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            if (OperatingSystem.IsWindows())
            {
                start.ArgumentList.Add("/c");
                start.ArgumentList.Add("npx");
            }

            foreach (var arg in new[] { "-y", "@mermaid-js/mermaid-cli@11", "-q", "-i", input, "-o", output, "-c", config, "-p", puppeteer, "-b", "transparent" })
            {
                start.ArgumentList.Add(arg);
            }

            Console.WriteLine("Rendering a Mermaid diagram with mermaid-cli (Node.js)...");
            using var process = Process.Start(start)!;
            var stderr = process.StandardError.ReadToEndAsync();
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0 || !File.Exists(output))
            {
                Warnings.Add("Could not render a Mermaid diagram (it is shown as code): " + stderr.Result.Trim());
                return false;
            }

            Directory.CreateDirectory(cache);
            File.Copy(output, target, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            Warnings.Add("Could not render a Mermaid diagram (it is shown as code); install Node.js: " + e.Message);
            return false;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static double Number(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    [GeneratedRegex("viewBox=\"[-0-9.]+ [-0-9.]+ ([0-9.]+) ([0-9.]+)\"")]
    private static partial Regex ViewBox();
}
