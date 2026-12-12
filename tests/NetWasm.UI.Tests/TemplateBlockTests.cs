using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

/// <summary>
/// Top-level blocks owned by a package (<c>NetWasmUITemplateBlocks</c>): a listed tag beside the root element is left
/// out of the component; an unlisted one is the NWUI002 error it always was.
/// </summary>
public class TemplateBlockTests
{
    private const string Root = "<div class=\"card\">\n  <h2>@Title</h2>\n</div>\n\n@prop string Title = \"\";\n";

    private static CompiledTemplate Compile(string template, string? blocks = null) =>
        TemplateCompiler.Compile("C:\\p\\Card.nwui", template, "App", "C:\\p\\", templateBlocks: blocks);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ; ")]
    [InlineData("i18n")]
    [InlineData("doc")]
    public void A_block_whose_tag_is_not_listed_is_NWUI002(string? blocks)
    {
        var result = Compile(Root + "\n<docs>Shows a title.</docs>\n", blocks);

        Assert.Null(result.Source);
        Assert.Equal("NWUI002", result.Diagnostic!.Id);
        Assert.Equal("A template must have exactly one root node; wrap the content in an element.", result.Diagnostic.Message);
    }

    [Theory]
    [InlineData("docs")]
    [InlineData("style;docs")]
    [InlineData(" docs ;; i18n")]
    [InlineData(",docs")] // as NetWasm.UI.targets passes '$(NetWasmUITemplateBlocks);docs' to the compiler
    [InlineData("style,docs,i18n")]
    public void A_listed_block_is_left_out_of_the_component(string blocks)
    {
        var result = Compile(Root + "\n<docs lang=\"md\">\n  Shows @Title { in a card }.\n</docs>\n", blocks);

        Assert.Null(result.Diagnostic);
        Assert.Equal(Compile(Root).Source, result.Source);
    }

    [Fact]
    public void Blocks_can_stand_before_and_after_the_root_and_their_content_is_raw_text()
    {
        var text = "<docs>@if (x) { <b> }</docs>\n" + Root + "<i18n locale=en>{\"title\": \"@\"}</i18n><docs/>";
        var file = TemplateParser.Parse(text, "docs;i18n");

        Assert.Equal(new[] { "docs", "i18n", "docs" }, file.Blocks.Select(b => b.Tag));
        Assert.Equal("@if (x) { <b> }", file.Blocks[0].Content);
        Assert.Equal(text.IndexOf("@if", StringComparison.Ordinal), file.Blocks[0].ContentStart);
        Assert.Equal(0, file.Blocks[0].Start);
        Assert.Equal(text.IndexOf("</docs>", StringComparison.Ordinal) + 7, file.Blocks[0].End);
        Assert.Equal(("locale", "en"), (file.Blocks[1].Attributes[0].Name, file.Blocks[1].Attributes[0].Value));
        Assert.Equal("{\"title\": \"@\"}", file.Blocks[1].Content);
        Assert.Equal(string.Empty, file.Blocks[2].Content);
        Assert.Equal(text.Length, file.Blocks[2].End);
        Assert.Null(Compile(text, "docs;i18n").Diagnostic);
    }

    [Theory]
    [InlineData("style", "<style>.a { }</style>")]
    [InlineData("style", "<STYLE>.a { }</STYLE>")]
    [InlineData("style", "<Style>.a { }</Style>")]
    [InlineData("style", "<Style>.a { }</style>")]
    [InlineData("Style", "<style>.a { }</STYLE >")]
    [InlineData("STYLE", "<sTyLe media=\"print\">.a { }</StYlE>")]
    public void Block_tags_ignore_case_as_in_HTML(string blocks, string block)
    {
        var file = TemplateParser.Parse(Root + block, blocks);

        Assert.Equal(".a { }", Assert.Single(file.Blocks).Content);
        Assert.Equal(block.Substring(1, 5), file.Blocks[0].Tag); // as written in the template
        Assert.Equal(Compile(Root).Source, Compile(Root + block, blocks).Source);
    }

    [Fact]
    public void A_template_that_is_only_a_listed_block_compiles_as_before()
    {
        const string text = "<docs class=\"note\">\n  <p>@Text</p>\n</docs>\n\n@prop string Text = \"\";\n";

        var listed = Compile(text, "docs");

        Assert.Null(listed.Diagnostic);
        Assert.Equal(Compile(text).Source, listed.Source);
        Assert.Contains("<docs class=\\\"note\\\">", listed.Source);
    }

    [Fact]
    public void Only_top_level_elements_are_blocks()
    {
        const string text = "<div>\n  <docs>@Title</docs>\n</div>\n\n@prop string Title = \"\";\n";

        var file = TemplateParser.Parse(text, "docs");

        Assert.Empty(file.Blocks);
        Assert.Equal(Compile(text).Source, Compile(text, "docs").Source);
    }

    [Fact]
    public void The_end_tag_must_match_the_whole_name()
    {
        var file = TemplateParser.Parse(Root + "<docs>a</docs-x>b</docs >", "docs");

        Assert.Equal("a</docs-x>b", Assert.Single(file.Blocks).Content);
    }

    [Theory]
    [InlineData("<docs>never closed", "<docs> is never closed: add '</docs>'.")]
    [InlineData("<docs lang=\"md>x</docs>", "Unterminated value of 'lang' in <docs>.")]
    [InlineData("<docs>x</docs", "Expected '>' to end '</docs'.")]
    [InlineData("<docs lang=\"md\"", "Unterminated start tag <docs>.")]
    [InlineData("<docs \"md\">x</docs>", "Unexpected '\"' in <docs>.")]
    [InlineData("<docs =md>x</docs>", "Unexpected '=' in <docs>.")]
    public void A_malformed_block_is_a_syntax_error(string block, string message)
    {
        var result = Compile(Root + block, "docs");

        Assert.Equal("NWUI001", result.Diagnostic!.Id);
        Assert.Equal(message, result.Diagnostic.Message);
    }

    [Fact]
    public void Props_events_and_type_parameters_are_still_found_beside_a_block()
    {
        const string text = "@typeparam TItem\n<ul>@Title</ul>\n<docs>Write @( to group.</docs>\n@prop string Title = \"\";\n@event System.Action Pick;\n";

        Assert.Empty(TemplateCompiler.PropsOf("C:\\p\\List.nwui", text));
        Assert.Contains("List.Title", TemplateCompiler.PropsOf("C:\\p\\List.nwui", text, "docs"));
        Assert.Contains("List.Pick", TemplateCompiler.EventsOf("C:\\p\\List.nwui", text, "docs"));
        Assert.NotNull(TemplateCompiler.GenericComponentOf("C:\\p\\List.nwui", text, "docs"));
        Assert.Empty(TemplateCompiler.PropertiesOf("C:\\p\\List.nwui", text));
        Assert.Contains("List.Title", TemplateCompiler.PropertiesOf("C:\\p\\List.nwui", text, "docs")); // for @bind-title
    }

    [Fact]
    public void Model_binding_passes_see_the_component_beside_a_block()
    {
        const string text = "<Counter Step=\"2\" />\n<docs>Write @( to group.</docs>\n@prop int Max = 3;\n";

        Assert.False(TemplateCompiler.HasTypedLiterals(text));
        Assert.True(TemplateCompiler.HasTypedLiterals(text, "docs"));
        Assert.Null(TemplateCompiler.ComponentStubOf("C:\\p\\List.nwui", text, "App", "C:\\p\\"));
        Assert.Contains("Max", TemplateCompiler.ComponentStubOf("C:\\p\\List.nwui", text, "App", "C:\\p\\", "docs"));
    }
}
