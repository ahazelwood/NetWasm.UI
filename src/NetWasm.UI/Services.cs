using System;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Services to make available to a component tree, keyed by type and resolved with
/// <see cref="Html.Inject{T}"/>. Pass them to <c>BrowserApp.Start</c>/<see cref="App.Mount(Component, string, Services)"/>
/// for app-wide services, or to <see cref="Html.Provide(Services)"/> for one component and its descendants.
/// <code>
/// var services = new Services()
///     .Add&lt;IClock&gt;(new SystemClock())          // an existing instance
///     .AddLazy&lt;IApi, HttpApi&gt;()                  // created on first Inject; constructor parameters injected
///     .AddLazy&lt;ICache&gt;(() => new MemoryCache(100)); // created on first Inject by your factory
/// </code>
/// </summary>
/// <remarks>
/// <para>A service is registered under exactly <c>T</c>: <c>Add(new HttpApi())</c> registers <c>HttpApi</c>, not
/// <c>IApi</c>, so give the type argument when consumers inject an interface.</para>
/// <para>There is no reflection: the key is the type's <see cref="Type"/> object, and lookups walk the scope tree like
/// <see cref="Context{T}"/>. The nearest provider wins, so a subtree can override an app-wide service.</para>
/// <para>Lifetimes follow the scope that provides the set. <see cref="AddLazy{T}(Func{T})"/> creates one instance per
/// providing scope (app-wide when passed to <c>Start</c>, per subtree when provided in a component) and disposes
/// it with that scope if it is <see cref="IDisposable"/>. Instances passed to <see cref="Add{T}"/> belong to the
/// caller and are never disposed. For a new instance on every resolve, register a factory: <c>Add&lt;Func&lt;Foo&gt;&gt;(() => new Foo())</c>.</para>
/// </remarks>
public sealed class Services
{
    // A linked list in registration order: avoids a List<T> instantiation in the Wasm.
    private Registration? first;
    private Registration? last;

    /// <summary>Registers <paramref name="instance"/> as the <typeparamref name="T"/> service.</summary>
    public Services Add<T>(T instance)
    {
        if (instance is null)
        {
            throw new ArgumentNullException(nameof(instance));
        }

        Append(new InstanceRegistration(typeof(T), instance));
        return this;
    }

    /// <summary>
    /// Registers a <typeparamref name="T"/> service that <paramref name="factory"/> creates on first
    /// <see cref="Html.Inject{T}"/>. The factory runs in the providing scope, so it can inject services
    /// provided there or above it.
    /// </summary>
    public Services AddLazy<T>(Func<T> factory)
    {
        if (factory is null)
        {
            throw new ArgumentNullException(nameof(factory));
        }

        Append(new LazyRegistration(typeof(T), () => factory()));
        return this;
    }

    /// <summary>
    /// Registers <typeparamref name="TImplementation"/> as the <typeparamref name="TService"/> service, created on first
    /// <see cref="Html.Inject{T}"/> like <see cref="AddLazy{T}(Func{T})"/>. Its constructor parameters are injected from
    /// the providing scope. The NetWasm.UI source generator rewrites each call into
    /// <c>AddLazy&lt;TService&gt;(() =&gt; new TImplementation(Inject&lt;…&gt;(), …))</c> at compile time; there is no reflection.
    /// </summary>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public Services AddLazy<TService, TImplementation>()
        where TImplementation : TService => throw NotGenerated();

    /// <summary>Registers <typeparamref name="T"/> as its own service, with injected constructor parameters. See <see cref="AddLazy{TService, TImplementation}"/>.</summary>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public Services AddLazy<T>() => throw NotGenerated();

    /// <summary>
    /// Resolves services that are not registered by type from <paramref name="provider"/>, for example a
    /// <c>Microsoft.Extensions.DependencyInjection</c> container. <see cref="Html.Inject{T}"/> asks it for
    /// <c>typeof(T)</c> when nothing at this level or nearer registers <c>T</c>; when it returns null the lookup
    /// continues further up. The provider belongs to the caller and is never disposed.
    /// </summary>
    public Services AddServiceProvider(IServiceProvider provider)
    {
        if (provider is null)
        {
            throw new ArgumentNullException(nameof(provider));
        }

        Append(new ProviderRegistration(provider, null));
        return this;
    }

    /// <summary>
    /// Like <see cref="AddServiceProvider(IServiceProvider)"/>, with a provider that <paramref name="factory"/> creates on
    /// the first lookup in each providing scope, and that is disposed with that scope if it is <see cref="IDisposable"/>.
    /// Use it for a scope of a DI container per subtree: <c>AddServiceProvider(() =&gt; root.CreateScope().ServiceProvider)</c>.
    /// </summary>
    public Services AddServiceProvider(Func<IServiceProvider> factory)
    {
        if (factory is null)
        {
            throw new ArgumentNullException(nameof(factory));
        }

        Append(new ProviderRegistration(null, factory));
        return this;
    }

