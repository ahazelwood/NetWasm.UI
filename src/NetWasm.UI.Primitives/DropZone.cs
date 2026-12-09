using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;
using static NetWasm.UI.Primitives.FileEvents;

namespace NetWasm.UI.Primitives;

/// <summary>
/// An area that takes files dropped on it, with a button that opens the browser's file picker for those who
/// don't drag (or can't: keyboard and screen reader users, most phones). Headless: it renders the structure and
/// <c>data-state</c> (<c>over</c> while files are dragged over it, else <c>idle</c>), and leaves the looks to the
/// app or a design system.
/// </summary>
/// <remarks>
/// Dropped, picked and (with <see cref="AllowPaste"/>) pasted files all reach <see cref="OnFiles"/>, so the app handles
/// them in one place. <see cref="Accept"/> filters the picker but not drops or pastes, which the browser doesn't
/// filter: check the files, for example with <c>FileValidators.Accept</c>. A dropped folder is read for the files it
/// holds (see <see cref="BrowserFile.RelativePath"/>).
/// </remarks>
public sealed class DropZone : Component
{
    /// <summary>Called with the files dropped, picked or pasted, at most <see cref="MaxFiles"/> of them.</summary>
    public Action<IReadOnlyList<BrowserFile>>? OnFiles { get; set; }

    /// <summary>
    /// The file types the picker offers, as in the <c>accept</c> attribute of a file input
    /// (<c>"image/*,.pdf"</c>). Drops and pastes aren't filtered by it.
    /// </summary>
    public string? Accept { get; set; }

    /// <summary>Whether more than one file is taken at a time; true unless set. When false, <see cref="MaxFiles"/> is 1.</summary>
    public bool Multiple { get; set; } = true;

    /// <summary>
    /// The most files taken at a time, 10,000 unless set. When more are dropped (also counting the files inside
    /// dropped folders), picked or pasted, <see cref="OnFiles"/> gets the first ones and <see cref="OnTooMany"/> runs.
    /// </summary>
    public int MaxFiles { get; set; } = DefaultMaxFiles;

    /// <summary>Called after <see cref="OnFiles"/> when more than <see cref="MaxFiles"/> files came, to tell the user.</summary>
    public Action? OnTooMany { get; set; }

    /// <summary>Whether files pasted while focus is in the zone (on the button, for example) are taken too.</summary>
    public bool AllowPaste { get; set; }

    /// <summary>Disables the zone: drops, pastes and the button do nothing.</summary>
    public Prop<bool> Disabled { get; set; } = false;

    /// <summary>The content of the browse button; "Browse files" unless set.</summary>
    public Slot? Browse { get; set; }

    /// <summary>The content of the zone, before the button, such as "Drop files here".</summary>
    public Slot? ChildContent { get; set; }

    // The default of FileEvents.OnDropFiles, which the zone passes on.
    private const int DefaultMaxFiles = 10_000;

    protected override Node Build()
    {
        if (MaxFiles < 1)
        {
            throw new InvalidOperationException("A drop zone takes at least one file (MaxFiles).");
        }

        var max = Multiple ? MaxFiles : 1;
        var over = new Signal<bool>(false);
        var id = UseId("dropzone");
        string State() => over.Value && !Disabled.Value ? "over" : "idle";

        // Every way in ends here: a disabled zone ignores the files, and a batch over the limit is cut to it. Returns
        // whether OnTooMany ran. Files the zone doesn't pass on are released at once, not when the zone goes away.
        bool Take(IReadOnlyList<BrowserFile> files)
        {
            if (Disabled.Value || files.Count == 0)
            {
                for (var i = 0; i < files.Count; i++)
                {
                    files[i].Release();
                }

                return false;
            }

            var cut = false;

            if (files.Count > max)
            {
                var first = new BrowserFile[max];
                for (var i = 0; i < files.Count; i++)
                {
                    if (i < max)
                    {
                        first[i] = files[i];
                    }
                    else
                    {
                        files[i].Release();
                    }
                }

                files = first;
                cut = true;
            }

            OnFiles?.Invoke(files);
            if (cut)
            {
                OnTooMany?.Invoke();
            }

            return cut;
        }

        // A file input fires change only when its files change, so it is cleared after each pick: picking the same
        // file again is taken again. Bumping the counter reruns the value effect, which sets value to "".
        var picks = new Signal<int>(0);
        Element input = null!;
        input = Input(
            Type("file"),
            Id(id + "-input"),
            Attr("hidden", ""),
            // The picker is opened by the button; the input stays out of the tab order and the accessibility tree.
            Attr("tabindex", "-1"),
            Attr("aria-hidden", "true"),
            Accept is null ? Spread() : Attr("accept", Accept),
            Multiple ? Attr("multiple", "") : Spread(),
            Attr("disabled", () => Disabled.Value ? "" : null),
            UI.Attr.Property("value", () =>
            {
                _ = picks.Value;
                return string.Empty;
            }),
            OnChange(e =>
            {
                var files = e.Files;
                picks.Value++;
                Take(files);
            }));

        var toldDrop = false;
        var zone = new List<Content>
        {
            Attr("data-state", State),
            Attr("data-disabled", () => Disabled.Value ? "" : null),
            Attr("aria-disabled", () => Disabled.Value ? "true" : null),
            // OnDropFiles reports a cut folder walk after the files; Take may have reported a cut already (loose
            // files over the limit), and the user is told once.
            Spread(OnDropFiles(files => toldDrop = Take(files), over, () =>
            {
                if (!toldDrop && !Disabled.Value)
                {
                    OnTooMany?.Invoke();
                }
            }, max)),
        };
        if (AllowPaste)
        {
            zone.Add(Spread(OnPasteFiles(files => Take(files))));
        }

        // The caller's attributes land on the root, so class, id, data-* and @on… handlers go there.
        zone.Add(Splat(Attributes));
        zone.Add(ChildContent is null ? Spread() : ChildContent);
        zone.Add(Button(
            Type("button"),
            Id(id + "-browse"),
            Attr("aria-controls", id + "-input"),
            Attr("disabled", () => Disabled.Value ? "" : null),
            Attr("data-disabled", () => Disabled.Value ? "" : null),
            OnClick(() => input.Call("click")),
            Browse is null ? Text("Browse files") : (Content)Browse));
        zone.Add(input);
        return Div(zone.ToArray());
    }
}
