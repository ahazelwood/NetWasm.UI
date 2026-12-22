using System.Diagnostics;

namespace NetWasm.UI.E2E;

/// <summary>
/// The browser scripts are shipped as they are and parsed only by the browser or the publish bundler, so a syntax error
/// (a duplicate declaration in one scope) would first show up there. Node parses each one here.
/// </summary>
public sealed class BrowserScriptsParseTests
{
    public static TheoryData<string> Scripts()
    {
        var root = Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser");
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".mjs", StringComparison.Ordinal) || f.EndsWith(".js", StringComparison.Ordinal))
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                                 && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetRelativePath(root, file));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void Parses(string script)
    {
        var path = Path.Combine(AppServerFixture.FindRepoRoot(), "src", "NetWasm.UI.Browser", script);
        var psi = new ProcessStartInfo("node", ["--check", path])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var (exited, exitCode, stderr) = RunNode(psi);
        Assert.True(exited, $"node --check {script} took over 30 s");
        Assert.True(exitCode == 0, stderr);
    }

    [Fact]
    public void Node_reports_a_syntax_error()
    {
        // The check above is only worth something if node fails on a bad script.
        var dir = Directory.CreateTempSubdirectory("nwui-parse-").FullName;
        try
        {
            var bad = Path.Combine(dir, "bad.mjs");
            File.WriteAllText(bad, "export function f() { const a = 1; const a = 2; return a; }\n");
            var psi = new ProcessStartInfo("node", ["--check", bad])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            var (exited, exitCode, stderr) = RunNode(psi);
            Assert.True(exited, "node --check took over 30 s");
            Assert.NotEqual(0, exitCode);
            Assert.Contains("SyntaxError", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Both streams are read while node runs and the wait is bounded: reading one to its end first would wait for node
    // however long it hangs, and a node that times out is stopped rather than left behind.
    private static (bool Exited, int ExitCode, string Stderr) RunNode(ProcessStartInfo psi)
    {
        using var node = Process.Start(psi)!;
        var stdout = node.StandardOutput.ReadToEndAsync();
        var stderr = node.StandardError.ReadToEndAsync();
        if (!node.WaitForExit(30_000))
        {
            node.Kill(entireProcessTree: true);
            node.WaitForExit(5_000);
            return (false, -1, "");
        }

        node.WaitForExit();
        _ = stdout.GetAwaiter().GetResult();
        return (true, node.ExitCode, stderr.GetAwaiter().GetResult());
    }
}
