using System.Text.RegularExpressions;

namespace NetWasm.UI.E2E;

/// <summary>
/// docs/security.md shows the policy <see cref="SecurityTests"/> runs under. This keeps the two the same, so the
/// documented policy is always one the browsers were tested with. No browser or server is needed.
/// </summary>
public sealed class SecurityDocsTests
{
    [Fact]
    public void Documented_CSP_is_the_tested_one()
    {
        var doc = File.ReadAllText(Path.Combine(AppServerFixture.FindRepoRoot(), "docs", "security.md"));
        var section = doc[doc.IndexOf("## Content Security Policy", StringComparison.Ordinal)..];
        var block = Regex.Match(section, "```\\r?\\n(.*?)```", RegexOptions.Singleline);
        Assert.True(block.Success, "docs/security.md has no code block under '## Content Security Policy'.");

        var documented = string.Join(" ", block.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.Equal(SecurityTests.StrictCsp, documented);
    }
}
