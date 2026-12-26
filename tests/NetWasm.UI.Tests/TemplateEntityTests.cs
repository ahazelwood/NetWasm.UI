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

    /// <summary>References that name no character, with a word of the message that says why.</summary>
    private static readonly (string Why, string[] References)[] Bad =
    {
        ("surrogate", new[] { "&#xD800;", "&#55296;", "&#xDFFF;", "&#57343;", "&#xdc00;", "&#x0D800;", "&#x00000D800;", "&#xD83D;&#xDE00;" }),
        ("NUL", new[] { "&#0;", "&#x0;", "&#X00;", "&#00000000000000000000;" }),
        ("U+10FFFF", new[] { "&#x110000;", "&#1114112;", "&#99999999;", "&#x7FFFFFF;", "&#x100000000;", "&#4294967296;", "&#123456789012345678901234567890;" }),
    };

    public static TheoryData<string, string, string> BadCases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var place in Places)
        {
            foreach (var (why, references) in Bad)
            {
                foreach (var reference in references)
                {
                    data.Add(place, reference, why);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BadCases))]
    public void A_reference_that_names_no_character_is_a_template_error_at_the_reference(string place, string reference, string why)
    {
        var template = string.Format(System.Globalization.CultureInfo.InvariantCulture, place, reference);

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.Null(result.Source);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Contains(why, result.Diagnostic.Message);
        var first = reference.Substring(0, reference.IndexOf(';') + 1);
        Assert.Contains($"'{first}'", result.Diagnostic.Message);
        Assert.Equal(template.IndexOf('&'), result.Diagnostic.Span.Start);
        Assert.Equal(first.Length, result.Diagnostic.Span.Length);
    }

    [Fact]
    public void The_error_is_at_the_bad_reference_after_good_ones()
    {
        const string template = "<div>\n  <p>&#65;  &amp;\n    &#x0001F600; &#0;</p>\n</div>";

        var result = TemplateCompiler.Compile("C:\\p\\Bad.nwui", template, "App", "C:\\p\\");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Equal(template.IndexOf("&#0;", StringComparison.Ordinal), result.Diagnostic.Span.Start);
        Assert.Equal(4, result.Diagnostic.Span.Length);
    }

    /// <summary>
    /// What the generator emits for the other references, in static text and in a static attribute (as C# string-literal
    /// text). Any number of leading zeros is fine, what isn't a whole reference is kept as written, and a noncharacter
    /// is kept, as the HTML spec keeps it.
    /// </summary>
    [Theory]
    [InlineData("&#1;", "\\u0001")]
    [InlineData("&#127;", "\\u007f")]
    [InlineData("&#160;", "\u00a0")]
    [InlineData("&#129;", "\\u0081")]
    [InlineData("&#141;", "\\u008d")]
    [InlineData("&#143;", "\\u008f")]
    [InlineData("&#144;", "\\u0090")]
    [InlineData("&#157;", "\\u009d")]
    [InlineData("&#x10FFFF;", "\U0010FFFF")]
    [InlineData("&#1114111;", "\U0010FFFF")]
    [InlineData("&#x0001F600;", "\U0001F600")]
    [InlineData("&#0000000000000000000065;", "A")]
    [InlineData("&#x6d;&#X6D;", "mm")]
    [InlineData("&#x;", "&amp;#x;")]
    [InlineData("&#;", "&amp;#;")]
    [InlineData("&#65 b", "&amp;#65 b")]
    [InlineData("&#0", "&amp;#0")]
    [InlineData("&#x110000 b", "&amp;#x110000 b")]
    [InlineData("&#+65;", "&amp;#+65;")]
    [InlineData("&# 65;", "&amp;# 65;")]
    [InlineData("&#-1;", "&amp;#-1;")]
    [InlineData("&#6A;", "&amp;#6A;")]
    [InlineData("&#x6G;", "&amp;#x6G;")]
    [InlineData("&#x6g;", "&amp;#x6g;")]
    [InlineData("&#x6:;", "&amp;#x6:;")]
    [InlineData("&#a;", "&amp;#a;")]
    [InlineData("&", "&amp;")]
    [InlineData("&#", "&amp;#")]
    [InlineData("&#x", "&amp;#x")]
    [InlineData("&#x41", "&amp;#x41")]
    [InlineData("&#&#65;", "&amp;#A")]
    [InlineData("&#xFFFE;", "\uFFFE")]
    [InlineData("&#xFFFF;", "\uFFFF")]
    [InlineData("&#x1F600;", "\U0001F600")]
    [InlineData("&#65;&#x42;", "AB")]
    public void Other_numeric_references_are_decoded_or_kept_as_written(string reference, string emitted)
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

    /// <summary>The HTML spec's table for the references old pages write as Windows-1252 bytes.</summary>
    [Theory]
    [InlineData(128, '€')]
    [InlineData(130, '‚')]
    [InlineData(131, 'ƒ')]
    [InlineData(132, '„')]
    [InlineData(133, '…')]
    [InlineData(134, '†')]
    [InlineData(135, '‡')]
    [InlineData(136, 'ˆ')]
    [InlineData(137, '‰')]
    [InlineData(138, 'Š')]
    [InlineData(139, '‹')]
    [InlineData(140, 'Œ')]
    [InlineData(142, 'Ž')]
    [InlineData(145, '‘')]
    [InlineData(146, '’')]
    [InlineData(147, '“')]
    [InlineData(148, '”')]
    [InlineData(149, '•')]
    [InlineData(150, '–')]
    [InlineData(151, '—')]
    [InlineData(152, '˜')]
    [InlineData(153, '™')]
    [InlineData(154, 'š')]
    [InlineData(155, '›')]
    [InlineData(156, 'œ')]
    [InlineData(158, 'ž')]
    [InlineData(159, 'Ÿ')]
    public void A_reference_to_a_Windows_1252_byte_is_the_character_browsers_show(int code, char shown)
    {
        foreach (var place in Places)
        {
            foreach (var reference in new[] { $"&#{code};", $"&#x{code:X};", $"&#x000000000{code:x};" })
            {
                var template = string.Format(System.Globalization.CultureInfo.InvariantCulture, place, $"a{reference}b");
                var result = TemplateCompiler.Compile("C:\\p\\Ok.nwui", template, "App", "C:\\p\\");
                Assert.True(result.Diagnostic is null, $"{template}: {result.Diagnostic?.Message}");
                Assert.Contains($"a{shown}b", result.Source);
            }
        }
    }
}
