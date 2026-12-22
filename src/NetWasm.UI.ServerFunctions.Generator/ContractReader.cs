using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NetWasm.UI.ServerFunctions.Generator;

// The names match NetWasm.UI.ServerFunctions.ServerParameterType.
internal enum ParamKind
{
    Int32,
    Int64,
    Boolean,
    String,
    Guid,
    Enum,
    DateTime,
    DateOnly,
    TimeOnly,
    TimeSpan,
    Decimal,
    Object,
}

internal enum ReturnKind
{
    Task,
    TaskOf,
    ValueTask,
    ValueTaskOf,

    // IAsyncEnumerable<T>: a streaming query; ResultType is the item type.
    AsyncEnumerable,
}

internal enum NestShape
{
    Direct,
    Sequence,
    Dictionary,
}

internal sealed class Problem
{
    public Problem(DiagnosticDescriptor descriptor, Location? location, string message)
    {
        Descriptor = descriptor;
        Location = location ?? Location.None;
        Message = message;
    }

    public DiagnosticDescriptor Descriptor { get; }

    public Location Location { get; }

    public string Message { get; }

    public Diagnostic ToDiagnostic() => Diagnostic.Create(Descriptor, Location, Message);
}

/// <summary>An argument of an operation, or a validation rule on a property of an argument's type.</summary>
internal sealed class ParamModel
{
    public string Name = "";
    public string Identifier = "";
    public string Type = "";

    // The type without Nullable<T>, for casts (enums).
    public string ScalarType = "";
    public ITypeSymbol? Symbol;
    public ParamKind Kind;
    public bool Nullable;

    // A struct that can't be null: no null check.
    public bool ValueType;
    public bool InPath;
    public bool InBody;
    public long? Minimum;
    public long? Maximum;
    public int MinLength;
    public int MaxLength = -1;
    public bool Required;

    // An object flattened into the query string (a query or a DELETE).
    public List<FieldModel>? Fields;

    // The object's own validation, when its type (or one it holds) has rules.
    public NestModel? Nested;

    public bool HasRange => Minimum is not null || Maximum is not null;

    public bool HasRules => HasRange || Required || MinLength > 0 || MaxLength >= 0;
}

/// <summary>A scalar property of a flattened argument: one query-string value.</summary>
internal sealed class FieldModel
{
    public string Key = "";
    public string Member = "";
    public string ScalarType = "";
    public ParamKind Kind;
    public bool Nullable;
}

/// <summary>How to reach the validated objects in a value: itself, a sequence's items or a dictionary's values.</summary>
internal sealed class NestModel
{
    public NestShape Shape;
    public string Validator = "";
}

/// <summary>A type whose properties (or the objects they hold) carry validation attributes: one generated method.</summary>
internal sealed class ValidatedType
{
    public string Name = "";
    public string Type = "";
    public List<ParamModel> Rules = new();
    public List<(string Member, NestModel Nest)> Nested = new();
}

internal sealed class OperationModel
{
    public string Method = "";
    public string Id = "";
    public string Route = "";
    public string NormalizedRoute = "";

    // The HTTP method: Get, Post, Put, Patch or Delete (ServerMethod member names).
    public string Http = "Get";
    public bool Idempotent;

    // -1: the client's default.
    public int Retries = -1;
    public bool Transfer;

    // Seconds; 0 when not set.
    public int StaleTime;
    public int CacheTime;

    // HttpCacheMode: 0 None, 1 Private, 2 Public.
    public int HttpCache;
    public int MaxAge;
    public ReturnKind Return;
    public string ResultType = "";
    public ITypeSymbol? ResultSymbol;
    public bool ResultNullable;
    public string Signature = "";
    public string Token = "";
    public List<ParamModel> Params = new();
    public List<string> Invalidates = new();

    // [BroadcastInvalidations] (NwUi.ServerFunctions.Realtime): -1 not set (All), 0 All, 1 User, 2 None.
    public int Broadcast = -1;
    public Location? Location;

    public bool IsQuery => Http == "Get";

    // A query that returns IAsyncEnumerable<T>, sent as framed items.
    public bool Stream => Return == ReturnKind.AsyncEnumerable;

    // A command without a result: 204 No Content, ServerVoid on the wire.
    public bool Void => Return is ReturnKind.Task or ReturnKind.ValueTask;

    public bool HasBody => Params.Any(static p => p.InBody);
}

/// <summary>An <c>IServerContract</c> interface, read from source or metadata.</summary>
internal sealed class ContractModel
{
    public string Type = "";
    public string Display = "";
    public string? Namespace;
    public string OperationsName = "";
    public string OperationsType = "";
    public string Accessibility = "public";
    public bool InSource;
    public List<OperationModel> Operations = new();
    public List<ValidatedType> Validators = new();
    public List<Problem> Problems = new();

    public string OperationsMetadataName => Namespace is null ? OperationsName : Namespace + "." + OperationsName;

    public string QueriesName => OperationsName.Substring(0, OperationsName.Length - "Operations".Length) + "Queries";

    public string QueriesMetadataName => Namespace is null ? QueriesName : Namespace + "." + QueriesName;
}

internal static class ContractReader
{
    public const string ContractInterface = "NetWasm.UI.ServerFunctions.IServerContract";
    private const string QueryAttribute = "NetWasm.UI.ServerFunctions.QueryAttribute";
    private const string CommandAttribute = "NetWasm.UI.ServerFunctions.CommandAttribute";
    private const string InvalidatesAttribute = "NetWasm.UI.ServerFunctions.InvalidatesAttribute";
    private const string BroadcastAttribute = "NetWasm.UI.ServerFunctions.Realtime.BroadcastInvalidationsAttribute";
    private const string DataAnnotations = "System.ComponentModel.DataAnnotations.";

