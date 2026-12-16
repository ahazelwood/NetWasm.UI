using System.Threading;
using NetWasm.UI.Reactive;

namespace CartApp.Shared;

/// <summary>
/// The cart. The browser app has one for all its roots (<c>builder.Services.AddSingleton</c>); the server has one per
/// request (<c>AddScoped</c>), so no user sees another's cart. <see cref="Id"/> tells instances apart.
/// </summary>
public sealed class CartStore
{
    private static int created;

    public int Id { get; } = Interlocked.Increment(ref created);

    public Signal<int> Count { get; } = new(0);

    public void Add(Product product) => Count.Value++;
}
