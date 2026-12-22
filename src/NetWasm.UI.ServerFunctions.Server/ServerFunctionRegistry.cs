using System;
using System.Collections.Generic;

namespace NetWasm.UI.ServerFunctions;

/// <summary>The contracts registered with one host, their IDs and routes, and the host's global filters.</summary>
internal sealed class ServerFunctionRegistry(IServerHost host)
{
    private readonly List<ServerServiceRegistration> registrations = [];
    private readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> routes = new(StringComparer.Ordinal);
    private readonly List<IServerFunctionFilter> filters = [];
    private IServerFunctionFilter[]? frozen;

    public IServerHost Host { get; } = host;

    public IReadOnlyList<ServerServiceRegistration> Registrations => registrations;

    public bool Mapped { get; set; }

    public void AddFilter(IServerFunctionFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        lock (filters)
        {
            if (frozen is not null)
            {
                throw new InvalidOperationException("Add global server filters before the first server function call.");
            }

            filters.Add(filter);
        }
    }

    public IServerFunctionFilter[] FreezeFilters()
    {
        lock (filters)
        {
            return frozen ??= filters.ToArray();
        }
    }

    public ServerServiceRegistration Register(
        Type contract,
        Action<ServerServiceOptions> configure,
        ServerOperation[] operations,
        Func<ServerServiceRegistration, ServerCallOrigin, object> createGuard,
        Action<NetWasm.UI.Services, Func<object>>? addService)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(createGuard);

        var options = new ServerServiceOptions();
        configure(options);
        if (!options.IsConfigured)
        {
            throw new InvalidOperationException(
                $"Choose who may call {contract.Name}: options.AllowAnonymous(), options.RequireAuthorization(), options.RequireAuthorization(\"policy\") or options.Authorize(call => …).");
        }

        Host.Validate(contract, options);
        var registration = new ServerServiceRegistration(this, contract, options, operations, createGuard, addService);
        Add(registration);
        return registration;
    }

    private void Add(ServerServiceRegistration registration)
    {
        var name = registration.Contract.FullName ?? registration.Contract.Name;
        foreach (var r in registrations)
        {
            if (r.Contract == registration.Contract)
            {
                throw new InvalidOperationException($"{name} is already registered with {Host.RegisterMethod}; a contract has one implementation.");
            }
        }

        var added = new List<(string Id, string Route)>();
        foreach (var operation in registration.Operations)
        {
            // One route may serve several methods (GET and DELETE /api/orders/{id}); a method and route pair is unique.
            var route = ServerHttp.MethodName(operation.Method) + " " + Normalize(operation.Route);
            if (ids.TryGetValue(operation.Id, out var other) || added.Exists(a => a.Id == operation.Id))
            {
                throw new InvalidOperationException($"The operation ID '{operation.Id}' of {name} is also used by {other ?? name}.");
            }

            if (routes.TryGetValue(route, out other) || added.Exists(a => a.Route == route))
            {
                throw new InvalidOperationException($"The route {ServerHttp.MethodName(operation.Method)} '{operation.Route}' of {name} is also used by {other ?? name}.");
            }

            added.Add((operation.Id, route));
        }

        foreach (var (id, route) in added)
        {
            ids[id] = name;
            routes[route] = name;
        }

        registrations.Add(registration);
    }

    // Literal segments match case-insensitively (as in ASP.NET Core routing); parameters match anything.
    private static string Normalize(string route)
    {
        var segments = route.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i] = segments[i].StartsWith('{') ? "{}" : ServerHttp.LowerAscii(segments[i]);
        }

        return string.Join('/', segments);
    }
}