    public static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly Regex IdPattern = new("^[a-z0-9]+([._-][a-z0-9]+)*$", RegexOptions.CultureInvariant);

    // ServerMethod values, in declaration order.
    private static readonly string[] HttpMethods = { "Get", "Post", "Put", "Patch", "Delete" };

    public static bool IsContract(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Interface && type.AllInterfaces.Any(static i => i.ToDisplayString() == ContractInterface);

    public static ContractModel Read(INamedTypeSymbol type, CancellationToken ct)
    {
        var display = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var location = type.Locations.FirstOrDefault();
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : null;
        var model = new ContractModel
        {
            Type = type.ToDisplayString(TypeFormat),
            Display = display,
            Namespace = ns,
            OperationsName = ContractName(type) + "Operations",
            InSource = type.Locations.Any(static l => l.IsInSource),
        };
        model.OperationsType = "global::" + model.OperationsMetadataName;

        void Fail(DiagnosticDescriptor d, Location? at, string message) => model.Problems.Add(new Problem(d, at ?? location, message));

        if (type.TypeKind != TypeKind.Interface)
        {
            Fail(Descriptors.InvalidContract, location, $"A server contract is an interface; '{display}' is not one.");
            return model;
        }

        if (type.ContainingType is not null || type.IsGenericType)
        {
            Fail(Descriptors.InvalidContract, location, $"The server contract '{display}' must be a top-level, non-generic interface.");
        }

        if (type.Interfaces.Length != 1 || type.Interfaces[0].ToDisplayString() != ContractInterface)
        {
            Fail(Descriptors.InvalidContract, location, $"The server contract '{display}' must inherit IServerContract directly and nothing else; declare every operation in it.");
        }

        switch (type.DeclaredAccessibility)
        {
            case Accessibility.Public:
                model.Accessibility = "public";
                break;
            case Accessibility.Internal:
                model.Accessibility = "internal";
                break;
            default:
                Fail(Descriptors.InvalidContract, location, $"The server contract '{display}' must be public or internal.");
                break;
        }

        var validators = new Dictionary<ITypeSymbol, ValidatedType?>(SymbolEqualityComparer.Default);
        var methods = new HashSet<string>();
        var ids = new HashSet<string>();
        var routes = new HashSet<string>();
        foreach (var member in type.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            var at = member.Locations.FirstOrDefault() ?? location;
            if (member is IPropertySymbol or IEventSymbol)
            {
                Fail(Descriptors.InvalidContract, at, $"'{display}.{member.Name}': a server contract has only methods.");
                continue;
            }

            if (member is not IMethodSymbol method || method.MethodKind != MethodKind.Ordinary)
            {
                continue;
            }

            if (method.IsStatic || !method.IsAbstract)
            {
                Fail(Descriptors.InvalidContract, at, $"'{display}.{method.Name}' must be an instance method without a body.");
                continue;
            }

            if (!methods.Add(method.Name))
            {
                Fail(Descriptors.InvalidContract, at, $"'{display}.{method.Name}' is overloaded; give each operation its own method name.");
                continue;
            }

            var op = ReadOperation(model, type, method, at, validators, Fail);
            if (op is null)
            {
                continue;
            }

            if (!ids.Add(op.Id))
            {
                Fail(Descriptors.InvalidId, at, $"The operation ID '{op.Id}' is used by more than one method of '{display}'.");
                continue;
            }

            if (!routes.Add(op.Http + " " + op.NormalizedRoute))
            {
                Fail(Descriptors.InvalidRoute, at, $"The route {op.Http.ToUpperInvariant()} '{op.Route}' of '{display}.{method.Name}' is used by another operation of the contract.");
                continue;
            }

            model.Operations.Add(op);
        }

        return model;
    }

    /// <summary>
    /// The operations of a contract by method name, with their IDs and whether they are queries: enough to resolve
    /// <c>[Invalidates]</c> without reading (and checking) the whole contract.
    /// </summary>
    public static Dictionary<string, (string Id, bool IsQuery, bool IsStream)> OperationIds(INamedTypeSymbol type)
    {
        var result = new Dictionary<string, (string, bool, bool)>();
        foreach (var member in type.GetMembers())
        {
            if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: false } method || result.ContainsKey(method.Name))
            {
                continue;
            }

            var query = Attribute(method, QueryAttribute);
            var attribute = query ?? Attribute(method, CommandAttribute);
            var id = attribute is { ConstructorArguments.Length: 1 } ? attribute.ConstructorArguments[0].Value as string : null;
            result.Add(method.Name, (id ?? DefaultId(type, method), query is not null, IsAsyncEnumerable(method.ReturnType)));
        }

