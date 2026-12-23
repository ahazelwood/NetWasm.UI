using System.Reflection;
using System.Text;
using System.Xml.Linq;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Tests;

// Turns the process-wide AppContext switch on, so these run alone: no other test may see it on halfway through.
[CollectionDefinition(nameof(Utf8SystemEncodingTests), DisableParallelization = true)]
public sealed class Utf8SystemEncodingCollection;

/// <summary>
/// The NetWasm.UI.UseSystemUtf8 switch (MSBuild: NetWasmUIUseSystemUtf8) sends <see cref="Utf8"/>'s calls to
/// <c>Encoding.UTF8</c>. The NetWasm compiler folds it only when three names agree: the
/// <c>[FeatureSwitchDefinition]</c> on the getter, the getter's signature in ILLink.Substitutions.xml (the default
/// where an app sets nothing) and the switch the MSBuild property sets. A rename that misses one would put both
/// encoders in every module, so these tests compare them.
/// </summary>
[Collection(nameof(Utf8SystemEncodingTests))]
public sealed class Utf8SystemEncodingTests
{
    private static readonly string[] Samples =
    [
        "", "a", "héllo wörld", "日本語のテキスト", "a\uD800b", "\uDC00", "😀 emoji", new string('x', 300) + "é",
    ];

    [Fact]
    public void The_switch_is_off_where_nothing_sets_it()
    {
        Assert.False(Utf8.UseSystemUtf8);
    }

    [Fact]
    public void With_the_switch_on_every_call_gives_what_Utf8_gives()
    {
        // Utf8's own results first, with the switch off.
        var expected = Samples.Select(s => (Count: Utf8.Count(s), Bytes: Utf8.GetBytes(s), Tail: Utf8.Count(s, s.Length / 2))).ToArray();
        AppContext.SetSwitch(Utf8.UseSystemUtf8Switch, true);
        try
        {
            Assert.True(Utf8.UseSystemUtf8);
            for (var i = 0; i < Samples.Length; i++)
            {
                var s = Samples[i];
                Assert.Equal(expected[i].Count, Utf8.Count(s));
                Assert.Equal(expected[i].Tail, Utf8.Count(s, s.Length / 2));
                Assert.Equal(expected[i].Bytes, Utf8.GetBytes(s));
                var buffer = new byte[expected[i].Count + 3];
                Assert.Equal(expected[i].Count, Utf8.Write(s, buffer, 3));
                Assert.Equal(expected[i].Bytes, buffer[3..]);
                Assert.Equal(Encoding.UTF8.GetString(expected[i].Bytes), Utf8.GetString(buffer, 3, expected[i].Count));
            }

            // Invalid input reads as U+FFFD, and a range outside the array throws, as with the switch off.
            Assert.Equal("a\uFFFDb", Utf8.GetString([0x61, 0xC0, 0x62], 0, 3));
            Assert.Throws<ArgumentOutOfRangeException>(() => Utf8.GetString(new byte[4], 2, 3));
            // The callers go through it: percent-encoding and back.
            Assert.Equal("%C3%A9%E6%97%A5", Url.Encode("é日"));
            Assert.Equal("é日", Url.Decode("%C3%A9%E6%97%A5"));
        }
        finally
        {
            AppContext.SetSwitch(Utf8.UseSystemUtf8Switch, false);
        }

        Assert.False(Utf8.UseSystemUtf8);
    }

    [Fact]
    public void With_the_switch_on_the_calls_reach_Encoding_UTF8()
    {
        // Both encoders give the same bytes, so only an error shows which one ran: Utf8 names the count for a range
        // outside the array, Encoding.UTF8 the index. Without this, dropping the dispatch would pass every other test.
        Assert.Equal("count", Assert.Throws<ArgumentOutOfRangeException>(() => Utf8.GetString(new byte[4], -1, 1)).ParamName);
        AppContext.SetSwitch(Utf8.UseSystemUtf8Switch, true);
        try
        {
            Assert.Equal("index", Assert.Throws<ArgumentOutOfRangeException>(() => Utf8.GetString(new byte[4], -1, 1)).ParamName);
            // A buffer one byte short: Encoding.UTF8 checks the room (ArgumentException); Utf8 would index past it.
            Assert.Throws<ArgumentException>(() => Utf8.Write("é", new byte[1], 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Utf8.Count("ab", 3));
            Assert.Throws<ArgumentNullException>(() => Utf8.GetBytes(null!));
        }
        finally
        {
            AppContext.SetSwitch(Utf8.UseSystemUtf8Switch, false);
        }
    }

    [Fact]
    public void The_getter_the_substitution_and_the_MSBuild_property_name_the_same_switch()
    {
        var getter = typeof(Utf8).GetProperty(nameof(Utf8.UseSystemUtf8), BindingFlags.Static | BindingFlags.NonPublic)!;
        var definition = getter.CustomAttributes.Single(a => a.AttributeType.FullName ==
            "System.Diagnostics.CodeAnalysis.FeatureSwitchDefinitionAttribute");
        Assert.Equal(Utf8.UseSystemUtf8Switch, definition.ConstructorArguments[0].Value);

        var root = Utf8Tests.RepoRoot();
        var library = Path.Combine(root, "src", "NetWasm.UI");
        var stub = XDocument.Load(Path.Combine(library, "ILLink", "ILLink.Substitutions.xml"))
            .Descendants("method").Single();
        Assert.Equal(typeof(Utf8).FullName, stub.Parent!.Attribute("fullname")!.Value);
        Assert.Equal($"System.Boolean {getter.GetMethod!.Name}()", stub.Attribute("signature")!.Value);
        Assert.Equal("stub", stub.Attribute("body")!.Value);
        Assert.Equal("false", stub.Attribute("value")!.Value);
        Assert.Equal(Utf8.UseSystemUtf8Switch, stub.Attribute("feature")!.Value);
        Assert.Equal("false", stub.Attribute("featurevalue")!.Value);
        Assert.Equal("true", stub.Attribute("featuredefault")!.Value);

        var targets = File.ReadAllText(Path.Combine(library, "build", "NetWasm.UI.targets"));
        Assert.Contains(
            $"<RuntimeHostConfigurationOption Include=\"{Utf8.UseSystemUtf8Switch}\" Value=\"$(NetWasmUIUseSystemUtf8)\" Trim=\"true\" />",
            targets,
            StringComparison.Ordinal);
    }
}