    private static InvalidOperationException NotGenerated() => new(
        "AddLazy<TService, TImplementation>() is rewritten at compile time by the NetWasm.UI source generator, which did not run for this call. " +
        "Reference the NwUi package (or the generator as an analyzer) and include NetWasm.UI.Generated in InterceptorsNamespaces, or register a factory with AddLazy(() => new ...).");

    private void Append(Registration registration)
    {
        if (last is null)
        {
            first = registration;
        }
        else
        {
            last.Next = registration;
        }

        last = registration;
    }

    internal void ApplyTo(Scope scope)
    {
        for (var r = first; r is not null; r = r.Next)
        {
            r.Apply(scope);
        }
    }

    internal static bool TryResolve<T>(out T value)
    {
        for (var s = Scope.ForLookup; s is not null; s = s.Parent)
        {
            var found = Lookup(s, typeof(T), out var o);
            if (found == 1)
            {
                value = (T)o!;
                return true;
            }

            if (found == 2 && o is T service)
            {
                value = service;
                return true;
            }
        }

        value = default!;
        return false;
    }

    // 1: a registration at this level; 2: a provider's answer (of any type, the caller checks it); 0: nothing.
    private static int Lookup(Scope s, Type type, out object? value)
    {
        if (s.TryGetLocalContext(type, out var entry))
        {
            value = ((Entry)entry!).Get();
            return 1;
        }

        if (s.TryGetLocalContext(ProviderKey, out var provider) && ((Entry)provider!).Get() is IServiceProvider sp)
        {
            value = s.Run(() => Tracker.Untracked(() => sp.GetService(type)));
            return 2;
        }

        value = null;
        return 0;
    }

    private static readonly object ProviderKey = new();

    private sealed class ProviderRegistration : Registration
    {
        private readonly IServiceProvider? provider;
        private readonly Func<IServiceProvider>? factory;

        public ProviderRegistration(IServiceProvider? provider, Func<IServiceProvider>? factory)
        {
            this.provider = provider;
            this.factory = factory;
        }

        public override void Apply(Scope scope)
        {
            if (factory is null)
            {
                scope.SetContext(ProviderKey, new Entry(provider!));
                return;
            }

            var entry = new Entry(factory, scope);
            scope.SetContext(ProviderKey, entry);
            scope.Register(entry);
        }
    }

    private abstract class Registration
    {
        public Registration? Next;

        public abstract void Apply(Scope scope);
    }

    private sealed class InstanceRegistration : Registration
    {
        private readonly Type key;
        private readonly object instance;

        public InstanceRegistration(Type key, object instance)
        {
            this.key = key;
            this.instance = instance;
        }

        public override void Apply(Scope scope) => scope.SetContext(key, new Entry(instance));
    }

    private sealed class LazyRegistration : Registration
    {
        private readonly Type key;
        private readonly Func<object?> factory;

        public LazyRegistration(Type key, Func<object?> factory)
        {
            this.key = key;
            this.factory = factory;
        }

        public override void Apply(Scope scope)
        {
            var entry = new Entry(factory, scope);
            scope.SetContext(key, entry);
            // Registered before anything built in the scope, so it is disposed after its consumers.
            scope.Register(entry);
        }
    }

    private sealed class Entry : IDisposable
    {
        private readonly Scope? owner;
        private Func<object?>? factory;
        private object? value;
        private bool creating;
        private bool disposed;

        public Entry(object value)
        {
            this.value = value;
        }

        public Entry(Func<object?> factory, Scope owner)
        {
            this.factory = factory;
            this.owner = owner;
        }

        public object? Get()
        {
            if (disposed)
            {
                throw new InvalidOperationException("The scope that provided this service has been disposed.");
            }

            var create = factory;
            if (create is null)
            {
                return value;
            }

            if (creating)
            {
                throw new InvalidOperationException("Circular service dependency: a service factory injected the service it is creating.");
            }

            creating = true;
            try
            {
                value = owner!.Run(() => Tracker.Untracked(create));
            }
            finally
            {
                creating = false;
            }

            factory = null;
            return value;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (factory is null && value is IDisposable d)
            {
                try
                {
                    d.Dispose();
                }
                catch (Exception ex)
                {
                    // Routed like a cleanup error (App.OnError, or rethrown after the update; never to an
                    // ErrorBoundary), so the rest of the scope (and of an unmount) is still disposed.
                    ErrorHandling.Report(ex, null);
                }
            }

            factory = null;
            value = null;
        }
    }
}