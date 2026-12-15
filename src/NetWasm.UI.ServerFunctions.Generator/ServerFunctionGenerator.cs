using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.ServerFunctions.Generator;

/// <summary>
/// Writes Server Functions: next to each <c>[ServerContract]</c> interface its <c>…Operations</c> metadata; at each
/// <c>AddServerClient&lt;T&gt;()</c> (browser) an HTTP proxy; at each <c>AddServerService&lt;T, TImplementation&gt;()</c>
/// (ASP.NET Core) a guarded service and its endpoints. The calls are rewritten with C# interceptors.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ServerFunctionGenerator : IIncrementalGenerator
{
    private const string Sf = "global::NetWasm.UI.ServerFunctions.";
    private const string Di = "global::Microsoft.Extensions.DependencyInjection.";
    private const string Data = "global::NetWasm.UI.Data.";
    private const string QueryRequestType = "NetWasm.UI.Data.QueryRequest`1";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contracts = context.SyntaxProvider.ForAttributeWithMetadataName(
            ContractReader.ContractAttribute,
            static (node, _) => node is InterfaceDeclarationSyntax,
            static (ctx, ct) => ContractReader.Read((INamedTypeSymbol)ctx.TargetSymbol, ct));

        // Query helpers only when the contract project references NwUi.Data; without it nothing about queries is emitted.
        var queries = context.CompilationProvider.Select(static (c, _) => c.GetTypeByMetadataName(QueryRequestType) is not null);

        context.RegisterSourceOutput(contracts.Combine(queries), static (spc, pair) =>
        {
            var (contract, withQueries) = pair;
            foreach (var problem in contract.Problems)
            {
                spc.ReportDiagnostic(problem.ToDiagnostic());
            }

            if (contract.Problems.Count == 0)
            {
                spc.AddSource(contract.OperationsMetadataName + ".g.cs", EmitOperations(contract));
                if (withQueries)
                {
                    spc.AddSource(contract.QueriesMetadataName + ".g.cs", EmitQueries(contract));
                }
            }
        });

        var clients = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => IsCall(node, "AddServerClient", 1),
                static (ctx, ct) => Analyze(ctx, ct, server: false))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!);

        context.RegisterSourceOutput(clients.Collect(), static (spc, all) => Emit(spc, all, server: false));

        var servers = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => IsCall(node, "AddServerService", 2),
                static (ctx, ct) => Analyze(ctx, ct, server: true))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!);

        context.RegisterSourceOutput(servers.Collect(), static (spc, all) => Emit(spc, all, server: true));
    }

    private static bool IsCall(SyntaxNode node, string name, int typeArguments) => node is InvocationExpressionSyntax
    {
        Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax name2 },
    } && name2.Identifier.ValueText == name && name2.TypeArgumentList.Arguments.Count == typeArguments;

    private static Call? Analyze(GeneratorSyntaxContext ctx, CancellationToken ct, bool server)
    {
        var invocation = (InvocationExpressionSyntax)ctx.Node;
        if (ctx.SemanticModel.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method)
        {
            return null;
        }

        var owner = method.ContainingType;
        var expected = server
            ? owner is { Name: "ServerServiceCollectionExtensions" } && owner.ContainingAssembly?.Name == "NetWasm.UI.ServerFunctions.AspNetCore"
            : owner is { Name: "ServerClientExtensions" } && owner.ContainingNamespace?.ToDisplayString() == "NetWasm.UI.ServerFunctions";
        if (!expected)
        {
            return null;
        }

        var location = ((MemberAccessExpressionSyntax)invocation.Expression).Name.GetLocation();
        var call = new Call { Location = location };
        var argument = method.TypeArguments[0];
        if (argument is not INamedTypeSymbol type || !ContractReader.IsContract(type))
        {
            call.Problem = $"'{argument.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}' must be an interface marked [ServerContract] to be registered with {method.Name}<…>().";
            return call;
        }

        var contract = ContractReader.Read(type, ct);
        if (contract.Problems.Count > 0)
        {
            // A contract in this project reports its own problems; one from a reference was built without them.
            if (contract.InSource)
            {
                return null;
            }

            call.Problem = $"'{contract.Display}' is not a valid server contract: {contract.Problems[0].Message}";
            return call;
        }

        if (!contract.InSource && type.ContainingAssembly.GetTypeByMetadataName(contract.OperationsMetadataName) is null)
        {
            call.Problem = $"'{contract.Display}' has no generated {contract.OperationsName}: reference the NwUi.ServerFunctions package from the project that declares it.";
            return call;
        }

        call.Contract = contract;
        if (server)
        {
            var implementation = method.TypeArguments[1];
            call.Implementation = implementation.ToDisplayString(ContractReader.TypeFormat);
            call.ImplementationDisplay = implementation.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        }

#pragma warning disable RSEXPERIMENTAL002
        var interceptable = ctx.SemanticModel.GetInterceptableLocation(invocation, ct);
        if (interceptable is null)
        {
            return null;
        }

        call.Attribute = interceptable.GetInterceptsLocationAttributeSyntax();
#pragma warning restore RSEXPERIMENTAL002
        return call;
    }

    private static void Emit(SourceProductionContext spc, ImmutableArray<Call> all, bool server)
    {
        var valid = new List<Call>();
        foreach (var call in all)
        {
            if (call.Problem is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Descriptors.InvalidRegistration, call.Location, call.Problem));
            }
            else
            {
                valid.Add(call);
            }
        }

        if (server)
        {
            valid = CheckServer(spc, valid);
        }

        if (valid.Count == 0)
        {
            return;
        }

        spc.AddSource(server ? "NetWasm.UI.ServerFunctions.Services.g.cs" : "NetWasm.UI.ServerFunctions.Clients.g.cs", server ? EmitServers(valid) : EmitClients(valid));
    }

    // Every server registration maps its routes into the same app: report a contract registered twice and IDs or routes
    // two contracts share. Calls are ordered by location so the diagnostic lands on the later one.
    private static List<Call> CheckServer(SourceProductionContext spc, List<Call> calls)
    {
        var valid = new List<Call>();
        var contracts = new Dictionary<string, Call>();
        var ids = new Dictionary<string, string>();
        var routes = new Dictionary<string, string>();
        foreach (var call in calls.OrderBy(static c => c.Location.SourceTree?.FilePath, System.StringComparer.Ordinal).ThenBy(static c => c.Location.SourceSpan.Start))
        {
            var contract = call.Contract!;
            if (contracts.TryGetValue(contract.Type, out var first))
            {
                if (first.Implementation != call.Implementation)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(Descriptors.InvalidRegistration, call.Location,
                        $"'{contract.Display}' is already registered with AddServerService; a contract has one implementation."));
                    continue;
                }

                valid.Add(call);
                continue;
            }

            string? clash = null;
            foreach (var op in contract.Operations)
            {
                if (ids.TryGetValue(op.Id, out var other))
                {
                    clash = $"The operation ID '{op.Id}' of '{contract.Display}' is also used by '{other}'.";
                    break;
                }

                if (routes.TryGetValue(op.NormalizedRoute, out other))
                {
                    clash = $"The route '{op.Route}' of '{contract.Display}.{op.Method}' is also used by '{other}'.";
                    break;
                }
            }

            if (clash is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Descriptors.InvalidRegistration, call.Location, clash));
                continue;
            }

            contracts.Add(contract.Type, call);
            foreach (var op in contract.Operations)
            {
                ids[op.Id] = contract.Display;
                routes[op.NormalizedRoute] = contract.Display + "." + op.Method;
            }

            valid.Add(call);
        }

        return valid;
    }

    // Contract project ------------------------------------------------------------------------------------------

    private static string EmitOperations(ContractModel contract)
    {
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n\n");
        var indent = "";
        if (contract.Namespace is not null)
        {
            b.Append("namespace ").Append(contract.Namespace).Append("\n{\n");
            indent = "    ";
        }

        b.Append(indent).Append("/// <summary>The server function operations of <see cref=\"").Append(contract.Type).Append("\"/>.</summary>\n");
        b.Append(indent).Append(contract.Accessibility).Append(" static class ").Append(contract.OperationsName).Append('\n');
        b.Append(indent).Append("{\n");
        foreach (var op in contract.Operations)
        {
            b.Append(indent).Append("    /// <summary>The <c>").Append(op.Id).Append("</c> operation (<c>").Append(op.Method).Append("</c>).</summary>\n");
            b.Append(indent).Append("    public static readonly ").Append(Sf).Append("ServerOperation<").Append(op.ResultType).Append("> ").Append(op.Method)
                .Append(" = new ").Append(Sf).Append("ServerOperation<").Append(op.ResultType).Append(">(\n");
            b.Append(indent).Append("        ").Append(Literal(op.Id)).Append(", ").Append(Literal(op.Route)).Append(", ")
                .Append(op.Transfer ? "true" : "false").Append(", ").Append(Literal(op.Signature)).Append(",\n");
            b.Append(indent).Append("        ");
            if (op.Params.Count == 0)
            {
                b.Append("global::System.Array.Empty<").Append(Sf).Append("ServerParameter>()");
            }
            else
            {
                b.Append("new ").Append(Sf).Append("ServerParameter[]\n");
                b.Append(indent).Append("        {\n");
                foreach (var p in op.Params)
                {
                    b.Append(indent).Append("            new ").Append(Sf).Append("ServerParameter(").Append(Literal(p.Name)).Append(", ")
                        .Append(Sf).Append("ServerParameterType.").Append(p.Kind).Append(", ")
                        .Append(Bool(p.Nullable)).Append(", ").Append(Bool(p.InPath)).Append(", ")
                        .Append(p.Minimum is null ? "null" : p.Minimum + "L").Append(", ")
                        .Append(p.Maximum is null ? "null" : p.Maximum + "L").Append(", ")
                        .Append(p.MinLength).Append(", ").Append(p.MaxLength).Append(", ").Append(Bool(p.Required)).Append("),\n");
                }

                b.Append(indent).Append("        }");
            }

            b.Append(",\n");
            b.Append(indent).Append("        ").Append(contract.JsonContext).Append(".Default, ").Append(Bool(op.ResultNullable)).Append(");\n\n");
        }

        b.Append(indent).Append("}\n");
        if (contract.Namespace is not null)
        {
            b.Append("}\n");
        }

        return b.ToString();
    }

    // Typed query helpers (NwUi.Data): Api.GetForecastQuery(days) reads the operation as a shared, transferred query.
    private static string EmitQueries(ContractModel contract)
    {
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n\n");
        var indent = "";
        if (contract.Namespace is not null)
        {
            b.Append("namespace ").Append(contract.Namespace).Append("\n{\n");
            indent = "    ";
        }

        var names = contract.Operations.Select(static op => QueryName(op.Method)).ToList();
        b.Append(indent).Append("/// <summary>Shared reactive queries over <see cref=\"").Append(contract.Type).Append("\"/> (NwUi.Data).</summary>\n");
        b.Append(indent).Append(contract.Accessibility).Append(" static class ").Append(contract.QueriesName).Append('\n');
        b.Append(indent).Append("{\n");
        for (var i = 0; i < contract.Operations.Count; i++)
        {
            var op = contract.Operations[i];
            var name = names.Count(n => n == names[i]) > 1 ? op.Method : names[i];
            var operation = contract.OperationsType + "." + op.Method;
            var type = op.ResultType;
            var request = Data + "QueryRequest<" + type + ">";
            var query = Data + "Query<" + type + ">";
            var key = "__" + op.Method + "Key";
            var transfer = "__" + op.Method + "Transfer";
            var parameters = string.Join("", op.Params.Select(static p => ", " + p.Type + " " + p.Identifier));
            var arguments = string.Join("", op.Params.Select(static p => ", " + p.Identifier));
            var api = op.Params.Any(static p => p.Identifier == "api") ? "__nwuiApi" : "api";

            b.Append(indent).Append("    private static readonly ").Append(Data).Append("QueryKey ").Append(key).Append(" = ").Append(Data)
                .Append("QueryKey.Create(").Append(operation).Append(".Id);\n");
            if (op.Transfer)
            {
                b.Append(indent).Append("    private static readonly ").Append(Data).Append("QueryTransfer<").Append(type).Append("> ").Append(transfer)
                    .Append(" = new ").Append(Data).Append("QueryTransfer<").Append(type).Append(">(").Append(operation).Append(".Signature, ")
                    .Append(operation).Append(".Serialize, ").Append(operation).Append(".Deserialize);\n");
            }

            b.Append('\n');
            b.Append(indent).Append("    /// <summary>The <c>").Append(op.Id).Append("</c> query request, to compose with <c>Query.Create</c>.</summary>\n");
            b.Append(indent).Append("    public static ").Append(request).Append(' ').Append(name).Append("Request(this ").Append(contract.Type)
                .Append(' ').Append(api).Append(parameters).Append(") =>\n");
            b.Append(indent).Append("        new ").Append(request).Append("(").Append(key);
            foreach (var p in op.Params)
            {
                b.Append(".With(").Append(p.Identifier).Append(')');
            }

            b.Append(", __nwuiCt => ").Append(api).Append('.').Append(op.Method).Append('(').Append(string.Join("", op.Params.Select(static p => p.Identifier + ", "))).Append("__nwuiCt), ").Append(api).Append(", ")
                .Append(op.Transfer ? transfer : "null").Append(");\n\n");

            b.Append(indent).Append("    /// <summary>Reads <c>").Append(op.Id).Append("</c> as a shared query; call it while building a component.</summary>\n");
            b.Append(indent).Append("    public static ").Append(query).Append(' ').Append(name).Append("Query(this ").Append(contract.Type).Append(' ').Append(api)
                .Append(parameters).Append(") =>\n");
            b.Append(indent).Append("        ").Append(Data).Append("Query.Create(").Append(name).Append("Request(").Append(api).Append(arguments).Append("));\n\n");
        }

        b.Length--;
        b.Append(indent).Append("}\n");
        if (contract.Namespace is not null)
        {
            b.Append("}\n");
        }

        return b.ToString();
    }

    private static string QueryName(string method) =>
        method.Length > 5 && method.EndsWith("Async", System.StringComparison.Ordinal) ? method.Substring(0, method.Length - 5) : method;

    // Browser app ------------------------------------------------------------------------------------------------

    private static string EmitClients(List<Call> calls)
    {
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n\nnamespace NetWasm.UI.Generated\n{\n");
        b.Append("    internal static class ServerClientRegistrations\n    {\n");
        var i = 0;
        var proxies = new SortedDictionary<string, ContractModel>(System.StringComparer.Ordinal);
        foreach (var group in calls.GroupBy(static c => c.Contract!.Type).OrderBy(static g => g.Key, System.StringComparer.Ordinal))
        {
            var contract = group.First().Contract!;
            var proxy = "ServerClientProxy_" + Sanitize(contract.Type);
            proxies[proxy] = contract;
            foreach (var attribute in group.Select(static c => c.Attribute!).OrderBy(static a => a, System.StringComparer.Ordinal))
            {
                b.Append("        ").Append(attribute).Append('\n');
            }

            b.Append("        public static global::NetWasm.UI.NetWasmAppServices AddServerClient").Append(i++)
                .Append("(this global::NetWasm.UI.NetWasmAppServices services) =>\n")
                .Append("            ").Append(Sf).Append("ServerClient.Register<").Append(contract.Type).Append(">(services, static client => new ")
                .Append(proxy).Append("(client));\n\n");
        }

        b.Append("    }\n");
        foreach (var pair in proxies)
        {
            b.Append('\n').Append(EmitProxy(pair.Value, pair.Key));
        }

        b.Append("}\n");
        AppendInterceptsLocation(b);
        return b.ToString();
    }

    private static string EmitProxy(ContractModel contract, string proxy)
    {
        var b = new StringBuilder();
        b.Append("    file sealed class ").Append(proxy).Append(" : ").Append(contract.Type).Append("\n    {\n");
        b.Append("        private readonly ").Append(Sf).Append("ServerClient __nwuiClient;\n\n");
        b.Append("        public ").Append(proxy).Append('(').Append(Sf).Append("ServerClient client) => __nwuiClient = client;\n");
        foreach (var op in contract.Operations)
        {
            b.Append('\n');
            b.Append("        public global::System.Threading.Tasks.Task<").Append(op.ResultType).Append("> ").Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n");
            b.Append("        {\n");
            var operation = contract.OperationsType + "." + op.Method;
            var segments = op.Route.Substring(1).Split('/');
            var query = op.Params.Where(static p => !p.InPath).ToList();
            if (query.Count == 0 && !op.Params.Any(static p => p.InPath))
            {
                b.Append("            return __nwuiClient.GetAsync(").Append(operation).Append(", ").Append(Literal(op.Route.Substring(1))).Append(", ").Append(op.Token).Append(");\n");
                b.Append("        }\n");
                continue;
            }

            b.Append("            var __nwuiPath = new global::System.Text.StringBuilder();\n");
            var literal = new StringBuilder();
            for (var s = 0; s < segments.Length; s++)
            {
                if (s > 0)
                {
                    literal.Append('/');
                }

                var segment = segments[s];
                if (segment[0] != '{')
                {
                    literal.Append(segment);
                    continue;
                }

                if (literal.Length > 0)
                {
                    b.Append("            __nwuiPath.Append(").Append(Literal(literal.ToString())).Append(");\n");
                    literal.Clear();
                }

                var p = op.Params.First(x => x.Name == segment.Substring(1, segment.Length - 2));
                b.Append("            __nwuiPath.Append(").Append(Format(p, p.Identifier)).Append(");\n");
            }

            if (literal.Length > 0)
            {
                b.Append("            __nwuiPath.Append(").Append(Literal(literal.ToString())).Append(");\n");
            }

            if (query.Count > 0)
            {
                b.Append("            var __nwuiSeparator = '?';\n");
                foreach (var p in query)
                {
                    var key = Literal(p.Name + "=");
                    if (p.Kind == ParamKind.String || p.Nullable)
                    {
                        var value = p.Kind == ParamKind.String ? p.Identifier : p.Identifier + ".Value";
                        b.Append("            if (").Append(p.Identifier).Append(" is not null)\n            {\n");
                        b.Append("                __nwuiPath.Append(__nwuiSeparator).Append(").Append(key).Append(").Append(").Append(Format(p, value)).Append(");\n");
                        b.Append("                __nwuiSeparator = '&';\n            }\n\n");
                    }
                    else
                    {
                        b.Append("            __nwuiPath.Append(__nwuiSeparator).Append(").Append(key).Append(").Append(").Append(Format(p, p.Identifier)).Append(");\n");
                        b.Append("            __nwuiSeparator = '&';\n");
                    }
                }
            }

            b.Append("            return __nwuiClient.GetAsync(").Append(operation).Append(", __nwuiPath.ToString(), ").Append(op.Token).Append(");\n");
            b.Append("        }\n");
        }

        b.Append("    }\n");
        return b.ToString();
    }

    private static string Format(ParamModel p, string value) => p.Kind switch
    {
        ParamKind.Boolean => "(" + value + " ? \"true\" : \"false\")",
        ParamKind.String => "global::NetWasm.UI.Routing.Url.Encode(" + value + ")",
        _ => value + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)",
    };

    // ASP.NET Core server -----------------------------------------------------------------------------------------

    private static string EmitServers(List<Call> calls)
    {
        var b = new StringBuilder();
        b.Append("// <auto-generated/>\n#nullable enable\n\nnamespace NetWasm.UI.Generated\n{\n");
        b.Append("    internal static class ServerServiceRegistrations\n    {\n");
        var i = 0;
        var guards = new SortedDictionary<string, Call>(System.StringComparer.Ordinal);
        foreach (var group in calls.GroupBy(static c => (c.Contract!.Type, c.Implementation!)).OrderBy(static g => g.Key.Type + "|" + g.Key.Item2, System.StringComparer.Ordinal))
        {
            var call = group.First();
            var contract = call.Contract!;
            var guard = "ServerGuard_" + Sanitize(contract.Type) + "__" + Sanitize(call.Implementation!);
            guards[guard] = call;
            foreach (var attribute in group.Select(static c => c.Attribute!).OrderBy(static a => a, System.StringComparer.Ordinal))
            {
                b.Append("        ").Append(attribute).Append('\n');
            }

            b.Append("        public static ").Append(Di).Append("IServiceCollection AddServerService").Append(i++)
                .Append("(this ").Append(Di).Append("IServiceCollection services, global::System.Action<").Append(Sf).Append("ServerServiceOptions> configure)\n");
            b.Append("        {\n");
            b.Append("            var registration = ").Append(Sf).Append("ServerServices.Register(services, typeof(").Append(contract.Type).Append("), configure,\n");
            b.Append("                new ").Append(Sf).Append("ServerOperation[] { ")
                .Append(string.Join(", ", contract.Operations.Select(op => contract.OperationsType + "." + op.Method))).Append(" },\n");
            b.Append("                ").Append(guard).Append(".Map);\n");
            b.Append("            ").Append(Di).Append("Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<").Append(call.Implementation).Append(">(services);\n");
            b.Append("            ").Append(Di).Append("ServiceCollectionServiceExtensions.AddScoped<").Append(contract.Type).Append(">(services, provider => new ")
                .Append(guard).Append("(").Append(Di).Append("ServiceProviderServiceExtensions.GetRequiredService<").Append(call.Implementation).Append(">(provider), provider, registration));\n");
            b.Append("            return services;\n");
            b.Append("        }\n\n");
        }

        b.Append("    }\n");
        foreach (var pair in guards)
        {
            b.Append('\n').Append(EmitGuard(pair.Value, pair.Key));
        }

        b.Append("}\n");
        AppendInterceptsLocation(b);
        return b.ToString();
    }

    private static string EmitGuard(Call call, string guard)
    {
        var contract = call.Contract!;
        var impl = call.Implementation!;
        var b = new StringBuilder();
        b.Append("    /// <summary>\n");
        b.Append("    /// <see cref=\"").Append(contract.Type).Append("\"/> as components and endpoints see it: authorizes the caller and validates the\n");
        b.Append("    /// arguments before it calls <c>").Append(call.ImplementationDisplay).Append("</c>, and hides its exceptions.\n");
        b.Append("    /// </summary>\n");
        b.Append("    file sealed class ").Append(guard).Append(" : ").Append(contract.Type).Append("\n    {\n");
        b.Append("        private readonly ").Append(impl).Append(" __nwuiImpl;\n");
        b.Append("        private readonly global::System.IServiceProvider __nwuiServices;\n");
        b.Append("        private readonly ").Append(Sf).Append("ServerServiceRegistration __nwuiRegistration;\n\n");
        b.Append("        public ").Append(guard).Append('(').Append(impl).Append(" impl, global::System.IServiceProvider services, ")
            .Append(Sf).Append("ServerServiceRegistration registration)\n        {\n");
        b.Append("            __nwuiImpl = impl;\n            __nwuiServices = services;\n            __nwuiRegistration = registration;\n        }\n");

        foreach (var op in contract.Operations)
        {
            var operation = contract.OperationsType + "." + op.Method;
            var task = "global::System.Threading.Tasks.Task<" + op.ResultType + ">";
            var args = string.Join("", op.Params.Select(static p => p.Identifier + ", ")) + op.Token;
            b.Append('\n');
            b.Append("        public async ").Append(task).Append(' ').Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n        {\n");
            b.Append("            await __nwuiRegistration.AuthorizeAsync(__nwuiServices, ").Append(operation).Append(").ConfigureAwait(false);\n");
            b.Append("            return await Run_").Append(op.Method).Append('(').Append(args).Append(").ConfigureAwait(false);\n        }\n\n");

            b.Append("        public async ").Append(task).Append(" Run_").Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n        {\n");
            for (var i = 0; i < op.Params.Count; i++)
            {
                var p = op.Params[i];
                var validate = p.Kind == ParamKind.String ? !p.Nullable || p.Required || p.MinLength > 0 || p.MaxLength >= 0 : p.HasRange;
                if (validate)
                {
                    b.Append("            ").Append(operation).Append(".Parameters[").Append(i).Append("].Validate(").Append(p.Identifier).Append(");\n");
                }
            }

            b.Append("            try\n            {\n");
            b.Append("                return await __nwuiImpl.").Append(op.Method).Append('(').Append(args).Append(").ConfigureAwait(false);\n");
            b.Append("            }\n");
            b.Append("            catch (global::System.Exception __nwuiException) when (__nwuiRegistration.Hides(__nwuiException, ").Append(op.Token).Append("))\n");
            b.Append("            {\n");
            b.Append("                throw __nwuiRegistration.Fail(__nwuiServices, ").Append(operation).Append(", __nwuiException);\n");
            b.Append("            }\n        }\n");
        }

        b.Append('\n');
        b.Append("        public static void Map(global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, ").Append(Sf).Append("ServerServiceRegistration registration)\n");
        b.Append("        {\n");
        foreach (var op in contract.Operations)
        {
            var operation = contract.OperationsType + "." + op.Method;
            var parsed = new StringBuilder();
            for (var i = 0; i < op.Params.Count; i++)
            {
                var p = op.Params[i];
                parsed.Append("request.").Append(p.Nullable && p.Kind != ParamKind.String ? "Nullable" : "")                .Append(p.Kind).Append('(').Append(i).Append(')');

                                // Run_ validates a non-nullable string, so a missing one is still a 400, not a null in the implementation.
                                parsed.Append(p.Kind == ParamKind.String && !p.Nullable ? "!, " : ", ");
            }

            b.Append("            registration.MapGet(endpoints, ").Append(operation).Append(", static (context, request) =>\n");
            b.Append("                new ").Append(guard).Append('(').Append(Di).Append("ServiceProviderServiceExtensions.GetRequiredService<").Append(impl)
                .Append(">(context.RequestServices), context.RequestServices, request.Registration)\n");
            b.Append("                    .Run_").Append(op.Method).Append('(').Append(parsed).Append("context.RequestAborted));\n");
        }

        b.Append("        }\n    }\n");
        return b.ToString();
    }

    // Shared -----------------------------------------------------------------------------------------------------

    private static string Parameters(OperationModel op) =>
        string.Join("", op.Params.Select(static p => p.Type + " " + p.Identifier + ", ")) + "global::System.Threading.CancellationToken " + op.Token;

    private static void AppendInterceptsLocation(StringBuilder b)
    {
        b.Append("\nnamespace System.Runtime.CompilerServices\n{\n");
        b.Append("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]\n");
        b.Append("    file sealed class InterceptsLocationAttribute : global::System.Attribute\n    {\n");
        b.Append("        public InterceptsLocationAttribute(int version, string data)\n        {\n        }\n    }\n}\n");
    }

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Sanitize(string type)
    {
        var b = new StringBuilder();
        foreach (var c in type.Replace("global::", ""))
        {
            b.Append(char.IsLetterOrDigit(c) ? c : '_');
        }

        return b.ToString();
    }

    private sealed class Call
    {
        public Location Location = Location.None;
        public string? Problem;
        public ContractModel? Contract;
        public string? Implementation;
        public string? ImplementationDisplay;
        public string? Attribute;
    }
}
