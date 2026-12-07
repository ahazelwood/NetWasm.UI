using System;
using System.Collections.Generic;

namespace NetWasm.UI.Forms;

/// <summary>Delegate that checks a value and returns an error message, or <see langword="null"/> when the value is valid.</summary>
public delegate string? Validator<in T>(T value);

/// <summary>
/// Built-in validators. They use plain ASCII checks (no <c>Regex</c>, no culture data) to keep the Wasm small;
/// use <see cref="Must{T}"/> for anything else.
/// </summary>
public static class Validators
{
    /// <summary>Fails when the text is empty or only whitespace.</summary>
    public static Validator<string> Required(string message = "This field is required.") =>
        value => IsBlank(value) ? message : null;

    /// <summary>Fails unless the value is <see langword="true"/> (e.g. an "I accept" checkbox).</summary>
    public static Validator<bool> MustBeChecked(string message = "This box must be checked.") =>
        value => value ? null : message;

    /// <summary>Fails when non-empty text is shorter than <paramref name="length"/>. Combine with <see cref="Required"/> to reject empty text.</summary>
    public static Validator<string> MinLength(int length, string? message = null) =>
        value => value is { Length: > 0 } && value.Length < length
            ? message ?? "Use at least " + length.ToString() + " characters."
            : null;

    /// <summary>Fails when the text is longer than <paramref name="length"/>.</summary>
    public static Validator<string> MaxLength(int length, string? message = null) =>
        value => value is not null && value.Length > length
            ? message ?? "Use at most " + length.ToString() + " characters."
            : null;

    /// <summary>
    /// Fails when non-empty text does not look like an e-mail address: one <c>@</c>, something before it,
    /// a dot inside the domain and no whitespace. Deliberately loose; the server has the final say.
    /// </summary>
    public static Validator<string> Email(string message = "Enter a valid e-mail address.") =>
        value => string.IsNullOrEmpty(value) || LooksLikeEmail(value) ? null : message;

    /// <summary>Fails when non-empty text contains anything but the ASCII digits 0-9.</summary>
    public static Validator<string> Digits(string message = "Use digits only.") =>
        value =>
        {
            if (value is null)
            {
                return null;
            }

            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9')
                {
                    return message;
                }
            }

            return null;
        };

    /// <summary>
    /// Fails when <paramref name="predicate"/> returns <see langword="false"/>. Signals read inside the predicate are
    /// tracked, so <c>Must(v =&gt; v == password.Value, "…")</c> re-validates when the other field changes.
    /// </summary>
    public static Validator<T> Must<T>(Func<T, bool> predicate, string message) =>
        value => predicate(value) ? null : message;

    /// <summary>
    /// Runs <paramref name="validator"/> on each item of a list and fails with the first error, e.g.
    /// <c>Each(MaxFileSize(1_000_000))</c> for the files of an <c>&lt;input type="file" multiple&gt;</c>.
    /// </summary>
    public static Validator<IReadOnlyList<T>> Each<T>(Validator<T> validator)
    {
        if (validator is null)
        {
            throw new ArgumentNullException(nameof(validator));
        }

        return list =>
        {
            if (list is null)
            {
                return null;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (validator(list[i]) is { } error)
                {
                    return error;
                }
            }

            return null;
        };
    }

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

    internal static bool IsBlank(string? value)
    {
        if (value is null)
        {
            return true;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != ' ' && c != '\t' && c != '\n' && c != '\r' && c != '\u00A0')
            {
                return false;
            }
        }

        return true;
    }

    private static bool LooksLikeEmail(string value)
    {
        var at = -1;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
            {
                return false;
            }

            if (c == '@')
            {
                if (at >= 0)
                {
                    return false;
                }

                at = i;
            }
        }

        if (at < 1 || at == value.Length - 1)
        {
            return false;
        }

        // Needs a dot in the domain that is neither its first nor its last character.
        for (var i = at + 2; i < value.Length - 1; i++)
        {
            if (value[i] == '.')
            {
                return true;
            }
        }

        return false;
    }
}
