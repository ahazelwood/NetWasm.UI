namespace NetWasm.UI;

/// <summary>
/// The counter behind <see cref="Html.UseId"/> and form field ids. Ids are handed out in build order, so a prerendered
/// page and the app that takes it over produce the same ids.
/// </summary>
internal static class Ids
{
#if NWUI_ISOLATED
    // Per server render (see RenderState): each render's ids start at 1, as the hydrating client's do.
    internal static int Next() => ++RenderState.Current.NextId;
#else
    private static int next;

    internal static int Next() => ++next;
#endif
}
