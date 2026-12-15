namespace NetWasm.UI.Data;

/// <summary>Registers NwUi.Data in a NetWasm.UI app.</summary>
public static class QueryAppBuilderExtensions
{
    /// <summary>
    /// Registers the app's <see cref="QueryClient"/>, created on first use and disposed when the app stops. Call it
    /// once, in any order with the other registrations. Server renders don't need it: each gets its own client.
    /// </summary>
    public static NetWasmAppBuilder AddQueries(this NetWasmAppBuilder builder)
    {
        builder.Services.AddSingleton(static () => new QueryClient());
        return builder;
    }
}
