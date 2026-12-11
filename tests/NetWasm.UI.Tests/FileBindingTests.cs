using NetWasm.UI.Dom;
using NetWasm.UI.Forms;
using NetWasm.UI.Generator;
using NetWasm.UI.Primitives;
using NetWasm.UI.Reactive;
using NetWasm.UI.Tests.Templates;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;
using static NetWasm.UI.Primitives.FileEvents;

namespace NetWasm.UI.Tests;

/// <summary>
/// Files: <see cref="BrowserFile"/> in event payloads, <see cref="Binding.BindFile(Model{BrowserFile?}, BindOptions?)"/>,
/// the file validators, <see cref="FileEvents.OnDropFiles"/> and <see cref="FileEvents.OnPasteFiles"/>, and releasing the browser's
/// files with the scope that received them.
/// </summary>
public class FileBindingTests : RendererTest
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    // Files as the browser reports them: each with its id in the host's file table.
    private static BrowserFile File(int id, string name, long size, string? type = null) =>
        new(name, size, type, Noon) { Id = id };

    private FakeDomHost.FakeNode MountInput(params Content[] content)
    {
        App.Mount(new Lambda(() => Div(Input(content))), "#app");
        return Dom.Query("input")!;
    }

    private void Pick(FakeDomHost.FakeNode input, params BrowserFile[] files) =>
        Fire(input, new DomEvent("change") { Files = files });

    // ---- the wire format ----

    [Fact]
    public void Files_survive_encoding_with_their_id_size_type_and_date()
    {
        var big = File(3, "movie – ünïcode.mp4", 5_000_000_000L, "video/mp4");
        var e = new DomEvent("change", "C:\\fakepath\\movie.mp4") { Files = new[] { big, File(4, "a.txt", 0) } };

        var decoded = DomEvent.Decode("change", e.Encode());

        Assert.Equal("C:\\fakepath\\movie.mp4", decoded.Value);
        Assert.Equal(2, decoded.Files.Count);
        var file = decoded.Files[0];
        Assert.Equal(3, file.Id);
        Assert.Equal("movie – ünïcode.mp4", file.Name);
        Assert.Equal(5_000_000_000L, file.Size);
        Assert.Equal("video/mp4", file.ContentType);
        Assert.Equal(Noon, file.LastModified);
        // The browser's blank type for an unknown file reads as null.
        Assert.Null(decoded.Files[1].ContentType);
    }

    [Fact]
    public void A_file_keeps_its_path_inside_a_folder_and_a_file_on_its_own_has_its_name()
    {
        var e = new DomEvent("drop")
        {
            Files = new[]
            {
                new BrowserFile("a.jpg", 1, "image/jpeg", null, "photos/2026/a.jpg") { Id = 1 },
                new BrowserFile("notes.txt", 1) { Id = 2 },
            },
        };

        var decoded = DomEvent.Decode("drop", e.Encode());

        Assert.Equal("photos/2026/a.jpg", decoded.Files[0].RelativePath);
        Assert.Equal("a.jpg", decoded.Files[0].Name);
        Assert.Equal("notes.txt", decoded.Files[1].RelativePath);
    }

    [Fact]
    public void A_file_without_a_date_has_none_and_a_date_of_1970_is_kept()
    {
        var e = new DomEvent("drop")
        {
            Files = new[] { new BrowserFile("pasted.png", 1) { Id = 1 }, new BrowserFile("old.txt", 1, "", DateTimeOffset.UnixEpoch) { Id = 2 } },
        };

        var decoded = DomEvent.Decode("drop", e.Encode());

        Assert.Null(decoded.Files[0].LastModified);
        Assert.Equal(DateTimeOffset.UnixEpoch, decoded.Files[1].LastModified);
    }

    [Fact]
    public void An_event_without_files_has_none_and_an_empty_list_still_says_files_came()
    {
        Assert.Empty(DomEvent.Decode("click", new DomEvent("click").Encode()).Files);
        Assert.False(DomEvent.Decode("click", new DomEvent("click").Encode()).CarriesFiles);

        var cleared = DomEvent.Decode("change", new DomEvent("change") { Files = Array.Empty<BrowserFile>() }.Encode());

        Assert.Empty(cleared.Files);
        Assert.True(cleared.CarriesFiles);
    }

    [Fact]
    public void Files_travel_with_select_values_and_composition()
    {
        var e = new DomEvent("input") { IsComposing = true, Values = new[] { "a" }, Files = new[] { File(9, "x.png", 1) } };

        var decoded = DomEvent.Decode("input", e.Encode());

        Assert.False(decoded.FilesCut);
        Assert.True(DomEvent.Decode("drop", new DomEvent("drop") { Files = Array.Empty<BrowserFile>(), FilesCut = true }.Encode()).FilesCut);
        Assert.True(decoded.IsComposing);
        Assert.Equal(new[] { "a" }, decoded.Values);
        Assert.Equal("x.png", Assert.Single(decoded.Files).Name);
    }

    // The files follow the values in the payload, and each is read only when asked for: values of every length
    // (empty, multi-byte) must be skipped exactly to find the files.
    private static readonly string[][] ValueLists = { new string[0], new[] { "" }, new[] { "a", "", "ß", "日本語", "😀" } };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Files_after_select_values_are_found_whatever_the_values(int list)
    {
        var values = ValueLists[list];
        var e = new DomEvent("change", "a") { Values = values, Files = new[] { File(3, "a.txt", 5), File(4, "b.png", 6) } };

        var filesFirst = DomEvent.Decode("change", e.Encode());
        var valuesFirst = DomEvent.Decode("change", e.Encode());

        Assert.Equal(new[] { "a.txt", "b.png" }, filesFirst.Files.Select(f => f.Name));
        Assert.Equal(values, filesFirst.Values);
        Assert.Equal(values, valuesFirst.Values);
        Assert.Equal(new[] { 5L, 6L }, valuesFirst.Files.Select(f => f.Size));
    }

    [Fact]
    public void Files_without_values_or_composition_are_read()
    {
        var decoded = DomEvent.Decode("drop", new DomEvent("drop") { Files = new[] { File(1, "x", 1) } }.Encode());

        Assert.Equal("x", Assert.Single(decoded.Files).Name);
        Assert.False(decoded.IsComposing);
        Assert.Empty(decoded.Values);
    }

    [Fact]
    public void Composition_and_files_are_both_read()
    {
        var decoded = DomEvent.Decode("input", new DomEvent("input") { IsComposing = true, Files = new[] { File(1, "x", 1) } }.Encode());

        Assert.True(decoded.IsComposing);
        Assert.Equal("x", Assert.Single(decoded.Files).Name);
    }

    [Fact]
    public void Files_without_a_pointer_type_keep_its_empty_length_as_dom_mjs_writes_it()
    {
        // pointerType is left out of a payload when empty, unless input data follows it: then its empty length
        // stays, so the input flags are not read as part of it.
        var bytes = new DomEvent("drop") { Files = new[] { File(7, "a", 2, "t") } }.Encode();

        var expected = new List<byte> { 0 };
        void Int(int v) { var b = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b, v); expected.AddRange(b); }
        void Double(double v) { var b = new byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteDoubleLittleEndian(b, v); expected.AddRange(b); }
        void Str(string s) { Int(s.Length); expected.AddRange(System.Text.Encoding.UTF8.GetBytes(s)); }
        Int(0); Int(0); Int(0); Str(""); Str("");             // button, clientX, clientY, key, value
        Int(0); Int(0); Str(""); Str("");                     // targetId, relatedTargetId, newState, pointerType
        expected.Add(4); Int(0);                              // input flags (files), no values
        Int(1); Int(7); Double(2); Double(Noon.ToUnixTimeMilliseconds()); Str("a"); Str("t"); Str("a"); // the path is the name

        Assert.Equal(expected.ToArray(), bytes);
        Assert.Equal("a", Assert.Single(DomEvent.Decode("drop", bytes).Files).Name);
    }

    [Fact]
    public void Files_with_a_pointer_type_are_read_after_it()
    {
        var decoded = DomEvent.Decode("drop", new DomEvent("drop") { PointerType = "mouse", Files = new[] { File(1, "x", 1) } }.Encode());

        Assert.Equal("mouse", decoded.PointerType);
        Assert.Equal("x", Assert.Single(decoded.Files).Name);
    }

    // ---- BindFile ----

    [Fact]
    public void A_file_input_binds_the_picked_file()
    {
        var file = new Signal<BrowserFile?>(null);
        var input = MountInput(BindFile(file));

        Assert.Equal("file", input.Attributes["type"]);
        Assert.False(input.Attributes.ContainsKey("multiple"));

        Pick(input, File(1, "cv.pdf", 2048, "application/pdf"), File(2, "extra.pdf", 1));

        Assert.Equal("cv.pdf", file.Value!.Name);
        Assert.Equal(2048, file.Value.Size);

        Pick(input);

        Assert.Null(file.Value);
    }

    [Fact]
    public void Setting_the_model_to_null_clears_the_input()
    {
        var file = new Signal<BrowserFile?>(null);
        var input = MountInput(BindFile(file));
        Pick(input, File(1, "a.png", 10));
        input.Properties["value"] = "C:\\fakepath\\a.png";

        file.Value = null;

        Assert.Equal("", input.Properties["value"]);
    }

    [Fact]
    public void A_list_binds_every_picked_file_and_the_input_allows_several()
    {
        var files = new Signal<IReadOnlyList<BrowserFile>>(Array.Empty<BrowserFile>());
        var input = MountInput(BindFile(files));

        Assert.True(input.Attributes.ContainsKey("multiple"));

        Pick(input, File(1, "a.png", 1), File(2, "b.png", 2));

        Assert.Equal(new[] { "a.png", "b.png" }, files.Value.Select(f => f.Name));

        input.Properties["value"] = "C:\\fakepath\\a.png";
        files.Value = Array.Empty<BrowserFile>();

        Assert.Equal("", input.Properties["value"]);
    }

    [Fact]
    public void A_file_field_is_touched_and_validated()
    {
        var form = new Form();
        var upload = form.Field<BrowserFile?>(null, FileValidators.MaxFileSize(1024), FileValidators.Accept("image/*,.pdf"));
        var after = 0;
        var input = MountInput(BindFile(upload, new BindOptions { After = () => after++ }));

        Assert.True(upload.IsValid);

        Pick(input, File(1, "huge.png", 4096, "image/png"));

        Assert.True(upload.Touched);
        Assert.Equal(1, after);
        Assert.Equal("Choose a file of at most 1 KB.", upload.Error);
        Assert.Equal("true", input.Attributes["aria-invalid"]);

        Pick(input, File(2, "notes.txt", 10, "text/plain"));
        Assert.Equal("Choose a file of type image/*,.pdf.", upload.Error);

        Pick(input, File(3, "Scan.PDF", 10, ""));
        Assert.True(upload.IsValid);
    }

    [Fact]
    public void Resetting_the_form_clears_the_file_input()
    {
        var form = new Form();
        var upload = form.Field<BrowserFile?>(null);
        var input = MountInput(BindFile(upload));
        Pick(input, File(1, "a.png", 1));
        input.Properties["value"] = @"C:\fakepath\a.png";

        form.Reset();

        Assert.Null(upload.Value);
        Assert.Equal("", input.Properties["value"]);
    }

    // ---- validators ----

    [Fact]
    public void File_validators_pass_no_file_and_check_size_type_and_count()
    {
        Assert.Null(FileValidators.MaxFileSize(10)(null));
        Assert.Null(FileValidators.MaxFileSize(10)(File(1, "a", 10)));
        Assert.Equal("Choose a file of at most 1.5 MB.", FileValidators.MaxFileSize(1_572_864)(File(1, "a", 2_000_000)));
        Assert.Equal("Choose a file of at most 512 bytes.", FileValidators.MaxFileSize(512)(File(1, "a", 513)));
        Assert.Equal("too big", FileValidators.MaxFileSize(1, "too big")(File(1, "a", 2)));

        var images = FileValidators.Accept(" image/* , .HEIC,application/pdf");
        Assert.Null(images(File(1, "a.jpg", 1, "image/jpeg")));
        Assert.Null(images(File(1, "IMG_1.heic", 1, "")));
        Assert.Null(images(File(1, "IMG_2.HEIC", 1)));
        Assert.Null(new BrowserFile("x", 1, "  ").ContentType);
        Assert.Null(images(File(1, "doc", 1, "Application/PDF")));
        Assert.NotNull(images(File(1, "a.heic.txt", 1, "text/plain")));
        Assert.NotNull(images(File(1, "image", 1, "")));

        // An empty pattern, as in "a,,b", matches nothing and doesn't stop the others.
        var gaps = FileValidators.Accept(".txt,,.pdf");
        Assert.Null(gaps(File(1, "a.pdf", 1)));
        Assert.Equal("Choose a file of type .txt,,.pdf.", gaps(File(1, "a.png", 1)));

        var two = FileValidators.MaxFiles(2);
        Assert.Null(two(new[] { File(1, "a", 1), File(2, "b", 1) }));
        Assert.Equal("Choose at most 2 files.", two(new[] { File(1, "a", 1), File(2, "b", 1), File(3, "c", 1) }));
        Assert.Equal("Choose at most 1 file.", FileValidators.MaxFiles(1)(new[] { File(1, "a", 1), File(2, "b", 1) }));
    }

    [Fact]
    public void Each_checks_every_item_and_reports_the_first_error()
    {
        var each = Validators.Each(FileValidators.MaxFileSize(10));

        Assert.Null(each(new[] { File(1, "a", 1), File(2, "b", 10) }));
        Assert.Equal("Choose a file of at most 10 bytes.", each(new[] { File(1, "a", 1), File(2, "b", 11), File(3, "c", 99) }));
        Assert.Null(each(null!));
    }

    // ---- drop and paste ----

    [Fact]
    public void A_drop_zone_takes_dropped_files_and_shows_when_files_are_over_it()
    {
        var dropped = new List<string>();
        var over = new Signal<bool>(false);
        App.Mount(new Lambda(() => Div(Attr("id", "zone"), Spread(OnDropFiles(files => dropped.AddRange(files.Select(f => f.Name)), over)),
            Span("Drop here"))), "#app");
        var zone = Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "zone")!;

        // Only drags of files are prevented: the browser would otherwise open the file.
        var flags = zone.Listeners.Values.ToDictionary(l => l.Event, l => (ListenerFlags)l.Flags);
        Assert.Equal(ListenerFlags.PreventDefaultFiles, flags["dragenter"]);
        Assert.Equal(ListenerFlags.PreventDefaultFiles, flags["dragover"]);
        Assert.Equal(ListenerFlags.PreventDefaultFiles, flags["drop"]);

        // A drag of text doesn't light the zone up.
        Fire(zone, new DomEvent("dragenter"));
        Assert.False(over.Value);
        Fire(zone, new DomEvent("dragleave"));

        // Entering a child fires dragenter on it before dragleave on the zone: still over.
        Fire(zone, new DomEvent("dragenter") { Files = Array.Empty<BrowserFile>() });
        Fire(zone, new DomEvent("dragenter") { Files = Array.Empty<BrowserFile>() });
        Fire(zone, new DomEvent("dragleave") { Files = Array.Empty<BrowserFile>() });
        Assert.True(over.Value);

        Fire(zone, new DomEvent("drop") { Files = new[] { File(1, "a.png", 1), File(2, "b.png", 1) } });

        Assert.False(over.Value);
        Assert.Equal(new[] { "a.png", "b.png" }, dropped);

        // After the drop the count starts again.
        Fire(zone, new DomEvent("dragenter") { Files = Array.Empty<BrowserFile>() });
        Assert.True(over.Value);
        Fire(zone, new DomEvent("dragleave") { Files = Array.Empty<BrowserFile>() });
        Assert.False(over.Value);
    }

    [Fact]
    public void Pasted_files_are_handed_over_and_a_paste_of_text_is_not()
    {
        var pasted = new List<string>();
        App.Mount(new Lambda(() => Div(Attr("id", "box"), Spread(OnPasteFiles(files => pasted.AddRange(files.Select(f => f.Name)))))), "#app");
        var box = Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "box")!;

        Assert.Equal(ListenerFlags.PreventDefaultFiles, (ListenerFlags)Assert.Single(box.Listeners.Values).Flags);

        Fire(box, new DomEvent("paste"));
        Fire(box, new DomEvent("paste") { Files = new[] { File(5, "image.png", 100, "image/png") } });

        Assert.Equal(new[] { "image.png" }, pasted);
    }

    // ---- releasing the browser's files ----

    [Fact]
    public void The_browser_lets_files_go_when_the_scope_that_received_them_is_disposed()
    {
        var show = new Signal<bool>(true);
        var file = new Signal<BrowserFile?>(null);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Input(BindFile(file))))), "#app");

        Pick(Dom.Query("input")!, File(11, "a.png", 1), File(12, "b.png", 1));
        Pick(Dom.Query("input")!, File(13, "c.png", 1));

        Assert.Empty(Dom.ReleasedFiles);

        show.Value = false;

        Assert.Equal(new[] { 11, 12, 13 }, Dom.ReleasedFiles.OrderBy(id => id));
    }

    [Fact]
    public void A_file_made_in_code_is_not_released()
    {
        var show = new Signal<bool>(true);
        var file = new Signal<BrowserFile?>(null);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Input(BindFile(file))))), "#app");

        Pick(Dom.Query("input")!, new BrowserFile("test.txt", 4));
        show.Value = false;

        Assert.Empty(Dom.ReleasedFiles);
        Assert.Equal("test.txt", file.Value!.Name);
    }

    [Fact]
    public void Release_lets_the_file_go_now_and_once_only()
    {
        var show = new Signal<bool>(true);
        var file = new Signal<BrowserFile?>(null);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Input(BindFile(file))))), "#app");
        Pick(Dom.Query("input")!, File(21, "a.png", 1));

        file.Value!.Release();
        file.Value.Release();

        Assert.Equal(new[] { 21 }, Dom.ReleasedFiles);
        Assert.Equal("a.png", file.Value.Name);

        // The scope's own release doesn't release it again.
        show.Value = false;
        Assert.Equal(new[] { 21 }, Dom.ReleasedFiles);
    }

    [Fact]
    public void Files_of_an_event_whose_listener_is_gone_are_neither_kept_nor_released()
    {
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(Attr("id", "zone"), Spread(OnDropFiles(_ => { })))))), "#app");
        var zone = Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "zone")!;
        var handler = Dom.HandlerFor(zone, "drop");

        // A dropped folder is read while the zone goes away: the drop arrives for a listener that no longer exists.
        // Nothing reads its files, so the browser drops them once the event is handled; .NET says nothing.
        show.Value = false;
        Renderer.Dispatch(handler, new DomEvent("drop") { Files = new[] { File(31, "a.txt", 1), File(32, "b.txt", 1) } }.Encode());

        Assert.Empty(Dom.KeptFiles);
        Assert.Empty(Dom.ReleasedFiles);
    }

    [Fact]
    public void Only_files_a_handler_reads_are_kept_and_each_once()
    {
        var reads = 0;
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => Div(
            Input(Attr("id", "ignored"), Type("file"), OnChange(_ => { })),
            Input(Attr("id", "read"), Type("file"), OnChange(e => reads += e.Files.Count + e.Files.Count)))))), "#app");

        Pick(Dom.Query("input", n => n.Attributes["id"] == "ignored")!, File(41, "a.txt", 1));
        Assert.Empty(Dom.KeptFiles);

        Pick(Dom.Query("input", n => n.Attributes["id"] == "read")!, File(42, "b.txt", 1), File(43, "c.txt", 1));
        Assert.Equal(4, reads);
        Assert.Equal(new[] { 42, 43 }, Dom.KeptFiles);

        show.Value = false;
        Assert.Equal(new[] { 42, 43 }, Dom.ReleasedFiles.OrderBy(id => id));
    }

    [Fact]
    public void A_drop_cut_short_by_the_limit_calls_too_many_after_the_files()
    {
        var calls = new List<string>();
        App.Mount(new Lambda(() => Div(Attr("id", "zone"),
            Spread(OnDropFiles(files => calls.Add("files " + files.Count), tooMany: () => calls.Add("too many"))))), "#app");
        var zone = Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "zone")!;

        Fire(zone, new DomEvent("drop") { Files = new[] { File(1, "a", 1) } });
        Fire(zone, new DomEvent("drop") { Files = new[] { File(2, "b", 1), File(3, "c", 1) }, FilesCut = true });

        Assert.Equal(new[] { "files 1", "files 2", "too many" }, calls);
    }

    [Fact]
    public void A_drop_zone_hands_its_own_limit_to_the_browser()
    {
        App.Mount(new Lambda(() => Div(
            Div(Attr("id", "default"), Spread(OnDropFiles(_ => { }))),
            Div(Attr("id", "big"), Spread(OnDropFiles(_ => { }, maxFiles: 50_000))))), "#app");
        FakeDomHost.FakeNode ById(string id) => Dom.Query("div", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

        Assert.False(ById("default").Properties.ContainsKey("nwuiMaxFiles"));
        Assert.Equal("50000", ById("big").Properties["nwuiMaxFiles"]);
        Assert.Throws<ArgumentOutOfRangeException>(() => OnDropFiles(_ => { }, maxFiles: 0));
    }

    [Fact]
    public void File_helpers_reject_null_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => OnDropFiles(null!));
        Assert.Throws<ArgumentNullException>(() => OnPasteFiles(null!));
        Assert.Throws<ArgumentNullException>(() => FileValidators.Accept(null!));
        Assert.Throws<ArgumentNullException>(() => Validators.Each<BrowserFile>(null!));
    }

    [Fact]
    public void A_dragover_of_files_changes_nothing_but_lets_the_drop_happen()
    {
        var over = new Signal<bool>(false);
        var dropped = 0;
        App.Mount(new Lambda(() => Div(Attr("id", "zone"), Spread(OnDropFiles(files => dropped += files.Count, over)))), "#app");
        var zone = Dom.Query("div", n => n.Attributes.TryGetValue("id", out var id) && id == "zone")!;

        Fire(zone, new DomEvent("dragover") { Files = Array.Empty<BrowserFile>() });

        Assert.False(over.Value);
        Assert.Equal(0, dropped);
    }

    [Fact]
    public void Template_file_binders_bind_a_file()
    {
        var one = new Signal<BrowserFile?>(null);
        var input = MountInput(Spread(TemplateRuntime.BindFile(one)));
        Pick(input, File(1, "a.txt", 1));
        Assert.Equal("a.txt", one.Value?.Name);
    }

    [Fact]
    public void Template_file_binders_bind_a_list()
    {
        var many = new Signal<IReadOnlyList<BrowserFile>>(Array.Empty<BrowserFile>());
        var input = MountInput(Spread(TemplateRuntime.BindFile(many)));
        Pick(input, File(1, "a.txt", 1), File(2, "b.txt", 1));
        Assert.Equal(new[] { "a.txt", "b.txt" }, many.Value.Select(f => f.Name));
    }

    // ---- templates ----

    [Fact]
    public void Bind_on_a_file_input_in_a_template_uses_BindFile()
    {
        var r = TemplateCompiler.Compile("C:\\p\\T.nwui", "<input type=\"file\" @bind=\"Upload\" />", "App", "C:\\p\\",
            binding: new BindSettings(true, false, null));

        Assert.Null(r.Diagnostic);
        Assert.Contains("BindFile(", r.Source);
    }

    // A file input bound to a string (FileNameBinds.nwui, built with NetWasmUIModelBinding on) compiles and binds the
    // input's value, as it did before files had a binder of their own: a signal, a form field, a plain property, and a
    // signal with @bind:after. The form field gives its input its own id, as without model binding.
    [Fact]
    public void Bind_on_a_file_input_to_a_string_binds_the_inputs_value_as_without_model_binding()
    {
        var view = new FileNameBinds();
        App.Mount(view, "#app");
        FakeDomHost.FakeNode Input(string id) => Dom.Query("input", n => n.Attributes.TryGetValue("id", out var v) && v == id)!;

        Fire(Input("signal"), "input", @"C:\fakepath\a.txt");
        Fire(Input(view.NameField.Id), "input", @"C:\fakepath\b.txt");
        Fire(Input("plain"), "input", @"C:\fakepath\😀.txt");
        Fire(Input("after"), "input", @"C:\fakepath\c.txt");

        Assert.Equal(@"C:\fakepath\c.txt", view.Name.Value);
        Assert.Equal(@"C:\fakepath\b.txt", view.NameField.Value);
        Assert.Equal(@"C:\fakepath\😀.txt", view.Plain);
        Assert.Equal(1, view.Changes);
    }

    // ---- the DropZone primitive ----

    private (FakeDomHost.FakeNode Zone, FakeDomHost.FakeNode Button, FakeDomHost.FakeNode Input) MountZone(DropZone zone)
    {
        zone.Attributes = [Attr("data-testid", "zone")];
        App.Mount(zone, "#app");
        return (Dom.Query("div", n => n.Attributes.TryGetValue("data-testid", out var id) && id == "zone")!,
            Dom.Query("button")!, Dom.Query("input")!);
    }

    [Fact]
    public void A_DropZone_takes_dropped_and_picked_files_and_its_button_opens_the_picker()
    {
        var taken = new List<string>();
        var (zone, button, input) = MountZone(new DropZone
        {
            Accept = "image/*",
            OnFiles = files => taken.AddRange(files.Select(f => f.Name)),
            ChildContent = new Slot(() => Text("Drop images here")),
        });

        Assert.Equal("idle", zone.Attributes["data-state"]);
        Assert.Equal("file", input.Attributes["type"]);
        Assert.Equal("image/*", input.Attributes["accept"]);
        Assert.True(input.Attributes.ContainsKey("multiple"));
        Assert.True(input.Attributes.ContainsKey("hidden"));
        Assert.Equal(input.Attributes["id"], button.Attributes["aria-controls"]);
        Assert.Contains("Browse files", Dom.Html);

        Fire(zone, new DomEvent("dragenter") { Files = Array.Empty<BrowserFile>() });
        Assert.Equal("over", zone.Attributes["data-state"]);
        Fire(zone, new DomEvent("drop") { Files = new[] { File(1, "a.png", 1), File(2, "b.png", 1) } });
        Assert.Equal("idle", zone.Attributes["data-state"]);

        Fire(button, "click");
        Assert.Contains(("Call", $"{input.Id} click()"), Dom.Log);

        // After a pick the input is cleared, so picking the same file again fires change again.
        var clears = Dom.Log.Count(l => l == ("SetProperty", $"{input.Id} value=''"));
        Pick(input, File(3, "c.png", 1));
        Assert.Equal(clears + 1, Dom.Log.Count(l => l == ("SetProperty", $"{input.Id} value=''")));

        Assert.Equal(new[] { "a.png", "b.png", "c.png" }, taken);
    }

    [Fact]
    public void A_DropZone_needs_room_for_at_least_one_file()
    {
        Exception? seen = null;
        App.OnError = ex => seen = ex;
        try
        {
            var thrown = Record.Exception(() => App.Mount(new DropZone { MaxFiles = 0 }, "#app"));

            Assert.Contains("at least one file", (thrown ?? seen)?.Message);
        }
        finally
        {
            App.OnError = null;
        }
    }

    [Fact]
    public void A_DropZone_takes_at_most_MaxFiles_and_tells_the_user_once()
    {
        var taken = new List<int>();
        var tooMany = 0;
        var (zone, _, input) = MountZone(new DropZone
        {
            MaxFiles = 2,
            OnFiles = files => taken.Add(files.Count),
            OnTooMany = () => tooMany++,
        });
        Assert.Equal("2", zone.Properties["nwuiMaxFiles"]);

        // Loose files over the limit are cut here.
        Fire(zone, new DomEvent("drop") { Files = new[] { File(1, "a", 1), File(2, "b", 1), File(3, "c", 1) } });
        Assert.Equal(new[] { 2 }, taken);
        Assert.Equal(1, tooMany);

        // A folder walk the bridge cut is reported after the files.
        Fire(zone, new DomEvent("drop") { Files = new[] { File(4, "d", 1), File(5, "e", 1) }, FilesCut = true });
        Assert.Equal(new[] { 2, 2 }, taken);
        Assert.Equal(2, tooMany);

        // A pick over the limit too.
        Pick(input, File(6, "f", 1), File(7, "g", 1), File(8, "h", 1));
        Assert.Equal(new[] { 2, 2, 2 }, taken);
        Assert.Equal(3, tooMany);
    }

    [Fact]
    public void A_single_file_DropZone_takes_the_first_file()
    {
        var taken = new List<string>();
        var tooMany = 0;
        var (zone, _, input) = MountZone(new DropZone
        {
            Multiple = false,
            OnFiles = files => taken.AddRange(files.Select(f => f.Name)),
            OnTooMany = () => tooMany++,
        });

        Assert.False(input.Attributes.ContainsKey("multiple"));
        Fire(zone, new DomEvent("drop") { Files = new[] { File(1, "a", 1), File(2, "b", 1) } });

        Assert.Equal(new[] { "a" }, taken);
        Assert.Equal(1, tooMany);
    }

    [Fact]
    public void A_disabled_DropZone_ignores_files_and_a_pasting_one_takes_pasted_files()
    {
        var disabled = new Signal<bool>(true);
        var taken = new List<string>();
        var (zone, button, _) = MountZone(new DropZone
        {
            AllowPaste = true,
            Disabled = new Prop<bool>(() => disabled.Value),
            OnFiles = files => taken.AddRange(files.Select(f => f.Name)),
        });

        Assert.True(button.Attributes.ContainsKey("disabled"));
        Assert.Equal("true", zone.Attributes["aria-disabled"]);
        Fire(zone, new DomEvent("dragenter") { Files = Array.Empty<BrowserFile>() });
        Assert.Equal("idle", zone.Attributes["data-state"]);
        Fire(zone, new DomEvent("drop") { Files = new[] { File(1, "a", 1) } });
        Fire(zone, new DomEvent("paste") { Files = new[] { File(2, "b", 1) } });
        Assert.Empty(taken);

        disabled.Value = false;

        Assert.False(button.Attributes.ContainsKey("disabled"));
        Fire(zone, new DomEvent("paste") { Files = new[] { File(3, "shot.png", 1) } });
        Assert.Equal(new[] { "shot.png" }, taken);
    }

    [Fact]
    public void A_DropZone_releases_the_files_it_does_not_pass_on_and_keeps_the_rest()
    {
        var disabled = new Signal<bool>(true);
        var taken = new List<BrowserFile>();
        var show = new Signal<bool>(true);
        App.Mount(new Lambda(() => Div(When(() => show.Value, () => new DropZone
        {
            AllowPaste = true,
            MaxFiles = 2,
            Disabled = new Prop<bool>(() => disabled.Value),
            OnFiles = taken.AddRange,
            Attributes = [Attr("data-testid", "zone")],
        }.Render()))), "#app");
        FakeDomHost.FakeNode Zone() => Dom.Query("div", n => n.Attributes.TryGetValue("data-testid", out var id) && id == "zone")!;

        // Disabled: a dropped or pasted file is let go at once.
        Fire(Zone(), new DomEvent("drop") { Files = new[] { File(51, "a", 1) } });
        Fire(Zone(), new DomEvent("paste") { Files = new[] { File(52, "shot.png", 1) } });
        Assert.Equal(new[] { 51, 52 }, Dom.ReleasedFiles);

        // Over the limit: the extra files go, the files passed on stay until the app or the zone's scope lets them go.
        disabled.Value = false;
        Fire(Zone(), new DomEvent("drop") { Files = new[] { File(53, "b", 1), File(54, "c", 1), File(55, "d", 1), File(56, "e", 1) } });
        Assert.Equal(new[] { 53, 54 }, taken.Select(f => f.Id));
        Assert.Equal(new[] { 51, 52, 55, 56 }, Dom.ReleasedFiles);

        // An empty drop or paste releases nothing and passes nothing on.
        Fire(Zone(), new DomEvent("drop") { Files = Array.Empty<BrowserFile>() });
        Fire(Zone(), new DomEvent("paste"));
        Assert.Equal(2, taken.Count);
        Assert.Equal(4, Dom.ReleasedFiles.Count);

        show.Value = false;
        Assert.Equal(new[] { 51, 52, 53, 54, 55, 56 }, Dom.ReleasedFiles.OrderBy(id => id));
    }

    [Fact]
    public void A_DropZone_in_a_template_takes_its_props_and_slots()
    {
        var view = new FileDrop();
        App.Mount(view, "#app");
        var zone = Dom.Query("div", n => n.Attributes.TryGetValue("class", out var c) && c == "drop")!;
        Assert.Equal("image/*", Dom.Query("input")!.Attributes["accept"]);
        Assert.Contains("Drop images here, or", Dom.Html);
        Assert.Contains("choose them</button>", Dom.Html);

        Fire(zone, new DomEvent("paste") { Files = new[] { File(1, "a.png", 1), File(2, "b.png", 1), File(3, "c.png", 1) } });

        Assert.Equal(new[] { "a.png", "b.png" }, view.Taken);
        Assert.Equal(1, view.Warnings);
    }
}
