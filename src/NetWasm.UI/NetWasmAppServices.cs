using System;

namespace NetWasm.UI;

/// <summary>
/// The application services of a <see cref="NetWasmAppBuilder"/>: one instance per running app, shared by every root
/// and page, and resolved with <see cref="Html.Inject{T}"/> or <c>@inject</c>.
/// <code>
/// builder.Services
///     .AddSingleton&lt;CartStore&gt;()                  // created on first Inject; constructor parameters injected
///     .AddSingleton&lt;IClock&gt;(() =&gt; new SystemClock()) // created on first Inject by your factory
///     .Add&lt;IApi&gt;(api);                               // an existing instance, owned by the caller
/// </code>
/// </summary>
/// <remarks>
/// <para>Singletons are created lazily in the app scope and disposed, if they are <see cref="IDisposable"/>, exactly once
/// when <see cref="NetWasmApplication.Stop"/> runs. Instances passed to <see cref="Add{T}"/> and providers passed to
/// <see cref="AddServiceProvider"/> belong to the caller and are never disposed. A singleton's constructor injects from
/// the app scope, so a service a component subtree overrides with <see cref="Html.Provide(Services)"/> never leaks into
/// it.</para>
/// <para>Registrations are frozen by <see cref="NetWasmAppBuilder.Build"/>; adding one afterwards throws.</para>
/// </remarks>
public sealed class NetWasmAppServices
{
    private readonly Services services = new();
    private bool frozen;

    internal NetWasmAppServices(string baseUri)
    {
        BaseUri = baseUri;
    }

    /// <summary>
    /// The absolute URL the app is served under, with a trailing slash: <see cref="NetWasmAppBuilder.BaseUri"/>. Extensions
    /// that register services (server clients, for example) resolve their URLs against it.
    /// </summary>
    public string BaseUri { get; }

    /// <summary>
    /// Registers <typeparamref name="TImplementation"/> as the <typeparamref name="TService"/> singleton, created on first
    /// <see cref="Html.Inject{T}"/> with its constructor parameters injected from the app services. The NetWasm.UI source
    /// generator rewrites each call into <c>AddSingleton&lt;TService&gt;(() =&gt; new TImplementation(Inject&lt;…&gt;(), …))</c>
    /// at compile time; there is no reflection.
    /// </summary>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public NetWasmAppServices AddSingleton<TService, TImplementation>()
        where TImplementation : TService => throw NotGenerated();

    /// <summary>Registers <typeparamref name="T"/> as its own singleton, with injected constructor parameters. See <see cref="AddSingleton{TService, TImplementation}"/>.</summary>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public NetWasmAppServices AddSingleton<T>() => throw NotGenerated();

    /// <summary>
    /// Registers a <typeparamref name="T"/> singleton that <paramref name="factory"/> creates on first
    /// <see cref="Html.Inject{T}"/>. The factory runs in the app scope, so it can inject other app services. The app owns
    /// the instance and disposes it on <see cref="NetWasmApplication.Stop"/> if it is <see cref="IDisposable"/>.
    /// </summary>
    public NetWasmAppServices AddSingleton<T>(Func<T> factory)
    {
        EnsureNotFrozen();
        services.AddLazy(factory);
        return this;
    }

    /// <summary>Registers <paramref name="instance"/> as the <typeparamref name="T"/> service. The caller owns it: it is never disposed.</summary>
    public NetWasmAppServices Add<T>(T instance)
    {
        EnsureNotFrozen();
        services.Add(instance);
        return this;
    }

    /// <summary>
    /// Resolves services that are not registered by type from <paramref name="provider"/>, for example a
    /// <c>Microsoft.Extensions.DependencyInjection</c> container. The provider belongs to the caller and is never disposed.
    /// See <see cref="Services.AddServiceProvider(IServiceProvider)"/>.
    /// </summary>
    public NetWasmAppServices AddServiceProvider(IServiceProvider provider)
    {
        EnsureNotFrozen();
        services.AddServiceProvider(provider);
        return this;
    }

    internal Services Freeze()
    {
        frozen = true;
        return services;
    }

    private void EnsureNotFrozen()
    {
        if (frozen)
        {
            throw new InvalidOperationException("The app has been built: register services before NetWasmAppBuilder.Build().");
        }
    }

    private static InvalidOperationException NotGenerated() => new(
        "AddSingleton<TService, TImplementation>() is rewritten at compile time by the NetWasm.UI source generator, which did not run for this call. " +
        "Reference the NwUi package (or the generator as an analyzer) and include NetWasm.UI.Generated in InterceptorsNamespaces, or register a factory with AddSingleton(() => new ...).");
}
