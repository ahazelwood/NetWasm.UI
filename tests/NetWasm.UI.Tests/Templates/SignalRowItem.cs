namespace NetWasm.UI.Tests.Templates;

/// <summary>A plain (non-reactive) row item for <c>SignalRows.nwui</c>: in-place edits are only seen through Changed.</summary>
public sealed class SignalRowItem
{
    public SignalRowItem(int id, string title)
    {
        Id = id;
        Title = title;
    }

    public int Id { get; }

    public string Title { get; set; }
}
