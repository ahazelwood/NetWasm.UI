using System;

namespace NetWasm.UI;

/// <summary>
/// A value shared by the components of one app, such as the overlay stack of a component library: one per app in the
/// browser, and one per render on a server, so concurrent server renders never share it. Keep it in a static field.
/// </summary>
/// <remarks>
/// For UI environment state a library keeps behind the scenes. App and per-user state belongs in a store the app's
/// services provide (see docs/ssr.md, "State ownership"). Outside a server render (in the browser, in tests, in a
/// console) the value is created once, on first use.
/// </remarks>
/// <typeparam name="T">The value's type.</typeparam>
public sealed class RenderLocal<T>
    where T : class
{
    private readonly Func<T> create;
#if !NWUI_ISOLATED
    private T? value;

    // The server render the value was made for (0: outside one). A Wasm server renders serially in one instance, so a
    // value is renewed per render instead of carrying one request's state into the next.
    private int render;
#endif

    /// <summary>Creates a render-local value that <paramref name="create"/> makes on first use.</summary>
    public RenderLocal(Func<T> create) => this.create = create ?? throw new ArgumentNullException(nameof(create));

    /// <summary>The value of the current app or server render, created on first use.</summary>
    public T Value =>
#if NWUI_ISOLATED
        RenderState.Current.Local(this, create);
#else
        value is { } current && render == ServerRendering.Render ? current : Create();
#endif

#if !NWUI_ISOLATED
    private T Create()
    {
        var created = create() ?? throw new InvalidOperationException("A RenderLocal factory returned null.");
        render = ServerRendering.Render;
        return value = created;
    }
#endif
}
