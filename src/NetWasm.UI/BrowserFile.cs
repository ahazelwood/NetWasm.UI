using System;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// A file the user picked with an <c>&lt;input type="file"&gt;</c>, dropped on an element or pasted: its name, size,
/// type and date. The browser keeps the file itself (a JavaScript <c>File</c>); this object names it, so the file's
/// contents are not copied into .NET unless the app reads them.
/// </summary>
/// <remarks>
/// <para>
/// The browser holds on to a file while a <see cref="Scope"/> that received it is alive: the component, row or
/// <see cref="Scope"/> whose handler or binding got the event. Once that scope is disposed the browser lets the
/// file go, so keep a <see cref="BrowserFile"/> only as long as the component that received it.
/// </para>
/// <para>
/// A file made with the public constructor (in a test, say) is not one the browser holds; it carries only the
/// details it was given.
/// </para>
/// </remarks>
public sealed class BrowserFile
{
    /// <summary>Makes a file with the given details, e.g. for a test. The browser holds no file for it.</summary>
    /// <param name="name">The file name, without a path.</param>
    /// <param name="size">The size in bytes.</param>
    /// <param name="contentType">The MIME type, e.g. <c>image/png</c>, or null when it isn't known (blank counts as unknown).</param>
    /// <param name="lastModified">When the file was last changed, or null when that isn't known.</param>
    /// <param name="relativePath">The file's path inside a picked or dropped folder; the name when null or empty.</param>
    public BrowserFile(
        string name, long size, string? contentType = null, DateTimeOffset? lastModified = null, string? relativePath = null)
    {
        Name = name ?? string.Empty;
        RelativePath = string.IsNullOrEmpty(relativePath) ? Name : relativePath!;
        Size = size;
        // The browser reports an unknown type as "": keep one way of saying "unknown".
        ContentType = string.IsNullOrWhiteSpace(contentType) ? null : contentType;
        LastModified = lastModified;
    }

    /// <summary>The file name, without a path (browsers never give the path on the user's machine).</summary>
    public string Name { get; }

    /// <summary>
    /// The file's path inside the folder it came in, with <c>/</c> between folders: <c>photos/2026/a.jpg</c> for a
    /// file of a dropped <c>photos</c> folder, or of a folder picked with <c>&lt;input type="file" webkitdirectory&gt;</c>.
    /// The same as <see cref="Name"/> for a file picked, dropped or pasted on its own. Like the name, it comes from
    /// the user's machine: check it before using it as a path on a server.
    /// </summary>
    public string RelativePath { get; }

    /// <summary>The size in bytes.</summary>
    public long Size { get; }

    /// <summary>
    /// The MIME type, e.g. <c>image/png</c>, or null when the browser can't tell (it reports a blank type for
    /// extensions it doesn't know). The type comes from the file's name, not its contents, so it is a hint only.
    /// </summary>
    public string? ContentType { get; }

    /// <summary>
    /// When the file was last changed, as the browser reports it (UTC), or null when the browser gave no date. A
    /// browser that has no date for a file (some pasted or generated files) may report the time it got the file.
    /// </summary>
    public DateTimeOffset? LastModified { get; }

    /// <summary>
    /// The browser's id for the file (its entry in the host's file table), or 0 for a file the browser doesn't hold.
    /// Reading the file's contents, a later addition, goes through this id.
    /// </summary>
    internal int Id { get; init; }

    // Adopted: a scope releases the file when it is disposed. Released: the host was told to let the file go.
    private bool adopted;
    private bool released;

    /// <summary>
    /// Lets the browser drop the file now, instead of when the scope that received it is disposed: for a page that
    /// lives long and takes many files, such as pasted screenshots. Afterwards the details above still read, but the
    /// file's contents can no longer be read from the browser. Calling it again, or on a file made in code, does
    /// nothing.
    /// </summary>
    public void Release()
    {
        if (Id == 0 || released)
        {
            return;
        }

        released = true;

        // In a batch, so the op reaches the host now when called from app code, or with the batch it is part of.
        var id = Id;
        Scheduler.Batch(() => Renderer.ReleaseFile(id));
    }

    /// <summary>
    /// Ties the browser files of an event to <paramref name="owner"/>: when that scope is disposed, the host is told
    /// to let them go. Called when an event is dispatched, with the scope of the listener or row that handles it.
    /// A file no scope receives (an app-wide listener) stays until <see cref="Release"/> or the end of the page.
    /// </summary>
    internal static void Adopt(DomEvent e, Scope? owner)
    {
        var files = e.Files;
        if (files.Count == 0 || owner is null || owner.IsDisposed)
        {
            return;
        }

        foreach (var file in files)
        {
            if (file.Id != 0 && !file.adopted)
            {
                file.adopted = true;
                owner.Register(new Releaser(file));
            }
        }
    }

    /// <summary>
    /// Releases the files of an event that reached no handler (its listener or row was removed while the event was on
    /// its way, as a dropped folder is read): the host counted a reference for each, and nothing else will release it.
    /// </summary>
    internal static void ReleaseUnclaimed(byte[] payload, int start)
    {
        if (payload.Length <= start)
        {
            return;
        }

        var files = DomEvent.Decode(string.Empty, payload, start).Files;
        if (files.Count == 0)
        {
            return;
        }

        Scheduler.Batch(() =>
        {
            foreach (var file in files)
            {
                file.Release();
            }
        });
    }

    // Each decoded file holds one reference in the host's table (dom.mjs counts them), so each is released once, by
    // its scope or by Release, whichever comes first.
    private sealed class Releaser(BrowserFile file) : IDisposable
    {
        public void Dispose() => file.Release();
    }
}
