namespace NetWasm.UI.Dom;

/// <summary>
/// Implemented by a DOM host that holds browser files for <see cref="BrowserFile"/>: the browser host, through its
/// <c>nwui.files</c> module. Calls, rather than ops in the batch, so that only an app that reads files reaches the
/// browser host's implementation, and the build bundles that module into that app only. A host without it reports no
/// files.
/// </summary>
internal interface IFileHost
{
    /// <summary>Keeps a file an event reported past the event: one more reference.</summary>
    void KeepFile(int fileId);

    /// <summary>Drops one reference to a file; the host forgets the file when none is left.</summary>
    void ReleaseFile(int fileId);
}
