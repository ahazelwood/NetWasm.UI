using NetWasm.UI.Reactive;

namespace NetWasm.UI.Tests.Templates;

/// <summary>What <c>NewerCSharp.nwui</c> shows and changes.</summary>
[Reactive]
public partial class NewerItem
{
    public partial string Name { get; set; }

    public partial int Size { get; set; }
}