        return result;
    }

    private static bool IsAsyncEnumerable(ITypeSymbol type) =>
        type is INamedTypeSymbol { MetadataName: "IAsyncEnumerable`1" } named && named.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic";

    // The contract's name without the interface prefix: IOrdersApi -> OrdersApi.
    private static string ContractName(INamedTypeSymbol type) =>
        type.Name.Length > 1 && type.Name[0] == 'I' && char.IsUpper(type.Name[1]) ? type.Name.Substring(1) : type.Name;

    // {contract}.{method} in kebab case, without the interface prefix and the Async suffix: IOrdersApi.CreateAsync ->
    // orders-api.create.
    public static string DefaultId(INamedTypeSymbol type, IMethodSymbol method)
    {
        var name = method.Name;
        if (name.Length > 5 && name.EndsWith("Async", System.StringComparison.Ordinal))
        {
            name = name.Substring(0, name.Length - 5);
        }

        return Kebab(ContractName(type)) + "." + Kebab(name);
    }

    private static string Kebab(string name)
    {
        var b = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '_')
            {
                b.Append('-');
                continue;
            }

            if (char.IsUpper(c))
            {
                var previous = i > 0 ? name[i - 1] : '\0';
                var next = i + 1 < name.Length ? name[i + 1] : '\0';
                if (i > 0 && previous != '_' && (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && char.IsLower(next))))
                {
                    b.Append('-');
                }

                b.Append(char.ToLowerInvariant(c));
                continue;
            }

            b.Append(c);
        }

        return b.ToString();
    }

    private static AttributeData? Attribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == name);

    private static OperationModel? ReadOperation(
        ContractModel model,
        INamedTypeSymbol contract,
        IMethodSymbol method,
        Location? at,
        Dictionary<ITypeSymbol, ValidatedType?> validators,
        System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var where = model.Display + "." + method.Name;
        var query = Attribute(method, QueryAttribute);
        var command = Attribute(method, CommandAttribute);
        if (query is not null && command is not null)
        {
            fail(Descriptors.InvalidContract, at, $"'{where}' is either a [Query] or a [Command], not both.");
            return null;
        }

        var attribute = query ?? command;
        var id = attribute is { ConstructorArguments.Length: 1 } ? attribute.ConstructorArguments[0].Value as string : null;
        string? path = null;
        var transfer = false;
        var http = query is not null ? "Get" : "Post";
        bool? idempotent = null;
        var retries = -1;
        int staleTime = 0, cacheTime = 0, httpCache = 0, maxAge = 0;
        var invalidates = new List<string>();
        var ok = true;
        foreach (var named in attribute is null ? System.Collections.Immutable.ImmutableArray<KeyValuePair<string, TypedConstant>>.Empty : attribute.NamedArguments)
        {
            switch (named.Key)
            {
                case "Path":
                    path = named.Value.Value as string;
                    break;
                case "Transfer" when named.Value.Value is bool b:
                    transfer = b;
                    break;
                case "Method" when named.Value.Value is int m:
                    if (m <= 0 || m >= HttpMethods.Length)
                    {
                        fail(Descriptors.UnsupportedSignature, at, $"'{where}' is a [Command], which uses POST, PUT, PATCH or DELETE; a read is a [Query] (GET).");
                        return null;
                    }

                    http = HttpMethods[m];
                    break;
                case "Idempotent" when named.Value.Value is bool i:
                    idempotent = i;
                    break;
                case "Retries" when named.Value.Value is int r:
                    retries = r;
                    break;
                case "StaleTime" when named.Value.Value is int s:
                    staleTime = s;
                    break;
                case "CacheTime" when named.Value.Value is int c:
                    cacheTime = c;
                    break;
                case "HttpCache" when named.Value.Value is int h:
                    httpCache = h;
                    break;
                case "MaxAge" when named.Value.Value is int a:
                    maxAge = a;
                    break;
                case "Invalidates" when !named.Value.IsNull:
                    foreach (var value in named.Value.Values)
                    {
                        if (value.Value is string target)
                        {
                            invalidates.Add(target);
                        }
                    }

                    break;
            }
        }

        if (id is null)
        {
            id = DefaultId(contract, method);
            if (!IdPattern.IsMatch(id))
            {
                fail(Descriptors.InvalidId, at, $"The default operation ID '{id}' of '{where}' is not valid; give it one: [{(query is null ? "Command" : "Query")}(\"orders.list\")]. An ID is lower-case ASCII letters and digits separated by '.', '-' or '_'.");
                return null;
            }
        }
        else if (!IdPattern.IsMatch(id))
        {
            fail(Descriptors.InvalidId, at, $"The operation ID '{id}' of '{where}' must be lower-case ASCII letters and digits separated by '.', '-' or '_': 'orders.list'.");
            return null;
        }

        if (method.IsGenericMethod)
        {
            fail(Descriptors.UnsupportedSignature, at, $"'{where}' must not be generic.");
            ok = false;
        }

        ITypeSymbol? result = null;
        ReturnKind? returns = null;
        if (method.ReturnType is INamedTypeSymbol returned && returned.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
        {
            switch (returned.MetadataName)
            {
                case "Task`1":
                    returns = ReturnKind.TaskOf;
                    result = returned.TypeArguments[0];
                    break;
                case "ValueTask`1":
                    returns = ReturnKind.ValueTaskOf;
                    result = returned.TypeArguments[0];
                    break;
                case "Task":
                    returns = ReturnKind.Task;
                    break;
                case "ValueTask":
                    returns = ReturnKind.ValueTask;
                    break;
            }
        }
        else if (IsAsyncEnumerable(method.ReturnType))
        {
            returns = ReturnKind.AsyncEnumerable;
            result = ((INamedTypeSymbol)method.ReturnType).TypeArguments[0];
            if (query is null)
            {
                fail(Descriptors.InvalidStream, at, $"The command '{where}' returns IAsyncEnumerable<T>, but only a [Query] can stream. Return Task<T> with a list, or make it a [Query] if it only reads.");
                ok = false;
            }
            else if (transfer)
            {
                fail(Descriptors.InvalidStream, at, $"The query '{where}' streams (IAsyncEnumerable<T>), so it can't set Transfer: a rendered page can't carry a stream. Remove Transfer, or return Task<T> with a list.");
                ok = false;
            }
        }

        if (returns is null || (query is not null && result is null))
        {
            fail(Descriptors.UnsupportedSignature, at, query is not null
                ? $"The query '{where}' must return Task<T>, ValueTask<T> or IAsyncEnumerable<T>."
                : $"The command '{where}' must return Task, Task<T>, ValueTask or ValueTask<T>.");
            ok = false;
        }

        var parameters = method.Parameters;
        if (parameters.Length == 0 || parameters[parameters.Length - 1].Type.ToDisplayString() != "System.Threading.CancellationToken")
        {
            fail(Descriptors.UnsupportedSignature, at, $"The last parameter of '{where}' must be a CancellationToken.");
            return null;
        }

        var isIdempotent = idempotent ?? http is "Get" or "Put" or "Delete";
        if (retries < -1)
        {
            fail(Descriptors.InvalidRetries, at, $"'{where}' sets Retries = {retries}: use 0 or more (0 turns retries off), or leave it out for the client's default.");
            ok = false;
        }
        else if (retries > 0 && !isIdempotent)
        {
            fail(Descriptors.InvalidRetries, at, $"'{where}' sets Retries but is not idempotent, so it is never retried: a second run could repeat its effect. Set Idempotent = true if running it twice is safe, or remove Retries.");
            ok = false;
        }

        if (staleTime < 0 || cacheTime < 0 || maxAge < 0)
        {
            fail(Descriptors.InvalidCaching, at, $"'{where}' sets a negative StaleTime, CacheTime or MaxAge: use seconds, 0 or more.");
            ok = false;
        }

        if (httpCache < 0 || httpCache > 2)
        {
            fail(Descriptors.InvalidCaching, at, $"'{where}' sets HttpCache = {httpCache}: use HttpCacheMode.None, Private or Public.");
            ok = false;
        }

        if (maxAge > 0 && httpCache == 0)
        {
            fail(Descriptors.InvalidCaching, at, $"'{where}' sets MaxAge without HttpCache, so nothing is cached: set HttpCache = HttpCacheMode.Private (or Public for data that is the same for everyone).");
            ok = false;
        }

        if (returns == ReturnKind.AsyncEnumerable && (staleTime | cacheTime | httpCache | maxAge) != 0)
        {
            fail(Descriptors.InvalidCaching, at, $"The query '{where}' streams (IAsyncEnumerable<T>), so it can't set StaleTime, CacheTime, HttpCache or MaxAge: a stream is read once, live. Return Task<T> with a list to cache it.");
            ok = false;
        }

        var op = new OperationModel
        {
            Method = method.Name,
            Id = id,
            Http = http,
            Idempotent = isIdempotent,
            Retries = retries,
            Transfer = transfer,
            StaleTime = staleTime,
            CacheTime = cacheTime,
            HttpCache = httpCache,
            MaxAge = maxAge,
            Return = returns ?? ReturnKind.TaskOf,
            Token = Escape(parameters[parameters.Length - 1].Name),
            Location = at,
        };

        for (var i = 0; i < parameters.Length - 1; i++)
        {
            var param = ReadParameter(model, parameters[i], where, validators, fail);
            if (param is null)
            {
                ok = false;
                continue;
            }

            op.Params.Add(param);
        }

        if (parameters[parameters.Length - 1].RefKind != RefKind.None)
        {
            fail(Descriptors.UnsupportedSignature, at, $"The CancellationToken of '{where}' must be passed by value.");
            ok = false;
        }

        if (result is not null)
        {
            op.ResultSymbol = result;
            op.ResultType = result.ToDisplayString(TypeFormat);
            op.ResultNullable = result.NullableAnnotation == NullableAnnotation.Annotated
                || result is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        }
        else
        {
            op.ResultType = "global::NetWasm.UI.ServerFunctions.ServerVoid";
        }

        var route = path ?? "/api/fn/" + id;
        var routeError = BindRoute(route, op.Params, out var normalized);
        if (routeError is not null)
        {
            fail(Descriptors.InvalidRoute, at, $"The route '{route}' of '{where}' {routeError}");
            return null;
        }

        // GET and DELETE have no body: objects are flattened into the query string. The other methods send every argument
        // that is not a path segment in the body.
        var keys = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var p in op.Params)
        {
            if (!p.InPath && p.Kind != ParamKind.Object)
            {
                keys.Add(p.Name);
            }
        }

        foreach (var p in op.Params)
        {
            if (p.InPath)
            {
                continue;
            }

            if (http is not ("Get" or "Delete"))
            {
                p.InBody = true;
            }
            else if (p.Kind == ParamKind.Object && !Flatten(p, where, http, keys, fail))
            {
                ok = false;
            }
        }

        foreach (var a in method.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() != InvalidatesAttribute)
            {
                continue;
            }

            if (query is not null)
            {
                fail(Descriptors.InvalidInvalidation, at, $"The query '{where}' can't invalidate: only commands change data. Remove [Invalidates].");
                return null;
            }

            if (!Invalidations(a, contract, where, at, op.Invalidates, fail))
            {
                ok = false;
            }
        }

        if (query is not null && invalidates.Count > 0)
        {
            fail(Descriptors.InvalidInvalidation, at, $"The query '{where}' can't invalidate: only commands change data.");
            ok = false;
        }

        if (invalidates.Count > 0 && !Resolve(contract, invalidates, where, at, op.Invalidates, fail))
        {
            ok = false;
        }

        // NwUi.ServerFunctions.Realtime: who the server pushes this command's invalidations to.
        if (Attribute(method, BroadcastAttribute) is { } broadcast)
        {
            if (query is not null || op.Invalidates.Count == 0)
            {
                fail(Descriptors.InvalidBroadcast, at, query is not null
                    ? $"The query '{where}' has [BroadcastInvalidations], but only a command that invalidates queries pushes invalidations. Remove the attribute."
                    : $"The command '{where}' has [BroadcastInvalidations] but invalidates no queries, so there is nothing to push. Add [Invalidates(...)] or Invalidates = [...], or remove the attribute.");
                ok = false;
            }
            else if (broadcast.ConstructorArguments is { Length: 1 } a && a[0].Value is int audience && audience is >= 0 and <= 2)
            {
                op.Broadcast = audience;
            }
            else
            {
                fail(Descriptors.InvalidBroadcast, at, $"[BroadcastInvalidations] on '{where}' must name InvalidationAudience.All, User or None.");
                ok = false;
            }
        }

        if (!ok || returns is null)
        {
            return null;
        }

        op.Route = route;
        op.NormalizedRoute = normalized;
        op.Signature = id + "@" + Hash(op, result);
        return op;
    }

    private static bool Invalidations(AttributeData a, INamedTypeSymbol contract, string where, Location? at, List<string> ids, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var args = a.ConstructorArguments;
        var target = contract;
        var names = new List<string>();
        var index = 0;
        if (args.Length == 2)
        {
            if (args[0].Value is not INamedTypeSymbol other || !IsContract(other))
            {
                fail(Descriptors.InvalidInvalidation, at, $"[Invalidates] on '{where}' names {args[0].Value?.ToString() ?? "null"}, which is not a server contract (an interface inheriting IServerContract).");
                return false;
            }

            target = other;
            index = 1;
        }

        if (args.Length > index && args[index].Kind == TypedConstantKind.Array && !args[index].IsNull)
        {
            foreach (var value in args[index].Values)
            {
                if (value.Value is string name)
                {
                    names.Add(name);
                }
            }
        }

        if (names.Count == 0 && index == 0)
        {
            fail(Descriptors.InvalidInvalidation, at, $"[Invalidates] on '{where}' names no query: [Invalidates(nameof(ListAsync))].");
            return false;
        }

        if (names.Count == 0)
        {
            // Every query of the other contract.
            foreach (var operation in OperationIds(target).Values)
            {
                if (operation.IsQuery && !operation.IsStream && !ids.Contains(operation.Id))
                {
                    ids.Add(operation.Id);
                }
            }

            return true;
        }

        return Resolve(target, names, where, at, ids, fail);
    }

    private static bool Resolve(INamedTypeSymbol target, List<string> names, string where, Location? at, List<string> ids, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var operations = OperationIds(target);
        var display = target.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var ok = true;
        foreach (var name in names)
        {
            if (!operations.TryGetValue(name, out var operation))
            {
                fail(Descriptors.InvalidInvalidation, at, $"'{where}' invalidates '{name}', which is not a method of '{display}'. Use nameof: [Invalidates(nameof(ListAsync))].");
                ok = false;
            }
            else if (!operation.IsQuery)
            {
                fail(Descriptors.InvalidInvalidation, at, $"'{where}' invalidates '{display}.{name}', which is not a [Query]; only query results are kept and refetched.");
                ok = false;
            }
                            else if (operation.IsStream)
                            {
                                fail(Descriptors.InvalidInvalidation, at, $"'{where}' invalidates '{display}.{name}', which streams (IAsyncEnumerable<T>); a stream is read once and never kept, so there is nothing to refetch.");
                                ok = false;
                            }
            else if (!ids.Contains(operation.Id))
            {
                ids.Add(operation.Id);
            }
        }

        return ok;
    }

    // Spreads an object's scalar properties over the query string: ?status=1&page=2.
    private static bool Flatten(ParamModel p, string where, string http, HashSet<string> keys, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var type = p.Symbol!;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n)
        {
            type = n.TypeArguments[0];
        }

        var verb = http == "Get" ? "A query" : "A DELETE";
        if (type is not INamedTypeSymbol named || named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || Element(type) is not null)
        {
            fail(Descriptors.UnsupportedSignature, p.Symbol!.Locations.FirstOrDefault(), $"{verb} has no body, so '{p.Name}' of '{where}' goes in the query string, which takes scalars and objects with scalar properties; a {type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)} is neither. Make the operation a [Command] (POST) to send it in the body.");
            return false;
        }

        var fields = new List<FieldModel>();
        foreach (var (property, json) in DtoMembers.Properties(named))
        {
            var kind = Scalar(property.Type, out var nullable, out var scalar);
            if (kind is null)
            {
                fail(Descriptors.UnsupportedSignature, null, $"{verb} has no body, so the properties of '{p.Name}' of '{where}' go in the query string; '{named.Name}.{property.Name}' is a {property.Type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}, not a scalar. Flatten it or make the operation a [Command] (POST) to send it in the body.");
                return false;
            }

            foreach (var c in json)
            {
                if (c is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-' or '.'))
                {
                    fail(Descriptors.UnsupportedSignature, null, $"The JSON name '{json}' of '{named.Name}.{property.Name}' is a query-string key of '{where}': use ASCII letters, digits and '_', '-', '.'.");
                    return false;
                }
            }

            if (!keys.Add(json))
            {
                fail(Descriptors.UnsupportedSignature, null, $"The query-string key '{json}' of '{where}' is used twice (by '{named.Name}.{property.Name}' and another argument or property). Rename one with [JsonPropertyName].");
                return false;
            }

            fields.Add(new FieldModel
            {
                Key = json,
                Member = Escape(property.Name),
                ScalarType = scalar,
                Kind = kind.Value,
                Nullable = nullable,
            });
        }

        p.Fields = fields;
        return true;
    }

    // A scalar argument type, unwrapping Nullable<T>; null for objects and collections.
    private static ParamKind? Scalar(ITypeSymbol type, out bool nullable, out string scalar)
    {
        nullable = false;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n)
        {
            type = n.TypeArguments[0];
            nullable = true;
        }

        scalar = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(TypeFormat);
        switch (type.SpecialType)
        {
            case SpecialType.System_Int32:
                return ParamKind.Int32;
            case SpecialType.System_Int64:
                return ParamKind.Int64;
            case SpecialType.System_Boolean:
                return ParamKind.Boolean;
            case SpecialType.System_Decimal:
                return ParamKind.Decimal;
            case SpecialType.System_DateTime:
                return ParamKind.DateTime;
            case SpecialType.System_String:
                nullable = type.NullableAnnotation == NullableAnnotation.Annotated;
                return ParamKind.String;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return ParamKind.Enum;
        }

        if (type.ContainingNamespace?.ToDisplayString() == "System")
        {
            switch (type.MetadataName)
            {
                case "Guid":
                    return ParamKind.Guid;
                case "DateOnly":
                    return ParamKind.DateOnly;
                case "TimeOnly":
                    return ParamKind.TimeOnly;
                case "TimeSpan":
                    return ParamKind.TimeSpan;
            }
        }

        return null;
    }

    private static ParamModel? ReadParameter(
        ContractModel model,
        IParameterSymbol p,
        string where,
        Dictionary<ITypeSymbol, ValidatedType?> validators,
        System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var at = p.Locations.FirstOrDefault();
        if (p.RefKind != RefKind.None || p.IsParams)
        {
            fail(Descriptors.UnsupportedSignature, at, $"The parameter '{p.Name}' of '{where}' must be passed by value, without params.");
            return null;
        }

        foreach (var c in p.Name)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_'))
            {
                fail(Descriptors.UnsupportedSignature, at, $"The parameter '{p.Name}' of '{where}' is also its query-string or JSON key: use ASCII letters, digits and '_'.");
                return null;
            }
        }

        var kind = Scalar(p.Type, out var nullable, out var scalar);
        var param = new ParamModel
        {
            Name = p.Name,
            Identifier = Escape(p.Name),
            Type = p.Type.ToDisplayString(TypeFormat),
            ScalarType = scalar,
            Symbol = p.Type,
            Kind = kind ?? ParamKind.Object,
            Nullable = nullable,
        };

        if (kind is null)
        {
            if (p.Type.TypeKind is TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Delegate or TypeKind.Pointer or TypeKind.FunctionPointer
                || p.Type.SpecialType == SpecialType.System_Object)
            {
                fail(Descriptors.UnsupportedSignature, at, $"The parameter '{p.Name}' of '{where}' is a {p.Type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}: arguments are scalars or plain types (records, classes, structs, arrays, lists).");
                return null;
            }

            param.Nullable = p.Type.NullableAnnotation == NullableAnnotation.Annotated
                || p.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            param.ValueType = p.Type.IsValueType && !param.Nullable;
            param.Nested = Nest(model, p.Type, validators, fail);
        }

        return Rules(param, p.GetAttributes(), p.Name, where, at, fail) ? param : null;
    }

    // Reads the validation attributes of an argument or a property into rule.
    private static bool Rules(ParamModel rule, IEnumerable<AttributeData> attributes, string name, string where, Location? at, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var ok = true;
        var number = rule.Kind is ParamKind.Int32 or ParamKind.Int64;
        var text = rule.Kind == ParamKind.String;
        var sized = text || rule.Kind == ParamKind.Object;
        foreach (var a in attributes)
        {
            var cls = a.AttributeClass;
            if (cls is null)
            {
                continue;
            }

            switch (cls.ToDisplayString())
            {
                case DataAnnotations + "RangeAttribute" when number && a.NamedArguments.IsEmpty
                    && a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is int min && a.ConstructorArguments[1].Value is int max:
                    rule.Minimum = min;
                    rule.Maximum = max;
                    break;
                case DataAnnotations + "RequiredAttribute" when sized || (number && rule.Nullable):
                    if (text && a.NamedArguments.Any(static x => x.Key == "AllowEmptyStrings" && x.Value.Value is true))
                    {
                        rule.Nullable = false;
                    }
                    else
                    {
                        rule.Required = true;
                    }

                    break;
                case DataAnnotations + "RequiredAttribute" when !rule.Nullable:
                    // A value that can't be null is always present.
                    break;
                case DataAnnotations + "StringLengthAttribute" when text && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int length:
                    rule.MaxLength = length;
                    foreach (var named in a.NamedArguments)
                    {
                        if (named.Key == "MinimumLength" && named.Value.Value is int minimum)
                        {
                            rule.MinLength = minimum;
                        }
                    }

                    break;
                case DataAnnotations + "MinLengthAttribute" when sized && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int minLength:
                    rule.MinLength = minLength;
                    break;
                case DataAnnotations + "MaxLengthAttribute" when sized:
                    rule.MaxLength = a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int maxLength ? maxLength : -1;
                    break;
                default:
                    if (DerivesFrom(cls, DataAnnotations + "ValidationAttribute"))
                    {
                        fail(Descriptors.UnsupportedSignature, at, $"[{cls.Name}] on '{name}' of '{where}' is not supported: server functions check [Range(int, int)] on int and long, [Required] on strings, objects and nullable values, [StringLength] on strings and [MinLength] and [MaxLength] on strings and collections.");
                        ok = false;
                    }

                    break;
            }
        }

        return ok;
    }

    // The validation reachable from a value of this type: itself, its items or its values.
    private static NestModel? Nest(ContractModel model, ITypeSymbol type, Dictionary<ITypeSymbol, ValidatedType?> validators, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n)
        {
            type = n.TypeArguments[0];
        }

        var shape = NestShape.Direct;
        if (Element(type) is { } element)
        {
            (shape, type) = element;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } inner)
            {
                type = inner.TypeArguments[0];
            }

            // Collections of collections are not looked into.
            if (Element(type) is not null)
            {
                return null;
            }
        }

        var validated = Validator(model, type, validators, fail);
        return validated is null ? null : new NestModel { Shape = shape, Validator = validated.Name };
    }

    // The item type of an array or sequence, or the value type of a dictionary; null for anything else (strings too).
    private static (NestShape Shape, ITypeSymbol Type)? Element(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return (NestShape.Sequence, array.ElementType);
        }

        if (type.SpecialType == SpecialType.System_String || type is not INamedTypeSymbol named)
        {
            return null;
        }

        ITypeSymbol? item = null;
        foreach (var i in named.AllInterfaces.Add(named))
        {
            if (i.TypeArguments.Length == 2 && i.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic"
                && i.MetadataName is "IDictionary`2" or "IReadOnlyDictionary`2")
            {
                return (NestShape.Dictionary, i.TypeArguments[1]);
            }

            if (i.TypeArguments.Length == 1 && i.MetadataName == "IEnumerable`1" && i.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic")
            {
                item = i.TypeArguments[0];
            }
        }

        return item is null ? null : (NestShape.Sequence, item);
    }

    private static ValidatedType? Validator(ContractModel model, ITypeSymbol type, Dictionary<ITypeSymbol, ValidatedType?> validators, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        if (type is not INamedTypeSymbol named || named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || named.SpecialType != SpecialType.None)
        {
            return null;
        }

        var ns = named.ContainingNamespace?.ToDisplayString() ?? "";
        if (ns == "System" || ns.StartsWith("System.", System.StringComparison.Ordinal))
        {
            return null;
        }

        if (validators.TryGetValue(named, out var known))
        {
            return known;
        }

        // A type that holds itself is validated by the method being built.
        var validated = new ValidatedType
        {
            Name = "__NwuiValidate" + model.Validators.Count,
            Type = named.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(TypeFormat),
        };
        validators[named] = validated;
        model.Validators.Add(validated);
        var typeName = named.Name;
        foreach (var (property, _) in DtoMembers.Properties(named))
        {
            var kind = Scalar(property.Type, out var nullable, out _) ?? ParamKind.Object;
            var rule = new ParamModel
            {
                Name = typeName + "." + property.Name,
                Identifier = Escape(property.Name),
                Kind = kind,

                // Properties are checked only for the attributes they carry: a missing string or object is allowed unless
                // [Required].
                Nullable = nullable || kind is ParamKind.String or ParamKind.Object,
            };

            // A record's positional parameter carries attributes written without a target ([Required] string Name).
            var attributes = property.GetAttributes().AsEnumerable();
            if (named.IsRecord)
            {
                foreach (var ctor in named.InstanceConstructors)
                {
                    if (ctor.Parameters.FirstOrDefault(c => c.Name == property.Name) is { } positional)
                    {
                        attributes = attributes.Concat(positional.GetAttributes());
                        break;
                    }
                }
            }

            if (Rules(rule, attributes, rule.Name, typeName, property.Locations.FirstOrDefault(), fail)
                && rule.HasRules && kind is ParamKind.String or ParamKind.Int32 or ParamKind.Int64 or ParamKind.Object)
            {
                validated.Rules.Add(rule);
            }

            if (kind == ParamKind.Object && Nest(model, property.Type, validators, fail) is { } nest)
            {
                validated.Nested.Add((Escape(property.Name), nest));
            }
        }

        if (validated.Rules.Count == 0 && validated.Nested.Count == 0)
        {
            validators[named] = null;
            model.Validators.Remove(validated);
            return null;
        }

        return validated;
    }

    // Binds {name} segments to parameters and checks that the route is unambiguous.
    private static string? BindRoute(string route, List<ParamModel> ps, out string normalized)
    {
        normalized = "";
        if (route.Length < 2 || route[0] != '/')
        {
            return "must start with '/' and name a path: '/api/items/{id}'.";
        }

        var b = new StringBuilder();
        var bound = new HashSet<string>();
        foreach (var segment in route.Substring(1).Split('/'))
        {
            b.Append('/');
            if (segment.Length == 0)
            {
                return "has an empty segment.";
            }

            if (segment[0] == '{')
            {
                var name = segment.Length > 2 && segment[segment.Length - 1] == '}' ? segment.Substring(1, segment.Length - 2) : null;
                var param = name is null ? null : ps.FirstOrDefault(p => p.Name == name);
                if (param is null)
                {
                    return $"has the segment '{segment}', which names no parameter. A route parameter is a whole segment: '{{id}}'.";
                }

                if (!bound.Add(name!))
                {
                    return $"uses '{{{name}}}' twice.";
                }

                if (param.Kind is not (ParamKind.Int32 or ParamKind.Int64 or ParamKind.Boolean or ParamKind.Guid) || param.Nullable)
                {
                    return $"takes '{name}', which must be an int, long, bool or Guid to be a route segment; pass other and nullable values in the query string or body instead.";
                }

                param.InPath = true;
                b.Append("{}");
                continue;
            }

            foreach (var c in segment)
            {
                if (c is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '.' or '_' or '~'))
                {
                    return $"has '{c}' in '{segment}': literal segments use ASCII letters, digits and '-', '.', '_', '~'.";
                }

                b.Append(c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c);
            }
        }

        normalized = b.ToString();
        return null;
    }

    // FNV-1a over the operation's method, route, arguments and result shape: the server answers a client built from a
    // different contract with ContractMismatch.
    private static string Hash(OperationModel op, ITypeSymbol? result)
    {
        var s = new StringBuilder();
        s.Append(op.Http).Append(' ').Append(op.Id).Append('|').Append(op.Route).Append('|');
        if (op.Stream)
        {
            s.Append("stream|");
        }
        foreach (var p in op.Params)
        {
            s.Append(p.Name).Append(':').Append(p.Kind).Append(p.Nullable ? "?" : "").Append(p.InBody ? "@" : "");
            if (p.Kind is ParamKind.Object or ParamKind.Enum)
            {
                Shape(s, p.Symbol!, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
            }

            s.Append(',');
        }

        s.Append('|');
        if (result is null)
        {
            s.Append("void");
        }
        else
        {
            Shape(s, result, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
        }

        return Fnv(s.ToString());
    }

    // The signature of a realtime event: its ID and the shape its codecs write, so both sides agree on both.
    internal static string EventSignature(string id, ITypeSymbol type)
    {
        var s = new StringBuilder("event ").Append(id).Append('|');
        Shape(s, type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
        return Fnv(s.ToString());
    }

    private static string Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var by in Encoding.UTF8.GetBytes(text))
        {
            hash = unchecked((hash ^ by) * 16777619u);
        }

        return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Shape(StringBuilder s, ITypeSymbol type, HashSet<ITypeSymbol> visiting)
    {
        if (type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            s.Append('?');
        }

        if (type is IArrayTypeSymbol array)
        {
            Shape(s, array.ElementType, visiting);
            s.Append("[]");
            return;
        }

        if (type is not INamedTypeSymbol named)
        {
            s.Append(type.ToDisplayString());
            return;
        }

        s.Append(named.ContainingNamespace?.ToDisplayString()).Append('.').Append(named.MetadataName);
        if (named.IsGenericType)
        {
            s.Append('<');
            foreach (var arg in named.TypeArguments)
            {
                Shape(s, arg, visiting);
                s.Append(',');
            }

            s.Append('>');
        }

        var ns = named.ContainingNamespace?.ToDisplayString() ?? "";
        if (named.SpecialType != SpecialType.None || named.TypeKind == TypeKind.Enum || ns == "System" || ns.StartsWith("System.", System.StringComparison.Ordinal)
            || !visiting.Add(named))
        {
            return;
        }

        // The members codecs write, in order: MessagePack objects are positional, JSON ones named.
        s.Append('{');
        foreach (var (property, json) in DtoMembers.Properties(named))
        {
            s.Append(json).Append(':');
            Shape(s, property.Type, visiting);
            s.Append(';');
        }

        s.Append('}');
        visiting.Remove(named);
    }

    private static bool DerivesFrom(INamedTypeSymbol type, string baseName)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == baseName)
            {
                return true;
            }
        }

        return false;
    }

    public static string Escape(string name) =>
        SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(name)) ? "@" + name : name;
}

