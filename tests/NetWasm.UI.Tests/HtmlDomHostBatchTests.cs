using System.Buffers.Binary;
using System.Text;
using NetWasm.UI.Dom;
using NetWasm.UI.Server;

namespace NetWasm.UI.Tests;

/// <summary>
/// The server host reading a batch byte by byte: names it has read before, in any script, texts whose length doesn't
/// fit in the batch, and template clones that share what they don't change.
/// </summary>
public class HtmlDomHostBatchTests
{
    private sealed class Batch
    {
        private readonly List<byte> bytes = [];

        public Batch Op(Op op)
        {
            bytes.Add((byte)op);
            return this;
        }

        public Batch Int(int value)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, value);
            bytes.AddRange(b);
            return this;
        }

        public Batch Str(string value) => Raw(Encoding.UTF8.GetBytes(value));

        public Batch Raw(byte[] value)
        {
            Int(value.Length);
            bytes.AddRange(value);
            return this;
        }

        public Batch Byte(byte value)
        {
            bytes.Add(value);
            return this;
        }

        public Batch Element(int id, string tag) => Op(Dom.Op.CreateElement).Int(id).Str(tag);

        public Batch Attribute(int id, string name, string value) => Op(Dom.Op.SetAttribute).Int(id).Str(name).Str(value);

        /// <summary>A page's first names are not kept: after these, the names that follow are.</summary>
        public Batch FirstNames()
        {
            for (var i = 0; i < 40; i++)
            {
                Element(100, "i");
            }

            return this;
        }

        public Batch Mount(int id) => Op(Dom.Op.Mount).Int(id).Str("#app");

        public byte[] ToArray() => [.. bytes];
    }

    private static string Rendered(Batch batch)
    {
        var host = new HtmlDomHost();
        host.ApplyBatch(batch.ToArray());
        return host.Html();
    }

    // --- Names --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("data-größe")]
    [InlineData("data-名前")]
    [InlineData("データ")]
    [InlineData("данные")]
    [InlineData("data-שם")]
    [InlineData("data-😀")]
    [InlineData("data-e\u0301")]   // a letter and a combining accent, not the one letter below
    [InlineData("data-\u00e9")]
    public void A_name_in_any_script_comes_out_the_same_each_time_it_is_read(string name)
    {
        var html = Rendered(new Batch().FirstNames().Element(1, "p").Element(2, "p").Attribute(1, name, "a").Attribute(2, name, "b")
            .Op(Op.AppendChild).Int(1).Int(2).Mount(1));

        Assert.Equal($"<p {name}=\"a\"><p {name}=\"b\"></p></p>", html);
    }

    [Fact]
    public void A_tag_in_another_script_comes_out_the_same_each_time_it_is_read()
    {
        var html = Rendered(new Batch().FirstNames().Element(1, "x-größe").Element(2, "x-größe").Op(Op.AppendChild).Int(1).Int(2).Mount(1));

        Assert.Equal("<x-größe><x-größe></x-größe></x-größe>", html);
    }

    [Fact]
    public void Names_that_share_a_slot_or_look_alike_byte_by_byte_are_never_mixed_up()
    {
        // Every pair of letters from four scripts and lengths that fall in the same slots, over and over: a name must
        // never come out as one read earlier. "é" is the bytes C3 A9, which are also the letters "Ã©".
        string[] letters = ["a", "b", "Z", "-", "é", "Ã", "©", "ß", "я", "名", "😀", "\u0301"];
        var names = new List<string>();
        foreach (var x in letters)
        {
            foreach (var y in letters)
            {
                names.Add("n" + x + y);
                names.Add("n" + new string('q', 64) + x + y);
                names.Add(x + y + "n");
            }
        }

        var random = new Random(20261228);
        var batch = new Batch().Element(1, "p");
        var expected = new List<KeyValuePair<string, string>>();
        for (var i = 0; i < 5_000; i++)
        {
            var name = names[random.Next(names.Count)];
            batch.Attribute(1, name, i.ToString());
            var at = expected.FindIndex(p => p.Key == name);
            var pair = KeyValuePair.Create(name, i.ToString());
            if (at < 0)
            {
                expected.Add(pair);
            }
            else
            {
                expected[at] = pair;
            }
        }

        Assert.Equal("<p" + string.Concat(expected.Select(p => $" {p.Key}=\"{p.Value}\"")) + "></p>", Rendered(batch.Mount(1)));
    }

    [Fact]
    public void A_name_that_is_not_valid_text_does_not_become_a_name_read_before()
    {
        // The byte E9 alone is not UTF-8; it is also the number of the letter é.
        var html = Rendered(new Batch().FirstNames().Element(1, "p").Attribute(1, "é", "1")
            .Op(Op.SetAttribute).Int(1).Raw([0xE9]).Str("2").Mount(1));

        Assert.Equal("<p é=\"1\" \uFFFD=\"2\"></p>", html);
    }

    [Fact]
    public void Names_are_right_before_and_after_the_first_ones_of_a_page()
    {
        // 0 to 79 names, with the point from which they are kept among them.
        for (var count = 0; count < 80; count++)
        {
            var batch = new Batch().Element(1, "p");
            var expected = new StringBuilder("<p");
            for (var i = 0; i < count; i++)
            {
                batch.Attribute(1, "größe-" + i % 50, i.ToString());
            }

            for (var i = 0; i < Math.Min(count, 50); i++)
            {
                expected.Append($" größe-{i}=\"{(i + 50 < count ? i + 50 : i)}\"");
            }

            Assert.Equal(expected.Append("></p>").ToString(), Rendered(batch.Mount(1)));
        }
    }

    [Fact]
    public void A_small_page_does_not_pay_for_the_table_of_names()
    {
        var batch = new Batch().Element(1, "p").Attribute(1, "class", "a").Mount(1).ToArray();
        long Allocated()
        {
            var host = new HtmlDomHost();
            var before = GC.GetAllocatedBytesForCurrentThread();
            host.ApplyBatch(batch);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Allocated();
        Assert.InRange(Allocated(), 1, 1_000);   // the table alone is over 1,000
    }

    [Fact]
    public void An_empty_name_is_read_as_empty()
    {
        var host = new HtmlDomHost();
        host.ApplyBatch(new Batch().FirstNames().Element(1, "p").Attribute(1, "", "x").Mount(1).ToArray());

        Assert.Equal("x", host.Root!.GetAttribute(""));
    }

    // --- Lengths ------------------------------------------------------------------------------------------------

    public static TheoryData<string, byte[]> LengthsThatDoNotFit()
    {
        var data = new TheoryData<string, byte[]>();
        foreach (var length in new[] { -1, int.MinValue, -13, 2, 1_000, int.MaxValue })
        {
            // One byte follows each length.
            data.Add($"a tag of {length}", new Batch().Op(Op.CreateElement).Int(1).Int(length).Byte(0x70).ToArray());
            data.Add($"a text of {length}", new Batch().Op(Op.CreateText).Int(1).Int(length).Byte(0x70).ToArray());
            data.Add($"an attribute name of {length}", new Batch().Element(1, "p").Op(Op.SetAttribute).Int(1).Int(length).Byte(0x70).ToArray());
            data.Add($"an attribute value of {length}", new Batch().Element(1, "p").Op(Op.SetAttribute).Int(1).Str("id").Int(length).Byte(0x70).ToArray());
            data.Add($"a skipped selector of {length}", new Batch().Element(1, "p").Op(Op.Mount).Int(1).Int(length).Byte(0x70).ToArray());
            data.Add($"a skipped event of {length}", new Batch().Element(1, "p").Op(Op.AddListener).Int(1).Int(length).Byte(0x70).ToArray());
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LengthsThatDoNotFit))]
    public void A_text_whose_length_does_not_fit_in_the_batch_throws(string what, byte[] batch)
    {
        // Skipping a negative length went back in the batch, and could read the same ops for ever.
        var error = Assert.Throws<InvalidOperationException>(() => new HtmlDomHost().ApplyBatch(batch));

        Assert.True(error.Message.Contains("does not fit in the batch", StringComparison.Ordinal), what + ": " + error.Message);
    }

    [Fact]
    public void A_text_that_ends_with_the_batch_fits()
    {
        var host = new HtmlDomHost();
        host.ApplyBatch(new Batch().Op(Op.CreateText).Int(1).Str("end").ToArray());
        host.ApplyBatch(new Batch().Op(Op.CreateText).Int(2).Str("").ToArray());
        host.ApplyBatch(new Batch().Element(3, "p").Op(Op.AppendChild).Int(3).Int(1).Op(Op.AppendChild).Int(3).Int(2).Mount(3).ToArray());

        Assert.Equal("<p>end<!--nw--></p>", host.Html());   // the marker stands for the empty text
    }

    [Fact]
    public void A_batch_cut_off_anywhere_ends_in_an_error_or_where_an_op_ends()
    {
        var whole = new Batch().Element(1, "p").Attribute(1, "title", "größe").Op(Op.CreateText).Int(2).Str("x")
            .Op(Op.AppendChild).Int(1).Int(2).Mount(1).ToArray();
        var ends = 0;
        for (var length = 0; length <= whole.Length; length++)
        {
            var error = Record.Exception(() => new HtmlDomHost().ApplyBatch(whole.AsSpan(0, length)));
            if (error is null)
            {
                ends++;
            }
            else
            {
                Assert.IsType<InvalidOperationException>(error);
            }
        }

        Assert.Equal(6, ends);   // nothing at all, and after each of the five ops
    }

    /// <summary>Every op, whole, after a prelude that makes the nodes 1 (in the page) and 2 and the template 1.</summary>
    private static Dictionary<Op, byte[]> EveryOp()
    {
        static byte[] B(Op op, Func<Batch, Batch> rest) => rest(new Batch().Op(op)).ToArray();
        const byte keys = (byte)ListenerFlags.PreventDefaultKeys;
        return new()
        {
            [Op.CreateElement] = B(Op.CreateElement, b => b.Int(5).Str("p")),
            [Op.CreateSvgElement] = B(Op.CreateSvgElement, b => b.Int(5).Str("g")),
            [Op.CreateText] = B(Op.CreateText, b => b.Int(5).Str("x")),
            [Op.CreateAnchor] = B(Op.CreateAnchor, b => b.Int(5)),
            [Op.SetText] = B(Op.SetText, b => b.Int(2).Str("x")),
            [Op.SetTextInt] = B(Op.SetTextInt, b => b.Int(2).Int(7)),
            [Op.SetAttribute] = B(Op.SetAttribute, b => b.Int(1).Str("id").Str("x")),
            [Op.RemoveAttribute] = B(Op.RemoveAttribute, b => b.Int(1).Str("id")),
            [Op.SetProperty] = B(Op.SetProperty, b => b.Int(1).Str("value").Str("x")),
            [Op.SetBoolProperty] = B(Op.SetBoolProperty, b => b.Int(1).Str("checked").Byte(1)),
            [Op.SetSelectedValues] = B(Op.SetSelectedValues, b => b.Int(1).Int(2).Str("a").Str("b")),
            [Op.AppendChild] = B(Op.AppendChild, b => b.Int(1).Int(2)),
            [Op.InsertBefore] = B(Op.InsertBefore, b => b.Int(3).Int(2)),
            [Op.Remove] = B(Op.Remove, b => b.Int(3)),
            [Op.RemoveAnimated] = B(Op.RemoveAnimated, b => b.Int(3)),
            [Op.RemoveRange] = B(Op.RemoveRange, b => b.Int(3).Int(3)),
            [Op.Release] = B(Op.Release, b => b.Int(2)),
            [Op.ReleaseBlock] = B(Op.ReleaseBlock, b => b.Int(2).Int(1)),
            [Op.AddListener] = B(Op.AddListener, b => b.Int(1).Str("keydown").Int(9).Byte(keys).Str("Enter")),
            [Op.RemoveListener] = B(Op.RemoveListener, b => b.Int(1).Int(9)),
            [Op.AddGlobalListener] = B(Op.AddGlobalListener, b => b.Byte(0).Str("keydown").Int(9).Byte(keys).Str("Enter").Int(0)),
            [Op.RemoveGlobalListener] = B(Op.RemoveGlobalListener, b => b.Int(9)),
            [Op.Mount] = B(Op.Mount, b => b.Int(1).Str("#app")),
            [Op.Portal] = B(Op.Portal, b => b.Int(2).Str("body")),
            [Op.Focus] = B(Op.Focus, b => b.Int(1)),
            [Op.FocusEdge] = B(Op.FocusEdge, b => b.Int(1).Byte(0)),
            [Op.Call] = B(Op.Call, b => b.Int(1).Str("show").Byte(2).Str("a").Str("b")),
            [Op.ObserveResize] = B(Op.ObserveResize, b => b.Int(1).Int(9)),
            [Op.ScrollTo] = B(Op.ScrollTo, b => b.Int(0).Byte(0).Int(0).Int(0).Int(0).Int(0)),
            [Op.DefineTemplate] = B(Op.DefineTemplate, b => b.Int(5).Str("<p></p>")),
            [Op.DefineSvgTemplate] = B(Op.DefineSvgTemplate, b => b.Int(5).Str("<g></g>")),
            [Op.TemplateListener] = B(Op.TemplateListener, b => b.Int(1).Int(0).Str("keydown").Byte(0).Byte(keys).Str("Enter")),
            [Op.CloneTemplate] = B(Op.CloneTemplate, b => b.Int(1).Int(5)),
        };
    }

    private static HtmlDomHost Prepared()
    {
        var host = new HtmlDomHost();
        host.ApplyBatch(new Batch().Element(1, "p").Op(Op.CreateText).Int(2).Str("two").Op(Op.CreateText).Int(3).Str("three")
            .Op(Op.AppendChild).Int(1).Int(3).Op(Op.DefineTemplate).Int(1).Str("<b></b>").Mount(1).ToArray());
        return host;
    }

    [Fact]
    public void Every_op_is_read_whole_and_throws_when_the_batch_ends_inside_it()
    {
        var ops = EveryOp();
        Assert.Equal(Enum.GetValues<Op>().Order(), ops.Keys.Order());   // a new op needs a line above
        foreach (var (op, bytes) in ops)
        {
            Prepared().ApplyBatch(bytes);
            for (var length = 1; length < bytes.Length; length++)
            {
                var error = Record.Exception(() => Prepared().ApplyBatch(bytes.AsSpan(0, length)));
                Assert.True(error is InvalidOperationException, $"{op} cut at {length} of {bytes.Length}: {error?.GetType().Name ?? "no error"}");
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(1 << 26)]
    [InlineData(1 << 30)]   // doubling the table never got there
    [InlineData(int.MaxValue)]
    public void A_node_id_that_no_page_can_have_throws(int id)
    {
        foreach (var batch in new[]
        {
            new Batch().Element(id, "p"),
            new Batch().Op(Op.CreateText).Int(id).Str("x"),
            new Batch().Op(Op.SetText).Int(id).Str("x"),
            new Batch().Op(Op.CloneTemplate).Int(1).Int(id),
            new Batch().Op(Op.CloneTemplate).Int(id).Int(5),
        })
        {
            Assert.Throws<InvalidOperationException>(() => Prepared().ApplyBatch(batch.ToArray()));
        }

        // Releasing one that isn't there does nothing, as for one that was never made.
        var host = Prepared();
        host.ApplyBatch(new Batch().Op(Op.Release).Int(id).Op(Op.ReleaseBlock).Int(id).Int(int.MaxValue).ToArray());
        Assert.Equal("<p>three</p>", host.Html());
    }

    // --- Whole renders ------------------------------------------------------------------------------------------

    private sealed class UserPage(string user, int rows, bool fail) : Component
    {
        protected override Node Build() => Html.Div(Html.Ul(Html.Each(
            () => Enumerable.Range(0, rows).ToList(),
            i => i,
            i => fail && i == rows - 1
                ? throw new InvalidOperationException(user)
                : Html.Li(Html.Attr("data-user", user), Html.Class(i % 2 == 0 ? "even" : "odd"), Html.Text(user + " " + i)))));
    }

    [Fact]
    public async Task Renders_for_many_users_at_once_and_after_larger_or_failed_ones_show_only_their_own_data()
    {
        static string Expected(string user, int rows) => "<div><ul>" + string.Concat(Enumerable.Range(0, rows).Select(
            i => $"<li data-user=\"{user}\" class=\"{(i % 2 == 0 ? "even" : "odd")}\">{user} {i}</li>"));

        await Task.WhenAll(Enumerable.Range(0, 60).Select(n => Task.Run(async () =>
        {
            var user = $"u{n}x";
            var rows = n % 7 == 0 ? 2_000 : 1 + n % 5;
            var options = new ServerRenderOptions { QueueTimeout = TimeSpan.FromMinutes(1), Timeout = TimeSpan.FromMinutes(1) };
            if (n % 5 == 0)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => ServerRenderer.RenderAsync(() => new UserPage(user, rows, fail: true), options));
                return;
            }

            var result = await ServerRenderer.RenderAsync(() => new UserPage(user, rows, fail: false), options);
            Assert.StartsWith(Expected(user, rows), result.Html);
            Assert.Equal(rows, result.Html.Split("data-user=").Length - 1);
        })));
    }

    // --- Template clones ----------------------------------------------------------------------------------------

    private const string Row = "<tr class=\"row\" $><td class=\"id\"><!--$--></td><td><a $ class=\"link\" href=\"#\">x</a><!--@--></td></tr>";
    private const string Plain = "<tr class=\"row\"><td class=\"id\"><!--nw--></td><td><a class=\"link\" href=\"#\">x</a><!----></td></tr>";

    [Fact]
    public void Each_hole_of_a_clone_is_its_own_node_in_document_order()
    {
        var holes = HtmlTemplate.Parse(Row, svg: false).Clone();

        Assert.Equal(4, holes.Length);
        Assert.Equal("tr", holes[0].Tag);
        Assert.Equal(HtmlNodeKind.Text, holes[1].Kind);
        Assert.Equal("a", holes[2].Tag);
        Assert.Equal(HtmlNodeKind.Comment, holes[3].Kind);
        Assert.Same(holes[0], holes[1].Parent!.Parent);
        Assert.Same(holes[0], holes[2].Parent!.Parent);
        Assert.Equal(Plain, holes[0].ToHtml());
    }

    [Fact]
    public void Changing_the_attributes_of_one_clone_leaves_the_template_and_the_other_clones_alone()
    {
        var template = HtmlTemplate.Parse(Row, svg: false);
        var before = template.Clone();
        var changed = template.Clone();

        changed[0].SetAttribute("class", "danger");
        changed[0].SetAttribute("data-user", "secret");
        changed[2].RemoveAttribute("href");
        changed[2].RemoveAttribute("not-there");
        changed[2].SetAttribute("class", "own");
        var after = template.Clone();

        Assert.Equal(Plain, before[0].ToHtml());
        Assert.Equal(Plain, after[0].ToHtml());
        Assert.Equal("<tr class=\"danger\" data-user=\"secret\"><td class=\"id\"><!--nw--></td><td><a class=\"own\">x</a><!----></td></tr>", changed[0].ToHtml());
    }

    [Fact]
    public void Removing_an_attribute_that_is_not_there_does_not_copy_the_templates_list()
    {
        var template = HtmlTemplate.Parse(Row, svg: false);
        var (first, second) = (template.Clone()[2], template.Clone()[2]);

        first.RemoveAttribute("not-there");
        Assert.Same(second.Attributes, first.Attributes);

        first.RemoveAttribute("href");
        Assert.NotSame(second.Attributes, first.Attributes);
        Assert.Null(first.GetAttribute("href"));
        Assert.NotNull(second.GetAttribute("href"));
    }

    [Fact]
    public void A_copy_of_a_changed_node_and_the_node_do_not_share_later_changes()
    {
        var node = HtmlTemplate.Parse(Row, svg: false).Clone()[0];
        node.SetAttribute("class", "one");
        var copy = node.DeepClone(null);

        node.SetAttribute("class", "two");
        copy.SetAttribute("id", "copy");

        Assert.Equal("two", node.GetAttribute("class"));
        Assert.Null(node.GetAttribute("id"));
        Assert.Equal("one", copy.GetAttribute("class"));
    }

    [Fact]
    public void Clones_made_and_changed_on_many_threads_never_show_each_others_attributes()
    {
        // As concurrent renders: the parsed template is one per process.
        var template = HtmlTemplate.Parse(Row, svg: false);

        Parallel.For(0, 2_000, i =>
        {
            var holes = template.Clone();
            holes[0].SetAttribute("data-user", i.ToString());
            holes[2].SetAttribute("href", "/user/" + i);
            var html = holes[0].ToHtml();
            Assert.Equal($"<tr class=\"row\" data-user=\"{i}\"><td class=\"id\"><!--nw--></td><td><a class=\"link\" href=\"/user/{i}\">x</a><!----></td></tr>", html);
        });

        Assert.Equal(Plain, template.Clone()[0].ToHtml());
    }

    // --- Text ---------------------------------------------------------------------------------------------------

    private static string Escaped(string text)
    {
        var sb = new StringBuilder();
        HtmlText.EscapeText(sb, text);
        return sb.ToString();
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("plain größe 名前 😀", "plain größe 名前 😀")]
    [InlineData("<", "&lt;")]
    [InlineData("<<>>", "&lt;&lt;&gt;&gt;")]
    [InlineData("<script>alert(1)</script>", "&lt;script&gt;alert(1)&lt;/script&gt;")]
    [InlineData("&lt;", "&amp;lt;")]
    [InlineData("a\u00a0b", "a&nbsp;b")]
    [InlineData("end&", "end&amp;")]
    [InlineData("\"quotes'", "\"quotes'")]
    public void Text_is_escaped_wherever_the_character_is(string text, string expected) => Assert.Equal(expected, Escaped(text));

    [Fact]
    public void Random_text_is_escaped_as_one_character_at_a_time_would_be()
    {
        var random = new Random(20261228);
        const string letters = "ab<>&\u00a0\"'é名\ud83d\ude00\ud83d\n\0";
        for (var round = 0; round < 2_000; round++)
        {
            var text = new string(Enumerable.Range(0, random.Next(40)).Select(_ => letters[random.Next(letters.Length)]).ToArray());
            var expected = string.Concat(text.Select(c => c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '\u00a0' => "&nbsp;",
                _ => c.ToString(),
            }));

            Assert.Equal(expected, Escaped(text));
        }
    }
}
