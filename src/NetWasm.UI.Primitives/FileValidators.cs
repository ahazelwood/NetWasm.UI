using System;
using System.Collections.Generic;
using NetWasm.UI.Forms;

namespace NetWasm.UI.Primitives;

/// <summary>
/// Validators for files from a file input, <see cref="DropZone"/> or <see cref="FileEvents"/>, used like those in
/// <see cref="Validators"/>: <c>form.Field&lt;BrowserFile?&gt;(null, FileValidators.MaxFileSize(2_000_000))</c>. For
/// several files, wrap a single-file one in <see cref="Validators.Each{T}"/>.
/// </summary>
public static class FileValidators
{
    /// <summary>
    /// Fails when a file is larger than <paramref name="bytes"/>. No file passes; combine with
    /// <c>Must(f =&gt; f is not null, "…")</c> to require one. The browser reports the size without reading the file.
    /// </summary>
    public static Validator<BrowserFile?> MaxFileSize(long bytes, string? message = null) =>
        file => file is not null && file.Size > bytes
            ? message ?? "Choose a file of at most " + SizeText(bytes) + "."
            : null;

    /// <summary>
    /// Fails when a file's type isn't one of <paramref name="accept"/>, written as for the <c>accept</c> attribute:
    /// a comma-separated list of extensions (<c>.pdf</c>), MIME types (<c>image/png</c>) and wildcards
    /// (<c>image/*</c>). Compared without regard to case. The <c>accept</c> attribute only steers the file picker, and
    /// files can still be dropped or pasted, so this is the check that holds. No file passes.
    /// </summary>
    public static Validator<BrowserFile?> Accept(string accept, string? message = null)
    {
        if (accept is null)
        {
            throw new ArgumentNullException(nameof(accept));
        }

        var patterns = accept.Split(',');
        for (var i = 0; i < patterns.Length; i++)
        {
            patterns[i] = patterns[i].Trim().ToLowerInvariant();
        }

        return file => file is null || Accepts(patterns, file) ? null : message ?? "Choose a file of type " + accept + ".";
    }

    /// <summary>Fails when more than <paramref name="count"/> files are chosen.</summary>
    public static Validator<IReadOnlyList<BrowserFile>> MaxFiles(int count, string? message = null) =>
        files => files is not null && files.Count > count
            ? message ?? "Choose at most " + count.ToString() + (count == 1 ? " file." : " files.")
            : null;

    // One pattern of an accept list: ".ext" matches the end of the name, "type/*" the start of the MIME type, anything
    // else the whole MIME type. Empty patterns (from "a,,b") match nothing.
    private static bool Accepts(string[] patterns, BrowserFile file)
    {
        var name = file.Name.ToLowerInvariant();
        // A file of unknown type matches extensions only.
        var type = file.ContentType?.ToLowerInvariant() ?? string.Empty;
        foreach (var pattern in patterns)
        {
            if (pattern.Length == 0)
            {
                continue;
            }

            if (pattern[0] == '.')
            {
                if (name.EndsWith(pattern, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (pattern.EndsWith("/*", StringComparison.Ordinal))
            {
                if (type.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (type == pattern)
            {
                return true;
            }
        }

        return false;
    }

    // "512 bytes", "200 KB", "1.5 MB": the unit the size reads best in, with at most one decimal (1 KB = 1,024 bytes).
    private static string SizeText(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes.ToString() + (bytes == 1 ? " byte" : " bytes");
        }

        var units = new[] { "KB", "MB", "GB", "TB" };
        var size = bytes / 1024d;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        var tenths = (long)Math.Round(size * 10);
        var text = tenths % 10 == 0 ? (tenths / 10).ToString() : (tenths / 10).ToString() + "." + (tenths % 10).ToString();
        return text + " " + units[unit];
    }
}
