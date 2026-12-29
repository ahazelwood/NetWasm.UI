namespace NetWasm.UI.Tests.Templates;

/// <summary>An object a component holds, for a <c>[Watch(nameof(Part.Open))]</c>.</summary>
public partial class WatchPart
{
    [NetWasm.UI.Reactive.Reactive] public partial bool Open { get; set; }
}
