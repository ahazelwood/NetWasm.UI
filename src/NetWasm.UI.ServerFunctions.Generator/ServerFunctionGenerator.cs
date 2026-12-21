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
/// Writes Server Functions: next to each <c>IServerContract</c> interface its <c>…Operations</c> metadata; at each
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
        var contracts = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is InterfaceDeclarationSyntax { BaseList: not null },
                static (ctx, ct) => ReadContract(ctx, ct))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!);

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

        // AddServerService (ASP.NET Core) and ServerFunctionHost.Add (wasi:http and other hosts) write the same guards.
        var servers = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => IsCall(node, "AddServerService", 2) || IsCall(node, "Add", 2),
                static (ctx, ct) => Analyze(ctx, ct, server: true))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!);

        context.RegisterSourceOutput(servers.Collect(), static (spc, all) => Emit(spc, all, server: true));
    }

    // An interface that inherits IServerContract, read once: a partial interface is read at its first declaration.
    private static ContractModel? ReadContract(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol((InterfaceDeclarationSyntax)ctx.Node, ct) is not INamedTypeSymbol type || !ContractReader.IsContract(type))
        {
            return null;
        }

        var first = type.DeclaringSyntaxReferences[0];
        return first.SyntaxTree == ctx.Node.SyntaxTree && first.Span == ctx.Node.Span ? ContractReader.Read(type, ct) : null;
    }

    private static bool IsCall(SyntaxNode node, string name, int typeArguments) => node is InvocationExpressionSyntax
    {
        Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax name2 },
    } && name2.Identifier.ValueText == name && name2.TypeArgumentList.Arguments.Count == typeArguments;

    private static Call? Analyze(GeneratorSyntaxContext ctx, CancellationToken ct, bool server)
    {
        var invocation = (InvocationExpressionSyntax)ctx.Node;
        if (Resolve(ctx.SemanticModel, invocation, ct) is not IMethodSymbol method)
        {
            return null;
        }

        var owner = method.ContainingType;
        var host = server && owner is { Name: "ServerFunctionHost" } && owner.ContainingAssembly?.Name == "NetWasm.UI.ServerFunctions.Server";
        var expected = server
            ? host || (owner is { Name: "ServerServiceCollectionExtensions" } && owner.ContainingAssembly?.Name == "NetWasm.UI.ServerFunctions.AspNetCore")
            : owner is { Name: "ServerClientExtensions" } && owner.ContainingNamespace?.ToDisplayString() == "NetWasm.UI.ServerFunctions";
        if (!expected)
        {
            return null;
        }

        var location = ((MemberAccessExpressionSyntax)invocation.Expression).Name.GetLocation();
        var call = new Call { Location = location, Host = host, Factory = host && method.Parameters.Length == 2, Method = host ? "ServerFunctionHost.Add" : method.Name };
        var argument = method.TypeArguments[0];
        if (argument is not INamedTypeSymbol type || !ContractReader.IsContract(type))
        {
            call.Problem = $"'{argument.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}' must be an interface that inherits IServerContract to be registered with {call.Method}<…>().";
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

        ReadOptions(call, invocation, method, ctx.SemanticModel, server, ct);
        if (call.Problem is not null)
        {
            return call;
        }

        // Codecs: the client writes those of its own format; the server those of both (it answers what clients ask for),
        // unless a JSON context in the options replaces them.
        var builder = new DtoBuilder(ctx.SemanticModel.Compilation);
        foreach (var op in contract.Operations)
        {
            ct.ThrowIfCancellationRequested();
            DtoType? dto = null;
            if (!call.JsonContext)
            {
                var result = ((INamedTypeSymbol)type.GetMembers(op.Method).OfType<IMethodSymbol>().First().ReturnType).TypeArguments[0];
                dto = builder.Build(result, "The result of " + contract.Display + "." + op.Method);
                if (dto is null && (!server || call.KnownOptions))
                {
                    call.ProblemDescriptor = Descriptors.UnsupportedType;
                    call.Problem = builder.Problem + " Use a supported type, or a JSON context: UseJson(MyJsonContext.Default), on the client and the server.";
                    return call;
                }
            }

            call.Results.Add(dto);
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

    // Reads the format from the options lambda, which must call one Use… method unconditionally for the generator to know
    // it. The client writes only the chosen format's codecs, so there it is required; the server writes both formats'
    // codecs anyway, and only a literal UseJson(context) lets it skip them.
    private static void ReadOptions(Call call, InvocationExpressionSyntax invocation, IMethodSymbol method, SemanticModel model, bool server, CancellationToken ct)
    {
        call.Configure = server || (method.ReducedFrom ?? method).Parameters.Length == 2;
        if (!call.Configure)
        {
            call.KnownOptions = true;
            return;
        }

        var arguments = invocation.ArgumentList.Arguments;
        var argument = arguments.FirstOrDefault(static a => a.NameColon?.Name.Identifier.ValueText == "configure") ?? arguments.LastOrDefault();
        var options = server ? "ServerServiceOptions" : "ServerClientOptions";
        var use = new List<IMethodSymbol>();
        var known = argument?.Expression is LambdaExpressionSyntax;
        if (argument?.Expression is LambdaExpressionSyntax lambda)
        {
            foreach (var inner in lambda.Body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                // Calls inside a nested lambda (o.Authorize(call => IsAdmin(call))) run later and cannot choose the format.
                if (inner.FirstAncestorOrSelf<AnonymousFunctionExpressionSyntax>() != lambda)
                {
                    continue;
                }

                if (Resolve(model, inner, ct) is not IMethodSymbol m
                    || m.ContainingType is not { } owner || owner.Name != options || owner.ContainingNamespace?.ToDisplayString() != "NetWasm.UI.ServerFunctions")
                {
                    // A helper could choose the format where the generator cannot see it.
                    known = false;
                    continue;
                }

                if (m.Name is "UseJson" or "UseMessagePack")
                {
                    use.Add(m);
                    known &= Unconditional(inner, lambda);
                }
            }
        }

        var help = $"The options of {call.Method} must be a lambda that calls one of UseJson(), UseJson(context) and UseMessagePack() unconditionally: o => o.UseMessagePack().";
        if (use.Count > 1)
        {
            call.ProblemDescriptor = Descriptors.InvalidOptions;
            call.Problem = $"The options of {call.Method} choose a format more than once. " + help;
            return;
        }

        if (!known && !server)
        {
            call.ProblemDescriptor = Descriptors.InvalidOptions;
            call.Problem = "The source generator writes the codecs of the client's format, so it must read the format at compile time. " + help;
            return;
        }

        call.KnownOptions = known;
        if (use.Count == 1)
        {
            call.Format = use[0].Name == "UseMessagePack" ? "MessagePack" : "Json";
            call.JsonContext = known && use[0].Parameters.Length == 1;
        }
    }

    // A JSON context's Default property comes from the System.Text.Json generator, which this generator cannot see, so
    // UseJson(AppJson.Default) (and the registration around it) does not bind: take the candidate with that many arguments.
    private static IMethodSymbol? Resolve(SemanticModel model, InvocationExpressionSyntax invocation, CancellationToken ct)
    {
        var info = model.GetSymbolInfo(invocation, ct);
        if (info.Symbol is IMethodSymbol method)
        {
            return method;
        }

        var count = invocation.ArgumentList.Arguments.Count;
        IMethodSymbol? found = null;
        foreach (var candidate in info.CandidateSymbols)
        {
            if (candidate is IMethodSymbol m && m.Parameters.Length == count)
            {
                if (found is not null)
                {
                    return null;
                }

                found = m;
            }
        }

        return found;
    }

    private static bool Unconditional(SyntaxNode node, SyntaxNode lambda)
    {
        for (var n = node.Parent; n is not null && n != lambda; n = n.Parent)
        {
            if (n is not (MemberAccessExpressionSyntax or InvocationExpressionSyntax or ExpressionStatementSyntax or BlockSyntax or ParenthesizedExpressionSyntax))
            {
                return false;
            }
        }

        return true;
    }

    private static void Emit(SourceProductionContext spc, ImmutableArray<Call> all, bool server)
    {
        var valid = new List<Call>();
        foreach (var call in all)
        {
            if (call.Problem is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(call.ProblemDescriptor, call.Location, call.Problem));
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

    // Every AddServerService registration maps its routes into the same app: report a contract registered twice and IDs or
    // routes two contracts share. Calls are ordered by location so the diagnostic lands on the later one. A
    // ServerFunctionHost is an instance (an app may have several), so its registrations are checked when they run.
    private static List<Call> CheckServer(SourceProductionContext spc, List<Call> calls)
    {
        var valid = calls.Where(static c => c.Host).ToList();
        var contracts = new Dictionary<string, Call>();
        var ids = new Dictionary<string, string>();
        var routes = new Dictionary<string, string>();
        foreach (var call in calls.Where(static c => !c.Host).OrderBy(static c => c.Location.SourceTree?.FilePath, System.StringComparer.Ordinal).ThenBy(static c => c.Location.SourceSpan.Start))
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
            b.Append(indent).Append("        ").Append(Bool(op.ResultNullable)).Append(");\n\n");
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
                b.Append(indent).Append("    private static __NwuiTransferSlot<").Append(type).Append(">? ").Append(transfer).Append(";\n");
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
                .Append(op.Transfer ? "__NwuiTransfer(" + api + ", " + operation + ", ref " + transfer + ")" : "null").Append(");\n\n");

            b.Append(indent).Append("    /// <summary>Reads <c>").Append(op.Id).Append("</c> as a shared query; call it while building a component.</summary>\n");
            b.Append(indent).Append("    public static ").Append(query).Append(' ').Append(name).Append("Query(this ").Append(contract.Type).Append(' ').Append(api)
                .Append(parameters).Append(") =>\n");
            b.Append(indent).Append("        ").Append(Data).Append("Query.Create(").Append(name).Append("Request(").Append(api).Append(arguments).Append("));\n\n");
        }

        if (contract.Operations.Any(static op => op.Transfer))
        {
            // The transfer state is written with the codec of the api it reads through (the server guard's or the browser
            // proxy's), so both sides agree on the format; a fake api transfers nothing. Rebuilt if the codec changes.
            b.Append(indent).Append("    private sealed class __NwuiTransferSlot<T>\n");
            b.Append(indent).Append("    {\n");
            b.Append(indent).Append("        public __NwuiTransferSlot(").Append(Sf).Append("ServerCodec<T> codec, ").Append(Data).Append("QueryTransfer<T> transfer)\n");
            b.Append(indent).Append("        {\n");
            b.Append(indent).Append("            Codec = codec;\n");
            b.Append(indent).Append("            Transfer = transfer;\n");
            b.Append(indent).Append("        }\n\n");
            b.Append(indent).Append("        public ").Append(Sf).Append("ServerCodec<T> Codec { get; }\n\n");
            b.Append(indent).Append("        public ").Append(Data).Append("QueryTransfer<T> Transfer { get; }\n");
            b.Append(indent).Append("    }\n\n");
            b.Append(indent).Append("    private static ").Append(Data).Append("QueryTransfer<T>? __NwuiTransfer<T>(object api, ").Append(Sf)
                .Append("ServerOperation<T> operation, ref __NwuiTransferSlot<T>? slot)\n");
            b.Append(indent).Append("    {\n");
            b.Append(indent).Append("        if (api is not ").Append(Sf).Append("IServerCodecSource source || source.GetCodec(operation) is not { } codec)\n");
            b.Append(indent).Append("        {\n");
            b.Append(indent).Append("            return null;\n");
            b.Append(indent).Append("        }\n\n");
            b.Append(indent).Append("        var current = slot;\n");
            b.Append(indent).Append("        if (current is null || !ReferenceEquals(current.Codec, codec))\n");
            b.Append(indent).Append("        {\n");
            b.Append(indent).Append("            current = new __NwuiTransferSlot<T>(codec, new ").Append(Data)
                .Append("QueryTransfer<T>(codec.TransferVersion(operation), codec.ToTransfer, codec.FromTransfer));\n");
            b.Append(indent).Append("            slot = current;\n");
            b.Append(indent).Append("        }\n\n");
            b.Append(indent).Append("        return current.Transfer;\n");
            b.Append(indent).Append("    }\n\n");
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
        var codecs = new CodecWriter();
        b.Append("// <auto-generated/>\n#nullable enable\n\nnamespace NetWasm.UI.Generated\n{\n");
        b.Append("    internal static class ServerClientRegistrations\n    {\n");
        var i = 0;
        var proxies = new SortedDictionary<string, ContractModel>(System.StringComparer.Ordinal);
        var groups = calls
            .GroupBy(static c => (c.Contract!.Type, c.Configure, c.Format, c.JsonContext))
            .OrderBy(static g => g.Key.Type + "|" + g.Key.Configure + "|" + g.Key.Format + "|" + g.Key.JsonContext, System.StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var call = group.First();
            var contract = call.Contract!;
            var proxy = "ServerClientProxy_" + Sanitize(contract.Type);
            proxies[proxy] = contract;
            foreach (var attribute in group.Select(static c => c.Attribute!).OrderBy(static a => a, System.StringComparer.Ordinal))
            {
                b.Append("        ").Append(attribute).Append('\n');
            }

            b.Append("        public static global::NetWasm.UI.NetWasmAppServices AddServerClient").Append(i++)
                .Append("(this global::NetWasm.UI.NetWasmAppServices services");
            if (call.Configure)
            {
                b.Append(", global::System.Action<").Append(Sf).Append("ServerClientOptions> configure");
            }

            b.Append(")\n        {\n");
            if (call.Configure)
            {
                b.Append("            var options = ").Append(Sf).Append("ServerClientOptions.Create(configure, ").Append(Sf).Append("ServerFormat.")
                    .Append(call.Format).Append(", ").Append(Bool(call.JsonContext)).Append(");\n");
            }

            var arguments = new StringBuilder();
            for (var o = 0; o < contract.Operations.Count; o++)
            {
                var op = contract.Operations[o];
                if (call.JsonContext)
                {
                    b.Append("            var codec").Append(o).Append(" = ").Append(Sf).Append("ServerCodec.Json<").Append(op.ResultType).Append(">(options.JsonContext!);\n");
                    arguments.Append(", codec").Append(o);
                }
                else
                {
                    arguments.Append(", ").Append(codecs.Codec(op.ResultType, call.Results[o]!, call.Format == "MessagePack"));
                }
            }

            b.Append("            return ").Append(Sf).Append("ServerClient.Register<").Append(contract.Type).Append(">(services, ")
                .Append(call.JsonContext ? "" : "static ").Append("client => new ").Append(proxy).Append("(client").Append(arguments).Append("));\n");
            b.Append("        }\n\n");
        }

        b.Append("    }\n");
        foreach (var pair in proxies)
        {
            b.Append('\n').Append(EmitProxy(pair.Value, pair.Key));
        }

        codecs.Write(b);
        b.Append("}\n");
        AppendInterceptsLocation(b);
        return b.ToString();
    }

    private static string EmitProxy(ContractModel contract, string proxy)
    {
        var b = new StringBuilder();
        b.Append("    file sealed class ").Append(proxy).Append(" : ").Append(contract.Type).Append(", ").Append(Sf).Append("IServerCodecSource\n    {\n");
        b.Append("        private readonly ").Append(Sf).Append("ServerClient __nwuiClient;\n");
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            b.Append("        private readonly ").Append(Sf).Append("ServerCodec<").Append(contract.Operations[o].ResultType).Append("> __nwuiCodec").Append(o).Append(";\n");
        }

        b.Append("\n        public ").Append(proxy).Append('(').Append(Sf).Append("ServerClient client");
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            b.Append(", ").Append(Sf).Append("ServerCodec<").Append(contract.Operations[o].ResultType).Append("> codec").Append(o);
        }

        b.Append(")\n        {\n            __nwuiClient = client;\n");
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            b.Append("            __nwuiCodec").Append(o).Append(" = codec").Append(o).Append(";\n");
        }

        b.Append("        }\n\n");
        AppendCodecSource(b, contract, o => "__nwuiCodec" + o);
        for (var index = 0; index < contract.Operations.Count; index++)
        {
            var op = contract.Operations[index];
            var codec = "__nwuiCodec" + index;
            b.Append('\n');
            b.Append("        public global::System.Threading.Tasks.Task<").Append(op.ResultType).Append("> ").Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n");
            b.Append("        {\n");
            var operation = contract.OperationsType + "." + op.Method;
            var segments = op.Route.Substring(1).Split('/');
            var query = op.Params.Where(static p => !p.InPath).ToList();
            if (query.Count == 0 && !op.Params.Any(static p => p.InPath))
            {
                b.Append("            return __nwuiClient.GetAsync(").Append(operation).Append(", ").Append(codec).Append(", ").Append(Literal(op.Route.Substring(1))).Append(", ").Append(op.Token).Append(");\n");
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

            b.Append("            return __nwuiClient.GetAsync(").Append(operation).Append(", ").Append(codec).Append(", __nwuiPath.ToString(), ").Append(op.Token).Append(");\n");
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

    private static void AppendCodecSource(StringBuilder b, ContractModel contract, System.Func<int, string> codec)
    {
        b.Append("        ").Append(Sf).Append("ServerCodec<TResult>? ").Append(Sf).Append("IServerCodecSource.GetCodec<TResult>(")
            .Append(Sf).Append("ServerOperation<TResult> operation)\n        {\n");
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            b.Append("            if ((object)operation == ").Append(contract.OperationsType).Append('.').Append(contract.Operations[o].Method).Append(")\n");
            b.Append("            {\n                return (").Append(Sf).Append("ServerCodec<TResult>)(object)").Append(codec(o)).Append(";\n            }\n\n");
        }

        b.Append("            return null;\n        }\n");
    }

    // Servers (ASP.NET Core and ServerFunctionHost) --------------------------------------------------------------

    private static string EmitServers(List<Call> calls)
    {
        var b = new StringBuilder();
        var codecs = new CodecWriter();
        b.Append("// <auto-generated/>\n#nullable enable\n\nnamespace NetWasm.UI.Generated\n{\n");
        b.Append("    internal static class ServerServiceRegistrations\n    {\n");
        var i = 0;
        var guards = new SortedDictionary<string, Call>(System.StringComparer.Ordinal);
        var groups = calls
            .GroupBy(static c => (c.Contract!.Type, c.Implementation!, Shape: string.Concat(c.Results.Select(static r => r is null ? '0' : '1')), c.Host, c.Factory))
            .OrderBy(static g => g.Key.Type + "|" + g.Key.Item2 + "|" + g.Key.Shape + "|" + g.Key.Host + "|" + g.Key.Factory, System.StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var call = group.First();
            var contract = call.Contract!;
            var impl = call.Implementation!;
            var guard = "ServerGuard_" + Sanitize(contract.Type) + "__" + Sanitize(impl);
            guards[guard] = call;
            foreach (var attribute in group.Select(static c => c.Attribute!).OrderBy(static a => a, System.StringComparer.Ordinal))
            {
                b.Append("        ").Append(attribute).Append('\n');
            }

            var operations = "new " + Sf + "ServerOperation[] { " + string.Join(", ", contract.Operations.Select(op => contract.OperationsType + "." + op.Method)) + " }";
            if (call.Host)
            {
                b.Append("        public static ").Append(Sf).Append("ServerFunctionHost Add").Append(i++).Append("(this ").Append(Sf).Append("ServerFunctionHost host, ");
                if (call.Factory)
                {
                    b.Append("global::System.Func<").Append(impl).Append("> factory, ");
                }

                b.Append("global::System.Action<").Append(Sf).Append("ServerServiceOptions> configure)\n        {\n");
                b.Append("            var registration = host.Register(typeof(").Append(contract.Type).Append("), configure, ").Append(operations).Append(",\n");
                b.Append("                ").Append(call.Factory ? "(r, origin) => new " + guard + "(factory(), r, origin)" : "static (r, origin) => new " + guard + "(new " + impl + "(), r, origin)").Append(",\n");
                b.Append("                static (services, create) => services.AddLazy<").Append(contract.Type).Append(">(() => (").Append(contract.Type).Append(")create()));\n");
            }
            else
            {
                b.Append("        public static ").Append(Di).Append("IServiceCollection AddServerService").Append(i++)
                    .Append("(this ").Append(Di).Append("IServiceCollection services, global::System.Action<").Append(Sf).Append("ServerServiceOptions> configure)\n");
                b.Append("        {\n");
                b.Append("            var registration = ").Append(Sf).Append("ServerServices.Register(services, typeof(").Append(contract.Type).Append("), configure, ").Append(operations).Append(",\n");
                b.Append("                static (r, origin) => new ").Append(guard).Append('(').Append(Di).Append("ServiceProviderServiceExtensions.GetRequiredService<").Append(impl)
                    .Append(">(origin.Services!), r, origin));\n");
            }

            for (var o = 0; o < contract.Operations.Count; o++)
            {
                var op = contract.Operations[o];
                var result = call.Results[o];
                b.Append("            registration.AddOperation(").Append(contract.OperationsType).Append('.').Append(op.Method).Append(", ");
                if (result is null)
                {
                    b.Append("null, null, ");
                }
                else
                {
                    b.Append(codecs.Codec(op.ResultType, result, messagePack: false)).Append(", ")
                        .Append(codecs.Codec(op.ResultType, result, messagePack: true)).Append(", ");
                }

                var parsed = new StringBuilder();
                for (var p = 0; p < op.Params.Count; p++)
                {
                    var param = op.Params[p];
                    parsed.Append("request.").Append(param.Nullable && param.Kind != ParamKind.String ? "Nullable" : "").Append(param.Kind).Append('(').Append(p).Append(')');

                    // Run_ validates a non-nullable string, so a missing one is still a 400, not a null in the implementation.
                    parsed.Append(param.Kind == ParamKind.String && !param.Nullable ? "!, " : ", ");
                }

                b.Append("static (guard, request) =>\n                ((").Append(guard).Append(")guard).Run_").Append(op.Method).Append("(request.Call, ")
                    .Append(parsed).Append("request.Call.CancellationToken));\n");
            }

            if (call.Host)
            {
                b.Append("            return host;\n");
            }
            else
            {
                b.Append("            ").Append(Di).Append("Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<").Append(impl).Append(">(services);\n");
                b.Append("            ").Append(Di).Append("ServiceCollectionServiceExtensions.AddScoped<").Append(contract.Type).Append(">(services, provider => new ")
                    .Append(guard).Append('(').Append(Di).Append("ServiceProviderServiceExtensions.GetRequiredService<").Append(impl).Append(">(provider), registration, ")
                    .Append(Sf).Append("ServerServices.Origin(provider)));\n");
                b.Append("            return services;\n");
            }

            b.Append("        }\n\n");
        }

        b.Append("    }\n");
        foreach (var pair in guards)
        {
            b.Append('\n').Append(EmitGuard(pair.Value, pair.Key));
        }

        codecs.Write(b);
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
        b.Append("    /// <see cref=\"").Append(contract.Type).Append("\"/> as components and endpoints see it: authorizes the caller, validates the\n");
        b.Append("    /// arguments and runs the server filters around <c>").Append(call.ImplementationDisplay).Append("</c>, and hides its exceptions.\n");
        b.Append("    /// </summary>\n");
        b.Append("    file sealed class ").Append(guard).Append(" : ").Append(contract.Type).Append(", ").Append(Sf).Append("IServerCodecSource\n    {\n");
        b.Append("        private readonly ").Append(impl).Append(" __nwuiImpl;\n");
        b.Append("        private readonly ").Append(Sf).Append("ServerServiceRegistration __nwuiRegistration;\n");
        b.Append("        private readonly ").Append(Sf).Append("ServerCallOrigin __nwuiOrigin;\n\n");
        b.Append("        public ").Append(guard).Append('(').Append(impl).Append(" impl, ").Append(Sf).Append("ServerServiceRegistration registration, ")
            .Append(Sf).Append("ServerCallOrigin origin)\n        {\n");
        b.Append("            __nwuiImpl = impl;\n            __nwuiRegistration = registration;\n            __nwuiOrigin = origin;\n        }\n\n");
        b.Append("        ").Append(Sf).Append("ServerCodec<TResult>? ").Append(Sf).Append("IServerCodecSource.GetCodec<TResult>(")
            .Append(Sf).Append("ServerOperation<TResult> operation) =>\n");
        b.Append("            __nwuiRegistration.TransferCodec(operation);\n");

        foreach (var op in contract.Operations)
        {
            var operation = contract.OperationsType + "." + op.Method;
            var task = "global::System.Threading.Tasks.Task<" + op.ResultType + ">";
            var args = string.Join("", op.Params.Select(static p => p.Identifier + ", ")) + op.Token;
            var callParameter = Sf + "ServerCallContext __nwuiCall, ";
            b.Append('\n');
            b.Append("        public async ").Append(task).Append(' ').Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n        {\n");
            b.Append("            var __nwuiCall = __nwuiRegistration.Begin(__nwuiOrigin, ").Append(operation).Append(", ").Append(op.Token).Append(");\n");
            b.Append("            await __nwuiRegistration.AuthorizeAsync(__nwuiCall).ConfigureAwait(false);\n");
            b.Append("            return await Run_").Append(op.Method).Append("(__nwuiCall, ").Append(args).Append(").ConfigureAwait(false);\n        }\n\n");

            b.Append("        public async ").Append(task).Append(" Run_").Append(op.Method).Append('(').Append(callParameter).Append(Parameters(op)).Append(")\n        {\n");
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
            b.Append("                return __nwuiRegistration.HasFilters\n");
            b.Append("                    ? await Filter_").Append(op.Method).Append("(__nwuiCall, ").Append(args).Append(").ConfigureAwait(false)\n");
            b.Append("                    : await __nwuiImpl.").Append(op.Method).Append('(').Append(args).Append(").ConfigureAwait(false);\n");
            b.Append("            }\n");
            b.Append("            catch (global::System.Exception __nwuiException) when (__nwuiRegistration.Hides(__nwuiException, ").Append(op.Token).Append("))\n");
            b.Append("            {\n");
            b.Append("                throw __nwuiRegistration.Fail(__nwuiCall, __nwuiException);\n");
            b.Append("            }\n        }\n\n");

            // A separate method, so the closure is allocated only when there are filters.
            b.Append("        private ").Append(task).Append(" Filter_").Append(op.Method).Append('(').Append(callParameter).Append(Parameters(op)).Append(") =>\n");
            b.Append("            __nwuiRegistration.FilterAsync(__nwuiCall, () => __nwuiImpl.").Append(op.Method).Append('(').Append(args).Append("));\n");
        }

        b.Append("    }\n");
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
        public DiagnosticDescriptor ProblemDescriptor = Descriptors.InvalidRegistration;
        public string? Problem;
        public ContractModel? Contract;
        public string? Implementation;
        public string? ImplementationDisplay;
        public string? Attribute;

        /// <summary>The registration method, for messages: AddServerClient, AddServerService or ServerFunctionHost.Add.</summary>
        public string Method = "";

        /// <summary>Whether the call is <c>ServerFunctionHost.Add</c> rather than <c>AddServerService</c>.</summary>
        public bool Host;

        /// <summary>Whether a <c>ServerFunctionHost.Add</c> call passes a factory for the implementation.</summary>
        public bool Factory;

        /// <summary>Whether the call passes options (a client may not).</summary>
        public bool Configure;

        /// <summary>Whether the generator could read the format from the options.</summary>
        public bool KnownOptions;
        public string Format = "Json";
        public bool JsonContext;

        /// <summary>The result of each operation, or <c>null</c> where a JSON context replaces the codecs.</summary>
        public List<DtoType?> Results = new();
    }
}
