using NetWasm.UI.Reactive;

namespace NetWasmBench;

/// <summary>A plain row item: an in-place edit is seen only through the list (a new list, or SignalList.Changed).</summary>
public sealed class ModelItem
{
    public ModelItem(int id, string title)
    {
        Id = id;
        Title = title;
    }

    public int Id { get; }

    public string Title { get; set; }
}

/// <summary>A [Reactive] row item: setting Title re-runs that row's binding and nothing else.</summary>
[Reactive]
public sealed partial class LiveItem
{
    public LiveItem(int id, string title)
    {
        Id = id;
        Title = title;
    }

    public int Id { get; }

    public partial string Title { get; set; }
}
