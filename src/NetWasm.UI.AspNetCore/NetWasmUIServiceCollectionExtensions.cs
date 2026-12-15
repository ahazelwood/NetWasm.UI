using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NetWasm.UI.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers NetWasm.UI's server rendering in an ASP.NET Core app.</summary>
public static class NetWasmUIServiceCollectionExtensions
{
    /// <summary>
    /// Registers the app's limit on concurrent server renders (<see cref="NetWasmUIOptions"/>, preview), which every
    /// <c>MapNetWasmUI</c> render endpoint shares, and lets <c>MapNetWasmUI&lt;TRoot&gt;</c> resolve the request's services.
    /// Invalid options fail when the app starts.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="configure">Sets the limits; null for the defaults.</param>
    /// <returns>The app's services.</returns>
    public static IServiceCollection AddNetWasmUI(this IServiceCollection services, Action<NetWasmUIOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<NetWasmUIOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<NetWasmUIOptions>, Validator>());
        services.TryAddSingleton(static sp => new RenderAdmission(
            sp.GetRequiredService<IOptions<NetWasmUIOptions>>().Value,
            sp.GetService<IMeterFactory>()));
        return services;
    }

    private sealed class Validator : IValidateOptions<NetWasmUIOptions>
    {
        public ValidateOptionsResult Validate(string? name, NetWasmUIOptions options) =>
            options.Validate() is { } error ? ValidateOptionsResult.Fail(error) : ValidateOptionsResult.Success;
    }
}
