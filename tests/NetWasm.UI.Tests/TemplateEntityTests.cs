using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Numeric character references the generator cannot or does not decode, in every place a template decodes
/// entities: static text and attributes, text and attributes beside an expression, component props and slot content.
/// </summary>
public sealed class TemplateEntityTests
{
    /// <summary>One template per decoding path; <c>{0}</c> is where the reference goes.</summary>
    public static readonly string[] Places =
    {
        "<p>{0}</p>",
        "<p title=\"{0}\"></p>",
        "<p>{0} @Count</p>",
        "<p title=\"{0} @Count\"></p>",
        "<div><Card Title=\"{0}\" /></div>",
        "<div><Card>{0}</Card></div>",
    };

    private static readonly string[] Surrogates =
    {
        "&#xD800;", "&#55296;", "&#xDFFF;", "&#57343;", "&#xdc00;", "&#x0D800;", "&#xD83D;&#xDE00;",
    };

    public static TheoryData<string, string> SurrogateCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var place in Places)
        {
            foreach (var reference in Surrogates)
            {
                data.Add(place, reference);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SurrogateCases))]
    public void A_surrogate_reference_is_a_template_error_at_the_reference(string place, string reference)
    {
        var template = string.Format(System.Globalization.CultureInfo.InvariantCulture, place, reference);

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Source);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains("surrogate", result.Diagnostic.Message);
        var first = reference.Substring(0, reference.IndexOf(';') + 1);
        Assert.Contains($"'{first}'", result.Diagnostic.Message);
        Assert.Equal(template.IndexOf('&'), result.Diagnostic.Span.Start);
        Assert.Equal(first.Length, result.Diagnostic.Span.Length);
    }

    /// <summary>
    /// References the generator already handled without crashing, with what it emits for them in static text and in a
    /// static attribute (as C# string-literal text). They stay as they were: out of range, empty or unterminated ones
    /// are kept as written, <c>&amp;#0;</c> is a NUL, and a noncharacter is kept, as the HTML spec keeps it.
    /// </summary>
    [Theory]
    [InlineData("&#x110000;", "&amp;#x110000;")]
    [InlineData("&#99999999;", "&amp;#99999999;")]
    [InlineData("&#x7FFFFFF;", "&amp;#x7FFFFFF;")]
    [InlineData("&#123456789012345678901234567890;", "&amp;#123456789012345678901234567890;")]
    [InlineData("&#x;", "&amp;#x;")]
    [InlineData("&#;", "&amp;#;")]
    [InlineData("&#65 b", "&amp;#65 b")]
    [InlineData("&#0;", "\\0")]
    [InlineData("&#xFFFE;", "\uFFFE")]
    [InlineData("&#xFFFF;", "\uFFFF")]
    [InlineData("&#x1F600;", "\U0001F600")]
    [InlineData("&#65;&#x42;", "AB")]
    public void Other_numeric_references_compile_as_before(string reference, string emitted)
    {
        foreach (var place in Places)
        {
            var template = string.Format(System.Globalization.CultureInfo.InvariantCulture, place, reference);
            var result = TemplateCompiler.Compile("C:\\p\\Ok.nwui", template, "App", "C:\\p\\");
            Assert.True(result.Diagnostic is null, $"{template}: {result.Diagnostic?.Message}");
            Assert.NotNull(result.Source);
        }

        var text = TemplateCompiler.Compile("C:\\p\\Ok.nwui", $"<p>{reference}</p>", "App", "C:\\p\\").Source!;
        Assert.Contains($"<p>{emitted}</p>", text);

        var attribute = TemplateCompiler.Compile("C:\\p\\Ok.nwui", $"<p title=\"{reference}\"></p>", "App", "C:\\p\\").Source!;
        Assert.Contains($"<p title=\\\"{emitted}\\\"></p>", attribute);
    }
}
