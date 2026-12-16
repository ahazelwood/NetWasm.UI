namespace NetWasm.UI.Server;

/// <summary>Where a render goes into a page; see <see cref="ServerRenderer.FindMount"/>.</summary>
internal readonly struct PageMount(int attributeAt, int contentStart, int contentEnd, int bodyEnd)
{
    /// <summary>Before the mount element's <c>&gt;</c> (or <c>/&gt;</c>).</summary>
    public int AttributeAt { get; } = attributeAt;

    /// <summary>After the mount element's start tag.</summary>
    public int ContentStart { get; } = contentStart;

    /// <summary>The mount element's end tag.</summary>
    public int ContentEnd { get; } = contentEnd;

    /// <summary>The last <c>&lt;/body</c> after <see cref="ContentEnd"/>, or -1.</summary>
    public int BodyEnd { get; } = bodyEnd;
}
