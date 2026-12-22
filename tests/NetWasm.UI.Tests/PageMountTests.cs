using NetWasm.UI.Server;

namespace NetWasm.UI.Tests;

/// <summary>
/// <c>ServerRenderer.FindMount</c> finds the mount element and its end tag in a page as the browser parses it: what a
/// script, a style, a textarea, a title or a comment holds is text, not markup.
/// </summary>
public class PageMountTests
{
    private static string Content(string page)
    {
        var mount = ServerRenderer.FindMount(page, "app");
        return page.Substring(mount.ContentStart, mount.ContentEnd - mount.ContentStart);
    }

    [Theory]
    [InlineData("<script>document.body.innerHTML = '<div id=\"app\"></div>';</script>")]
    [InlineData("<SCRIPT type=\"module\">const html = `<main id='app'>`;</SCRIPT >")]
    [InlineData("<style>/* <div id=\"app\"> */</style>")]
    [InlineData("<title>&lt;div id=app&gt; <div id=\"app\"></title>")]
    [InlineData("<textarea><div id=\"app\"></div></textarea>")]
    [InlineData("<!-- <div id=\"app\"></div> -->")]
    public void An_id_in_a_script_style_textarea_title_or_comment_is_not_the_mount(string before)
    {
        var page = "<html><head>" + before + "</head><body><div id=\"app\">real</div></body></html>";

        Assert.Equal("real", Content(page));
    }

    [Theory]
    [InlineData("<script>if (a) document.write('</div>');</script>")]
    [InlineData("<style>p::after { content: \"</div>\" }</style>")]
    [InlineData("<!-- </div> -->")]
    [InlineData("<textarea></div></textarea>")]
    [InlineData("<script>const open = '<div>';</script>")]
    public void An_end_tag_in_a_script_style_textarea_or_comment_does_not_close_the_mount(string inside)
    {
        var page = "<body><div id=\"app\"><p>a</p>" + inside + "<p>b</p></div><footer>f</footer></body>";

        Assert.Equal("<p>a</p>" + inside + "<p>b</p>", Content(page));
    }

    [Fact]
    public void A_script_end_tag_needs_its_name_to_end_there()
    {
        var page = "<script>x = '</scripts>'; y = \"<div id='app'>\";</script ><div id=\"app\">real</div>";

        Assert.Equal("real", Content(page));
    }

    [Fact]
    public void A_mount_element_that_is_itself_raw_text_ends_at_its_own_end_tag()
    {
        var page = "<body><textarea id=\"app\"><b></textarea>after</body>";

        Assert.Equal("<b>", Content(page));
    }

    [Fact]
    public void An_unclosed_script_takes_the_rest_of_the_page_as_the_parser_does()
    {
        var page = "<body><script>let s = '<div id=\"app\"></div>';";

        Assert.Throws<ArgumentException>(() => ServerRenderer.FindMount(page, "app"));
    }

    [Theory]
    [InlineData("<body><div id=\"app\"><p>a</p><!-- not closed </div></body>")]
    [InlineData("<body><textarea id=\"app\">not closed")]
    [InlineData("<body><div id=\"app\"><p>a</p><script src=x")]
    public void A_mount_whose_end_tag_is_in_an_unclosed_comment_or_raw_text_has_no_end_tag(string page)
    {
        // An unclosed comment, an unclosed raw text mount and a script start tag cut off at the end of the page each
        // take the rest of the page, so nothing after them can close the mount.
        var error = Assert.Throws<ArgumentException>(() => ServerRenderer.FindMount(page, "app"));

        Assert.Contains("has no end tag", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<!-->")]
    [InlineData("<!--->")]
    public void An_empty_comment_ends_where_the_parser_ends_it(string empty)
    {
        // Before the mount: read as the start of a comment, it would run to the "-->" after the mount and hide it.
        var before = "<body>" + empty + "<div id=\"app\">real</div><!-- x --></body>";
        Assert.Equal("real", Content(before));

        // Inside the mount: read that way, it would hide the end tag and close the mount at the footer's.
        var inside = "<body><div id=\"app\"><p>a</p>" + empty + "</div><footer><!-- x --></footer></body>";
        Assert.Equal("<p>a</p>" + empty, Content(inside));
    }

    [Theory]
    [InlineData("<span title=\"<script>\">a</span>")]
    [InlineData("<span title='</div>'>a</span>")]
    [InlineData("<span data-x=\"<!--\">a</span>")]
    [InlineData("<span data-a = \"x>y\" data-b='</div>'>a</span>")]
    public void A_quoted_attribute_value_in_the_mount_starts_no_markup(string element)
    {
        // A '<' or '>' in a quoted value is text: no script to skip, no end tag, no comment, no early end of the tag.
        var page = "<body><div id=\"app\">" + element + "</div><script>s('</div>')</script><footer>f</footer></body>";

        Assert.Equal(element, Content(page));
    }

    [Theory]
    [InlineData("<script data-x=\"></script>\">x = '</div>';</script>")]
    [InlineData("<style data-x='a>b </style>'>p::after { content: \"</div>\" }</style>")]
    [InlineData("<script data-x=\"a>b\">x = '</div>';</script>")]
    public void A_quoted_gt_in_a_script_or_style_start_tag_in_the_mount_does_not_start_its_text(string element)
    {
        // Started at the quoted '>', the raw text would end at the "</script>" or "</style>" in the value, and the
        // "</div>" in the script or style would then close the mount.
        var page = "<body><div id=\"app\">" + element + "<p>b</p></div><footer>f</footer></body>";

        Assert.Equal(element + "<p>b</p>", Content(page));
    }

    [Fact]
    public void A_quote_that_follows_no_equals_sign_is_part_of_a_name_not_a_value()
    {
        // The parser reads a"b as an attribute name, so the '>' after it ends the tag and the "</div>" closes the mount.
        var page = "<body><div id=\"app\"><span a\"b>x</div><p>\"</p></body>";

        Assert.Equal("<span a\"b>x", Content(page));
    }

    [Fact]
    public void A_start_tag_cut_off_in_a_quoted_value_leaves_the_mount_without_an_end_tag()
    {
        var error = Assert.Throws<ArgumentException>(() => ServerRenderer.FindMount("<body><div id=\"app\"><span title=\"</div>", "app"));

        Assert.Contains("has no end tag", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Many_scripts_and_comments_before_and_inside_the_mount_are_each_skipped_whole()
    {
        // Each holds what looks like an id, an end tag and a cut-off script end tag.
        var noise = string.Concat(Enumerable.Repeat("<script>'</di' + 'v>' + '<div id=x>' + '</scrip'</script><!-- </div> -->", 20_000));
        var page = "<html><head>" + noise + "</head><body><div id=\"app\">" + noise + "real</div></body></html>";

        Assert.EndsWith("real", Content(page));
    }

    [Fact]
    public void InjectIntoPage_fills_the_real_mount_of_a_page_with_an_inline_script_that_names_it()
    {
        const string Page = "<html><head><script>if (!document.querySelector('#app')) document.body.innerHTML = '<div id=\"app\"></div>';</script></head>"
            + "<body><div id=\"app\">loading</div></body></html>";
        var result = new ServerRenderResult("<p>hi</p>", null, timedOut: false);

        var html = ServerRenderer.InjectIntoPage(Page, result);

        Assert.StartsWith(
            "<html><head><script>if (!document.querySelector('#app')) document.body.innerHTML = '<div id=\"app\"></div>';</script></head>"
            + "<body><div id=\"app\" " + ServerRenderer.HydrateAttribute + "><p>hi</p></div>",
            html);
    }
}
