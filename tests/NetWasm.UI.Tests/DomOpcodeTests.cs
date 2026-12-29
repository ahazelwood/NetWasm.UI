using System.Text.RegularExpressions;
using NetWasm.UI.Dom;

namespace NetWasm.UI.Tests;

/// <summary>
/// dom.mjs declares its opcodes as top-level <c>const OP_…</c> numbers, which the bundler inlines. These tests keep that
/// form whole: an <c>OP.X</c> reference left from the old object (a branch written before the change merges cleanly
/// and then throws only when that op runs), an <c>OP_X</c> used but never declared, and a number that drifted from
/// <see cref="Op"/>.
/// </summary>
public class DomOpcodeTests
{
    private static readonly string Code = WithoutComments(File.ReadAllText(Path.Combine(RepoRoot(), "src", "NetWasm.UI.Browser", "dom.mjs")));

    private static readonly Dictionary<string, int> Declared = Regex.Matches(Code, @"^const OP_(\w+) = (\d+);", RegexOptions.Multiline)
        .ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value));

    [Fact]
    public void Dom_mjs_has_no_reference_to_the_old_OP_object()
    {
        var left = Regex.Matches(Code, @"\bOP\.\w+").Select(m => m.Value).Distinct().ToList();
        Assert.Empty(left);
    }

    [Fact]
    public void Every_opcode_dom_mjs_uses_is_declared()
    {
        Assert.NotEmpty(Declared);
        var used = Regex.Matches(Code, @"\bOP_(\w+)\b").Select(m => m.Groups[1].Value).Distinct();
        Assert.DoesNotContain(used, name => !Declared.ContainsKey(name));
    }

    [Fact]
    public void Every_opcode_dom_mjs_declares_has_the_number_of_the_same_Op()
    {
        // dom.mjs declares the ops it applies; others are applied elsewhere, so this checks dom.mjs's against Op, not
        // the reverse.
        var wrong = Declared
            .Where(d => !Enum.TryParse<Op>(d.Key, out var op) || (int)op != d.Value)
            .Select(d => $"OP_{d.Key} = {d.Value}")
            .ToList();
        Assert.Empty(wrong);
    }

    // Line and block comments out, so prose that names an op (for example "dom.mjs, OP.Mount") isn't counted. Strings
    // in dom.mjs hold no "//" or "/*" that this would cut, and an op name never appears inside one.
    private static string WithoutComments(string code) =>
        Regex.Replace(Regex.Replace(code, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"(?<![:'""])//[^\n]*", string.Empty);

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NetWasm.UI.slnx not found above the test output.");
    }
}
