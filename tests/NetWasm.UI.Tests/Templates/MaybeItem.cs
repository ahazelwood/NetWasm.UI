using NetWasm.UI.Reactive;

namespace NetWasm.UI.Tests.Templates;

/// <summary>What <c>MaybeBinds.nwui</c> edits while one is selected.</summary>
[Reactive]
public partial class MaybeItem
{
    public partial string Name { get; set; }

    public partial bool Done { get; set; }
}
