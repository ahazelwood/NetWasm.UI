using System.Text;
using NetWasm.UI.Dom;
using NetWasm.UI.Routing;

namespace NetWasm.UI.Tests;

/// <summary>
/// <see cref="Utf8"/> must write and read exactly what <c>Encoding.UTF8</c> does (it replaces it to keep the base
/// library's encoder out of the Wasm module), so every test compares with it: all scalar values and surrogates, every
/// short byte sequence, the Unicode standard's examples of invalid input, and seeded random input.
/// </summary>
public class Utf8Tests
{
    private static readonly UTF8Encoding Reference = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private static void AssertEncodesLikeReference(string value)
    {
        var expected = Reference.GetBytes(value);
        Assert.Equal(expected.Length, Utf8.Count(value));
        Assert.Equal(expected, Utf8.GetBytes(value));
    }

    private static void AssertDecodesLikeReference(byte[] bytes)
    {
        Assert.Equal(Reference.GetString(bytes), Utf8.GetString(bytes, 0, bytes.Length));
    }

    [Fact]
    public void Every_scalar_value_encodes_like_Encoding_UTF8_and_reads_back()
    {
        // U+0000..U+10FFFF without the surrogates: 1,112,064 values, one buffer for all of them.
        var buffer = new byte[4];
        for (var cp = 0; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF)
            {
                continue;
            }

            var s = char.ConvertFromUtf32(cp);
            var expected = Reference.GetBytes(s);
            var count = Utf8.Count(s);
            if (count != expected.Length)
            {
                Assert.Fail($"U+{cp:X4}: count {count}, expected {expected.Length}");
            }

            var written = Utf8.Write(s, buffer, 0);
            if (written != expected.Length || !buffer.AsSpan(0, written).SequenceEqual(expected))
            {
                Assert.Fail($"U+{cp:X4}: wrote {Convert.ToHexString(buffer, 0, written)}, expected {Convert.ToHexString(expected)}");
            }

            if (Utf8.GetString(buffer, 0, written) != s)
            {
                Assert.Fail($"U+{cp:X4} does not read back");
            }
        }
    }

    [Fact]
    public void A_lone_surrogate_is_written_as_U_FFFD_as_Encoding_UTF8_writes_it()
    {
        for (var c = 0xD800; c <= 0xDFFF; c++)
        {
            var lone = ((char)c).ToString();
            AssertEncodesLikeReference(lone);
            AssertEncodesLikeReference("a" + lone + "b");
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD }, Utf8.GetBytes(lone));
        }
    }

    [Theory]
    [InlineData("\uDC00\uD800")]          // low then high: two lone surrogates
    [InlineData("\uD800\uD800\uDC00")]    // a lone high, then a pair
    [InlineData("\uD83D")]                // a high surrogate at the end
    [InlineData("x\uD83Dy")]              // a high surrogate before a non-surrogate
    [InlineData("\uD83D\uDE00\uDE00")]    // a pair, then a lone low
    [InlineData("😀")]                    // U+1F600
    [InlineData("\U0010FFFF")]            // the last code point
    [InlineData("\U00010000")]            // the first supplementary one
    public void Surrogate_edge_cases_encode_like_Encoding_UTF8(string value)
    {
        AssertEncodesLikeReference(value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain ASCII")]
    [InlineData("\0nul and \u007F")]
    [InlineData("é ü ß ñ ø")]                         // Latin, 2 bytes
    [InlineData("Ελληνικά Кириллица עברית العربية")]   // Greek, Cyrillic, Hebrew, Arabic (right to left)
    [InlineData("中文 日本語 한국어")]                    // CJK, 3 bytes
    [InlineData("हिन्दी ไทย")]                          // combining marks
    [InlineData("e\u0301 a\u0308")]                  // decomposed accents
    [InlineData("👩‍👩‍👧‍👦 🇸🇪 👍🏽")]                     // joiners, flags and skin tones (4-byte sequences and ZWJ)
    [InlineData("\u200F\u202E\uFEFF\uFFFD\uFFFF")]   // bidi controls, BOM, the replacement char and a noncharacter
    public void Text_in_many_scripts_encodes_like_Encoding_UTF8_and_reads_back(string value)
    {
        AssertEncodesLikeReference(value);
        var bytes = Utf8.GetBytes(value);
        Assert.Equal(value, Utf8.GetString(bytes, 0, bytes.Length));
    }

    [Fact]
    public void Count_from_an_index_counts_the_rest_only()
    {
        const string s = "abc😀é";
        Assert.Equal(Reference.GetByteCount(s), Utf8.Count(s, 0));
        Assert.Equal(Reference.GetByteCount(s[3..]), Utf8.Count(s, 3));
        Assert.Equal(0, Utf8.Count(s, s.Length));
        // An index inside a pair counts the low half alone: a lone surrogate, three bytes.
        Assert.Equal(3 + 2, Utf8.Count(s, 4));
    }

    [Fact]
    public void Write_puts_the_bytes_at_the_offset_and_touches_nothing_else()
    {
        var buffer = new byte[20];
        Array.Fill(buffer, (byte)0xAA);
        var written = Utf8.Write("aé😀", buffer, 5);

        Assert.Equal(7, written);
        Assert.Equal(Reference.GetBytes("aé😀"), buffer[5..12]);
        Assert.All(buffer[..5], b => Assert.Equal(0xAA, b));
        Assert.All(buffer[12..], b => Assert.Equal(0xAA, b));
    }

    [Fact]
    public void GetBytes_of_an_empty_string_is_empty()
    {
        Assert.Empty(Utf8.GetBytes(string.Empty));
    }

    [Fact]
    public void Every_one_and_two_byte_input_reads_like_Encoding_UTF8()
    {
        var one = new byte[1];
        var two = new byte[2];
        for (var a = 0; a < 256; a++)
        {
            one[0] = (byte)a;
            AssertDecodesLikeReference(one);
            for (var b = 0; b < 256; b++)
            {
                two[0] = (byte)a;
                two[1] = (byte)b;
                var expected = Reference.GetString(two);
                if (Utf8.GetString(two, 0, 2) != expected)
                {
                    Assert.Fail($"{a:X2} {b:X2}");
                }
            }
        }
    }

    [Fact]
    public void Every_lead_and_second_byte_with_sample_endings_reads_like_Encoding_UTF8()
    {
        // The second byte decides the range checks (E0, ED, F0, F4); the endings cover a valid continuation, an
        // invalid one, ASCII, and the input ending early.
        byte[][] endings = [[], [0x80], [0xBF], [0x80, 0x80], [0xBF, 0xBF], [0x41], [0x80, 0x41], [0xC0], [0xFF], [0x80, 0x80, 0x80]];
        for (var a = 0x80; a < 256; a++)
        {
            for (var b = 0; b < 256; b++)
            {
                foreach (var end in endings)
                {
                    var bytes = new byte[2 + end.Length];
                    bytes[0] = (byte)a;
                    bytes[1] = (byte)b;
                    end.CopyTo(bytes, 2);
                    var expected = Reference.GetString(bytes);
                    if (Utf8.GetString(bytes, 0, bytes.Length) != expected)
                    {
                        Assert.Fail(Convert.ToHexString(bytes));
                    }
                }
            }
        }
    }

    [Theory]
    // The Unicode standard's example of maximal subparts (chapter 3, U+FFFD substitution): one U+FFFD each.
    [InlineData("61 F1 80 80 E1 80 C2 62 80 63 80 BF 64", "a\uFFFD\uFFFD\uFFFDb\uFFFDc\uFFFD\uFFFDd")]
    [InlineData("C0 80", "\uFFFD\uFFFD")]                  // overlong NUL
    [InlineData("E0 80 80", "\uFFFD\uFFFD\uFFFD")]         // overlong 3-byte
    [InlineData("F0 80 80 80", "\uFFFD\uFFFD\uFFFD\uFFFD")] // overlong 4-byte
    [InlineData("ED A0 80", "\uFFFD\uFFFD\uFFFD")]         // an encoded surrogate
    [InlineData("F4 90 80 80", "\uFFFD\uFFFD\uFFFD\uFFFD")] // past U+10FFFF
    [InlineData("F5 80", "\uFFFD\uFFFD")]                  // never a lead byte
    [InlineData("E2 82", "\uFFFD")]                        // cut short at the end
    [InlineData("E2 82 41", "\uFFFDA")]                    // cut short by ASCII, which is kept
    [InlineData("80", "\uFFFD")]                           // a lone continuation byte
    [InlineData("EF BB BF 41", "\uFEFFA")]                 // a BOM is a character, not skipped
    public void Invalid_input_reads_as_U_FFFD_per_maximal_subpart(string hex, string expected)
    {
        var bytes = Convert.FromHexString(hex.Replace(" ", ""));
        Assert.Equal(expected, Utf8.GetString(bytes, 0, bytes.Length));
        AssertDecodesLikeReference(bytes);
    }

    [Fact]
    public void GetString_reads_only_the_given_range()
    {
        var bytes = Reference.GetBytes("xxé😀yy");
        Assert.Equal("é😀", Utf8.GetString(bytes, 2, bytes.Length - 4));
        Assert.Equal(string.Empty, Utf8.GetString(bytes, 3, 0));
        // A range that ends inside a sequence reads it as cut short.
        Assert.Equal("\uFFFD", Utf8.GetString(bytes, 2, 1));
    }

    [Fact]
    public void ASCII_runs_of_every_length_around_other_bytes_read_like_Encoding_UTF8()
    {
        // GetString copies ASCII 16 bytes at a time and goes back to the byte loop at a non-ASCII byte: every run
        // length from 0 to 40 before and after it, at a start that is not the array's first byte, crosses each block
        // edge both ways. The middle covers each sequence length, an invalid byte and a sequence cut short by ASCII.
        byte[][] middles = [[0xC3, 0xA9], [0xE2, 0x82, 0xAC], [0xF0, 0x9F, 0x98, 0x80], [0x80], [0xE2, 0x82]];
        foreach (var middle in middles)
        {
            for (var before = 0; before <= 40; before++)
            {
                for (var after = 0; after <= 40; after++)
                {
                    var bytes = new byte[3 + before + middle.Length + after + 2];
                    Array.Fill(bytes, (byte)0xFF); // invalid on both sides of the range, so a read past it shows up
                    for (var k = 0; k < before; k++)
                    {
                        bytes[3 + k] = (byte)('a' + (k % 26));
                    }

                    middle.CopyTo(bytes, 3 + before);
                    for (var k = 0; k < after; k++)
                    {
                        bytes[3 + before + middle.Length + k] = (byte)('A' + (k % 26));
                    }

                    var count = before + middle.Length + after;
                    var expected = Reference.GetString(bytes, 3, count);
                    if (Utf8.GetString(bytes, 3, count) != expected)
                    {
                        Assert.Fail($"middle {Convert.ToHexString(middle)}, {before} bytes before, {after} after");
                    }
                }
            }
        }
    }

    [Fact]
    public void Words_of_other_chars_between_lone_ASCII_bytes_read_like_Encoding_UTF8()
    {
        // After a non-ASCII char, GetString starts a 16-byte block only where two ASCII bytes follow each other, as
        // between Russian words: words of 1 to 6 chars of each kind, with 1 to 3 ASCII bytes between them, cut at
        // every length up to 80 bytes and read from a start that is not the array's first byte. The kinds cover the
        // two- and three-byte shortcuts and the general decoder (E0, ED, four bytes, an invalid byte, a cut-short
        // sequence).
        byte[][] letters = [[0xD0, 0xB4], [0xC3, 0xA9], [0xE3, 0x81, 0x82], [0xE0, 0xA4, 0x95], [0xED, 0x9F, 0xBF], [0xF0, 0x9F, 0x98, 0x80], [0x80], [0xE2, 0x82]];
        foreach (var letter in letters)
        {
            for (var word = 1; word <= 6; word++)
            {
                for (var gap = 1; gap <= 3; gap++)
                {
                    var text = new List<byte>();
                    while (text.Count < 80)
                    {
                        for (var k = 0; k < word; k++)
                        {
                            text.AddRange(letter);
                        }

                        for (var k = 0; k < gap; k++)
                        {
                            text.Add((byte)(k == 0 ? ' ' : ','));
                        }
                    }

                    for (var count = 0; count <= 80; count++)
                    {
                        var bytes = new byte[3 + count + 2];
                        Array.Fill(bytes, (byte)0xFF); // invalid on both sides of the range, so a read past it shows up
                        text.CopyTo(0, bytes, 3, count);
                        if (Utf8.GetString(bytes, 3, count) != Reference.GetString(bytes, 3, count))
                        {
                            Assert.Fail($"{Convert.ToHexString(letter)} x{word}, {gap} ASCII between, {count} bytes");
                        }
                    }
                }
            }
        }

        // And long text of this kind, past the stack buffer.
        AssertDecodesLikeReference(Reference.GetBytes(string.Concat(Enumerable.Repeat("Москва — столица России, и не только. ", 40))));
    }

    [Fact]
    public void Random_text_of_mixed_sequences_reads_like_Encoding_UTF8()
    {
        // Seeded, so a failure repeats: runs of ASCII, valid sequences of each length (the edges of E0, ED, F0 and F4
        // included), invalid bytes and cut-short sequences in random order, up to 600 bytes (past the stack buffer),
        // at a start of 0 to 3 bytes into the array.
        var random = new Random(20261223);
        for (var round = 0; round < 20000; round++)
        {
            var text = new List<byte>();
            var length = random.Next(4) == 0 ? random.Next(256, 600) : random.Next(0, 80);
            while (text.Count < length)
            {
                AddRandomSequence(random, text);
            }

            var start = random.Next(4);
            var bytes = new byte[start + text.Count + 2];
            Array.Fill(bytes, (byte)0xFF);
            text.CopyTo(bytes, start);
            if (Utf8.GetString(bytes, start, text.Count) != Reference.GetString(bytes, start, text.Count))
            {
                Assert.Fail($"round {round}: {Convert.ToHexString(bytes, start, text.Count)}");
            }
        }
    }

    // One piece of random UTF-8 text: mostly valid, sometimes not.
    private static void AddRandomSequence(Random random, List<byte> text)
    {
        switch (random.Next(10))
        {
            case 0:
            case 1:
            case 2:
                for (var k = random.Next(1, 20); k > 0; k--)
                {
                    text.Add((byte)random.Next(0x20, 0x7F));
                }

                break;
            case 3:
                text.Add((byte)(random.Next(2) == 0 ? ' ' : random.Next(0x80)));
                break;
            case 4:
                text.AddRange(Reference.GetBytes(((char)random.Next(0x80, 0x800)).ToString()));
                break;
            case 5:
                // Three bytes, with the edges next to E0's overlong forms and the surrogates (ED A0-BF) more often.
                int c = random.Next(4) switch
                {
                    0 => random.Next(0x800, 0x1000),
                    1 => random.Next(0xD000, 0xD800),
                    2 => random.Next(0xE000, 0x10000),
                    _ => random.Next(0x1000, 0xD000),
                };
                text.AddRange(Reference.GetBytes(((char)c).ToString()));
                break;
            case 6:
                text.AddRange(Reference.GetBytes(char.ConvertFromUtf32(random.Next(3) == 0 ? random.Next(0x10000, 0x40000) : random.Next(0x100000, 0x110000))));
                break;
            case 7:
                // A lead byte (or any byte from C0 up) cut short after 0 to 2 continuation bytes.
                text.Add((byte)random.Next(0xC0, 0x100));
                for (var k = random.Next(3); k > 0; k--)
                {
                    text.Add((byte)random.Next(0x80, 0xC0));
                }

                break;
            default:
                text.Add((byte)random.Next(0x80, 0x100));
                break;
        }
    }

    [Fact]
    public void Long_mostly_ASCII_text_reads_like_Encoding_UTF8()
    {
        // Over the stack buffer's size, with accented letters every few bytes, as in Swedish or German text.
        var text = string.Concat(Enumerable.Repeat("Smörgåsbord och Straße, naïve café. ", 40));
        AssertDecodesLikeReference(Reference.GetBytes(text));
        AssertDecodesLikeReference(Reference.GetBytes(new string('x', 5000) + "é" + new string('y', 37)));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 5)]                  // past the end
    [InlineData(3, 2)]                  // starts inside, ends past the end
    [InlineData(5, 0)]                  // an index past the end, even with nothing to read
    [InlineData(1, int.MaxValue)]       // a huge length from a malformed payload: refused before any buffer is sized by it
    public void GetString_refuses_a_range_outside_the_array(int index, int count)
    {
        var bytes = new byte[] { 0x61, 0x62, 0x63, 0x64 };
        Assert.Throws<ArgumentOutOfRangeException>(() => Utf8.GetString(bytes, index, count));
    }

    [Fact]
    public void GetString_accepts_an_empty_range_at_the_end()
    {
        Assert.Equal(string.Empty, Utf8.GetString(new byte[] { 0x61 }, 1, 0));
    }

    [Fact]
    public void An_event_payload_with_a_string_length_past_its_end_is_refused()
    {
        // Key length 0x7FFFFFFF with no bytes after it: the old decoder refused it too (ArgumentOutOfRangeException).
        var payload = new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F };
        Assert.Throws<ArgumentOutOfRangeException>(() => DomEvent.Decode("keydown", payload));
    }

    [Fact]
    public void A_count_past_int_MaxValue_is_refused()
    {
        // Count wraps to a negative number for a string of more than about 715 million 3-byte chars.
        Assert.Throws<OverflowException>(() => Utf8.Checked(-1));
        Assert.Throws<OverflowException>(() => Utf8.Checked(int.MinValue));
        Assert.Equal(0, Utf8.Checked(0));
        Assert.Equal(int.MaxValue, Utf8.Checked(int.MaxValue));
    }

    [Theory]
    [InlineData(255)]
    [InlineData(256)]   // the largest that decodes on the stack
    [InlineData(257)]   // the smallest that decodes into an array
    [InlineData(10_000)]
    public void Long_strings_on_either_side_of_the_stack_buffer_read_back(int bytes)
    {
        // Mixed 1- to 4-byte sequences, cut to exactly `bytes` bytes on a character boundary where possible.
        var sb = new StringBuilder();
        string[] parts = ["a", "é", "中", "😀"];
        var size = 0;
        for (var i = 0; size < bytes; i++)
        {
            var part = parts[i % parts.Length];
            var n = Reference.GetByteCount(part);
            if (size + n > bytes)
            {
                part = "a";
                n = 1;
            }

            sb.Append(part);
            size += n;
        }

        var s = sb.ToString();
        var encoded = Utf8.GetBytes(s);
        Assert.Equal(bytes, encoded.Length);
        Assert.Equal(s, Utf8.GetString(encoded, 0, encoded.Length));
        AssertDecodesLikeReference(encoded);
    }

    [Theory]
    [InlineData(0x61, 256)]
    [InlineData(0x61, 257)]
    [InlineData(0xFF, 256)]   // not a lead byte: one U+FFFD each
    [InlineData(0xFF, 257)]
    [InlineData(0x80, 256)]   // a lone continuation byte: one U+FFFD each
    [InlineData(0x80, 257)]
    public void One_char_for_every_byte_fills_the_buffer_exactly(byte value, int count)
    {
        // The most chars a run of bytes can give is one per byte, so these fill the stack buffer (256) to its last
        // char, or the array just past it, without going over.
        var bytes = new byte[count];
        Array.Fill(bytes, value);

        var s = Utf8.GetString(bytes, 0, count);

        Assert.Equal(count, s.Length);
        Assert.Equal(Reference.GetString(bytes), s);
    }

    [Fact]
    public void Random_bytes_read_like_Encoding_UTF8()
    {
        // Seeded, so a failure repeats. Biased to bytes 0x80 and up, where all the rules are.
        var random = new Random(20261221);
        for (var n = 0; n < 300_000; n++)
        {
            var bytes = new byte[random.Next(0, 13)];
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)(random.Next(4) == 0 ? random.Next(0x80) : random.Next(0x80, 0x100));
            }

            var expected = Reference.GetString(bytes);
            if (Utf8.GetString(bytes, 0, bytes.Length) != expected)
            {
                Assert.Fail(Convert.ToHexString(bytes));
            }
        }
    }

    [Fact]
    public void Random_strings_encode_like_Encoding_UTF8()
    {
        // Any UTF-16 code units, lone surrogates included.
        var random = new Random(1221);
        for (var n = 0; n < 100_000; n++)
        {
            var chars = new char[random.Next(0, 9)];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = random.Next(3) switch
                {
                    0 => (char)random.Next(0x80),
                    1 => (char)random.Next(0xD800, 0xE000),
                    _ => (char)random.Next(0x10000),
                };
            }

            var s = new string(chars);
            var expected = Reference.GetBytes(s);
            if (Utf8.Count(s) != expected.Length || !Utf8.GetBytes(s).AsSpan().SequenceEqual(expected))
            {
                Assert.Fail(string.Join(" ", chars.Select(c => ((int)c).ToString("X4"))));
            }
        }
    }

    [Theory]
    [InlineData("é")]
    [InlineData("abcdefé")]                 // non-ASCII after the ASCII fast path
    [InlineData("é😀\uD800 tail")]          // a lone surrogate in an op string
    [InlineData("中文中文中文中文中文中文中文中文")] // grows the buffer
    public void BatchWriter_writes_non_ASCII_strings_as_Encoding_UTF8_does(string value)
    {
        var w = new BatchWriter(4);
        w.String(value);
        var bytes = w.Take();

        var expected = Reference.GetBytes(value);
        Assert.Equal(expected.Length, BitConverter.ToInt32(bytes, 0));
        Assert.Equal(expected, bytes[4..]);
    }

    [Fact]
    public void BatchWriter_writes_many_non_ASCII_strings_in_a_row()
    {
        var w = new BatchWriter(4);
        var values = new[] { "ä", "ascii", "日本", "", "👍🏽", "z" };
        foreach (var v in values)
        {
            w.String(v);
        }

        var bytes = w.Take();
        var pos = 0;
        foreach (var v in values)
        {
            var len = BitConverter.ToInt32(bytes, pos);
            Assert.Equal(v, Reference.GetString(bytes, pos + 4, len));
            pos += 4 + len;
        }

        Assert.Equal(bytes.Length, pos);
    }

    [Fact]
    public void Event_strings_in_any_script_go_through_the_payload_and_back()
    {
        var e = new DomEvent("input", value: "Ελληνικά 中文 👩‍👩‍👧‍👦 \u202Eabc", key: "ä")
        {
            NewState = "öppen",
            PointerType = "pen✍",
            TargetId = 7,
        };

        var decoded = DomEvent.Decode("input", e.Encode());

        Assert.Equal(e.Key, decoded.Key);
        Assert.Equal(e.Value, decoded.Value);
        Assert.Equal(e.NewState, decoded.NewState);
        Assert.Equal(e.PointerType, decoded.PointerType);
    }

    [Fact]
    public void Bound_values_and_file_names_in_any_script_go_through_the_payload_and_back()
    {
        // A <select multiple> with non-ASCII option values, and files whose names, types and folder paths are not ASCII
        // (names come from the user's machine, in any language).
        var values = new[] { "Göteborg", "東京", "😀", "" };
        var files = new[]
        {
            new BrowserFile("résumé.pdf", 10, "application/pdf", null, "Документы/résumé.pdf") { Id = 1 },
            new BrowserFile("写真.jpg", 20, "image/jpeg") { Id = 2 },
        };
        var e = new DomEvent("change", "v") { Values = values, Files = files };

        var decoded = DomEvent.Decode("change", e.Encode());

        Assert.Equal(values, decoded.Values);
        Assert.Equal(new[] { "résumé.pdf", "写真.jpg" }, decoded.Files.Select(f => f.Name));
        Assert.Equal(new[] { "Документы/résumé.pdf", "写真.jpg" }, decoded.Files.Select(f => f.RelativePath));
        Assert.Equal(new[] { "application/pdf", "image/jpeg" }, decoded.Files.Select(f => f.ContentType));
    }

    [Fact]
    public void An_event_string_with_invalid_UTF_8_reads_as_U_FFFD()
    {
        // The browser's TextEncoder never writes invalid UTF-8, but a malformed payload must not throw. Layout: u8
        // flags, i32 button, clientX, clientY, then the key's length and bytes, then the value's.
        var payload = new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0xE2, 0x82, 0, 0, 0, 0 };
        Assert.Equal("\uFFFD", DomEvent.Decode("keydown", payload).Key);
    }

    [Theory]
    [InlineData("ä ö", "%C3%A4%20%C3%B6")]
    [InlineData("😀", "%F0%9F%98%80")]
    [InlineData("中/文?", "%E4%B8%AD%2F%E6%96%87%3F")]
    [InlineData("\u202E", "%E2%80%AE")]
    public void Url_percent_encodes_non_ASCII_as_UTF_8(string raw, string encoded)
    {
        Assert.Equal(encoded, Url.Encode(raw));
        Assert.Equal(Uri.EscapeDataString(raw), Url.Encode(raw));
        Assert.Equal(raw, Url.Decode(encoded));
    }

    [Theory]
    [InlineData("%C3", "\uFFFD")]              // cut short
    [InlineData("%C3%28", "\uFFFD(")]          // an invalid continuation, which is kept as its own char
    [InlineData("%FF%FE", "\uFFFD\uFFFD")]     // never valid in UTF-8
    [InlineData("%ED%A0%80", "\uFFFD\uFFFD\uFFFD")] // an encoded surrogate
    [InlineData("%E2%82%ACx%E2", "€x\uFFFD")]
    public void Url_decodes_invalid_UTF_8_escapes_as_Encoding_UTF8_did(string encoded, string expected)
    {
        Assert.Equal(expected, Url.Decode(encoded));
    }

    [Fact]
    public void A_lone_surrogate_in_a_URL_is_encoded_as_U_FFFD_as_before()
    {
        Assert.Equal("a%EF%BF%BDb", Url.Encode("a\uD800b"));
    }

    [Fact]
    public void NetWasm_UI_uses_its_own_UTF_8_and_not_Encoding_UTF8()
    {
        // Encoding.UTF8 brings the base library's whole encoder and decoder into the Wasm module (about 7 KB Brotli in
        // the Counter sample). Utf8 does the same work; this keeps the library from going back to it unnoticed. Code
        // inside #if NWUI_ISOLATED is built only for the .NET server, which downloads nothing, so it may use it.
        // Utf8.SystemEncoding.cs is the app's opt-in (NetWasmUIUseSystemUtf8): the compiler removes it from a module
        // that doesn't set the switch, as Utf8SystemEncodingTests check.
        var root = RepoRoot();
        var optIn = Path.Combine(root, "src", "NetWasm.UI", "Utf8.SystemEncoding.cs");
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src", "NetWasm.UI"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(optIn), StringComparison.OrdinalIgnoreCase))
            .Where(f => OutsideServerOnlyCode(File.ReadAllLines(f)).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && (l.Contains("Encoding.UTF8", StringComparison.Ordinal) || l.Contains("new UTF8Encoding", StringComparison.Ordinal))))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_guard_skips_only_the_server_only_branch_of_an_if()
    {
        string[] lines =
        [
            "a",
            "#if NWUI_ISOLATED",
            "server",
            "#if X",
            "nested",
            "#endif",
            "#else",
            "wasm",
            "#endif",
            "#if !NWUI_ISOLATED",
            "not server",
            "#endif",
            "b",
        ];
        Assert.Equal(["a", "wasm", "not server", "b"], OutsideServerOnlyCode(lines).Where(l => !l.StartsWith('#')));
    }

    // The lines of a file without those inside an `#if NWUI_ISOLATED` branch (up to its #else, #elif or #endif). One
    // pass with a depth counter, so nested #if blocks inside that branch end at the right #endif.
    private static IEnumerable<string> OutsideServerOnlyCode(IEnumerable<string> lines)
    {
        var skipDepth = 0;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (skipDepth > 0)
            {
                if (t.StartsWith("#if", StringComparison.Ordinal))
                {
                    skipDepth++;
                }
                else if (t.StartsWith("#endif", StringComparison.Ordinal)
                    || (skipDepth == 1 && (t.StartsWith("#else", StringComparison.Ordinal) || t.StartsWith("#elif", StringComparison.Ordinal))))
                {
                    skipDepth--;
                }

                continue;
            }

            if (t == "#if NWUI_ISOLATED")
            {
                skipDepth = 1;
                continue;
            }

            yield return line;
        }
    }

    internal static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NetWasm.UI.slnx not found above " + AppContext.BaseDirectory);
    }
}
