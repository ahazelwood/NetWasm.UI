using System;
using NetWasm.UI.Data;

namespace NetWasm.UI.ServerFunctions.Realtime;

/// <summary>Registers server-pushed query invalidation in a NetWasm.UI app: <c>builder.AddServerInvalidation()</c>.</summary>
public static class ServerInvalidationAppBuilderExtensions
{
    /// <summary>
    /// Makes the app refetch the queries the server says changed (<see cref="ServerInvalidation"/>): when another
    /// user's command invalidates queries this app reads, they load again and the views update. Needs the app's
    /// realtime connection (<c>builder.Services.AddRealtime()</c>) and queries (<c>builder.AddQueries()</c>); the
    /// server needs <c>services.AddServerInvalidation()</c>. The connection opens when the app starts.
    /// <code>
    /// builder.AddQueries();
    /// builder.Services.AddRealtime();
    /// builder.AddServerInvalidation();
    /// </code>
    /// </summary>
    /// <exception cref="InvalidOperationException">When the app starts: <c>AddRealtime()</c> was not called.</exception>
    public static NetWasmAppBuilder AddServerInvalidation(this NetWasmAppBuilder builder)
    {
        if (builder is null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        builder.Services.AddSingleton(static () => new ServerInvalidation(Html.Inject<QueryClient>()));
        builder.OnStart(static () => Html.Inject<ServerInvalidation>().Start());
        return builder;
    }
}