internal static class Descriptors
{
    private const string Category = "NetWasm.UI.ServerFunctions";

    public static readonly DiagnosticDescriptor InvalidContract = new(
        "NWUI201", "Invalid server contract", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedSignature = new(
        "NWUI202", "Unsupported server function signature", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidId = new(
        "NWUI203", "Invalid server function ID", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRoute = new(
        "NWUI204", "Invalid server function route", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRegistration = new(
        "NWUI206", "Invalid server function registration", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    // NWUI205 (missing JSON metadata) was retired with [ServerContract(typeof(JsonContext))]; the ID stays unused.
    public static readonly DiagnosticDescriptor UnsupportedType = new(
        "NWUI207", "Unsupported server function type", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidOptions = new(
        "NWUI208", "Invalid server function options", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidInvalidation = new(
        "NWUI209", "Invalid server function invalidation", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRetries = new(
        "NWUI210", "Invalid server function retries", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidStream = new(
        "NWUI211", "Invalid streaming server function", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidCaching = new(
        "NWUI212", "Invalid server function caching", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRealtimeOptions = new(
        "NWUI213", "Invalid realtime options", "{0}", "NetWasm.UI.Realtime", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidReceive = new(
        "NWUI214", "Invalid realtime Receive", "{0}", "NetWasm.UI.Realtime", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DuplicateEventId = new(
        "NWUI215", "Duplicate realtime event ID", "{0}", "NetWasm.UI.Realtime", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidEvent = new(
        "NWUI216", "Invalid realtime event type", "{0}", "NetWasm.UI.Realtime", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidBroadcast = new(
        "NWUI217", "Invalid invalidation broadcast", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
