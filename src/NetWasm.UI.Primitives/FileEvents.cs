using System;
using System.Collections.Generic;
using System.Globalization;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI.Primitives;

/// <summary>
/// Files dropped on or pasted into an element, for a drop zone built by hand; <see cref="DropZone"/> is the ready-made
/// one. Bring them in with <c>using static NetWasm.UI.Primitives.FileEvents;</c>. The browser side (reading
/// <c>DataTransfer</c>, walking dropped folders) is in NwUi.Browser's bridge; these only listen for the events.
/// </summary>
public static class FileEvents
{
    /// <summary>
    /// Makes the element a drop zone for files: <paramref name="onFiles"/> gets the files dropped on it. Only drags of
    /// files are taken (their default, opening the file in the tab, is prevented); text and links are dragged as
    /// usual. <paramref name="over"/>, when given, is true while files are dragged over the element, for styling it.
    /// A dropped folder is read for the files it holds (see <see cref="BrowserFile.RelativePath"/>), so
    /// <paramref name="onFiles"/> runs once they are all found. At most <paramref name="maxFiles"/> files are read
    /// from dropped folders (10,000 unless given), so a dropped home folder can't freeze the tab; when a drop holds
    /// more, <paramref name="onFiles"/> gets the first ones and <paramref name="tooMany"/>, when given, runs after it,
    /// to tell the user. Files dropped on their own, without a folder, are all delivered. In C#, add it with
    /// <c>Spread(OnDropFiles(…))</c>; in a template, with <c>@attributes="OnDropFiles(…)"</c>.
    /// </summary>
    public static Content[] OnDropFiles(
        Action<IReadOnlyList<BrowserFile>> onFiles, Signal<bool>? over = null, Action? tooMany = null, int maxFiles = DefaultMaxDroppedFiles)
    {
        if (onFiles is null)
        {
            throw new ArgumentNullException(nameof(onFiles));
        }

        if (maxFiles < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFiles), maxFiles, "A drop zone takes at least one file.");
        }

        // dragenter and dragleave also fire when the pointer moves between the element's children: count them, so
        // the element is "over" from the first enter to the last leave.
        var depth = 0;
        var content = new List<Content>
        {
            new Listener("dragenter", e =>
            {
                if (e.CarriesFiles && depth++ == 0 && over is not null)
                {
                    over.Value = true;
                }
            }, ListenerFlags.PreventDefaultFiles),
            // A drop only happens where dragover was prevented; the handler itself has nothing to do.
            new Listener("dragover", static _ => { }, ListenerFlags.PreventDefaultFiles),
            new Listener("dragleave", e =>
            {
                if (depth > 0 && --depth == 0 && over is not null)
                {
                    over.Value = false;
                }
            }),
            new Listener("drop", e =>
            {
                depth = 0;
                if (over is not null)
                {
                    over.Value = false;
                }

                if (e.Files.Count > 0)
                {
                    onFiles(e.Files);
                }

                if (e.FilesCut)
                {
                    tooMany?.Invoke();
                }
            }, ListenerFlags.PreventDefaultFiles),
        };

        // The bridge walks dropped folders and reads its limit from this property of the element; the default limit
        // needs no property.
        if (maxFiles != DefaultMaxDroppedFiles)
        {
            var text = maxFiles.ToString(CultureInfo.InvariantCulture);
            content.Add(Attr.Property("nwuiMaxFiles", () => text));
        }

        return content.ToArray();
    }

    // The limit the bridge (dom.mjs in NwUi.Browser) applies when the drop zone sets none (MAX_DROPPED_FILES there).
    internal const int DefaultMaxDroppedFiles = 10_000;

    /// <summary>
    /// Calls <paramref name="onFiles"/> with the files pasted into the element or its descendants, such as a
    /// screenshot. A paste with files isn't also pasted as usual; a paste of text is. Added like
    /// <see cref="OnDropFiles"/>: <c>Spread(…)</c> in C#, <c>@attributes</c> in a template.
    /// </summary>
    public static Content[] OnPasteFiles(Action<IReadOnlyList<BrowserFile>> onFiles)
    {
        if (onFiles is null)
        {
            throw new ArgumentNullException(nameof(onFiles));
        }

        return new Content[]
        {
            new Listener("paste", e =>
            {
                if (e.Files.Count > 0)
                {
                    onFiles(e.Files);
                }
            }, ListenerFlags.PreventDefaultFiles),
        };
    }
}
