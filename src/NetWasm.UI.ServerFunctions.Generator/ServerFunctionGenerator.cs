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
    private const string PushFilterType = "NetWasm.UI.ServerFunctions.Realtime.ServerInvalidation";
    private const string BroadcastsType = "Microsoft.Extensions.DependencyInjection.ServerInvalidationServiceCollectionExtensions";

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
        call.WithData = !server && ctx.SemanticModel.Compilation.GetTypeByMetadataName(QueryRequestType) is not null;
        call.WithPush = call.WithData && ctx.SemanticModel.Compilation.GetTypeByMetadataName(PushFilterType) is not null;
        call.WithBroadcasts = server && ctx.SemanticModel.Compilation.GetTypeByMetadataName(BroadcastsType) is not null;
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            var op = contract.Operations[o];
            ct.ThrowIfCancellationRequested();
            DtoType? dto = null;
            if (!op.Void && !call.JsonContext)
            {
                dto = builder.Build(op.ResultSymbol!, "The result of " + contract.Display + "." + op.Method);
                if (dto is null && (!server || call.KnownOptions))
                {
                    call.ProblemDescriptor = Descriptors.UnsupportedType;
                    call.Problem = builder.Problem + " Use a supported type, or a JSON context: UseJson(MyJsonContext.Default), on the client and the server.";
                    return call;
                }
            }

            call.Results.Add(dto);

            // A command's body is its arguments: a generated class with one field per argument, so the codecs write a
            // JSON object keyed by parameter name and a positional MessagePack array, with no wrapper DTO in the contract.
            DtoType? args = null;
            if (op.HasBody)
            {
                args = new DtoType { Kind = DtoKind.Object, Reference = true, Type = ArgsType(contract, op) };
                foreach (var p in op.Params.Where(static p => p.InBody))
                {
                    var member = builder.Build(p.Symbol!, "The argument '" + p.Name + "' of " + contract.Display + "." + op.Method);
                    if (member is null)
                    {
                        call.ProblemDescriptor = Descriptors.UnsupportedType;
                        call.Problem = builder.Problem + " Use a supported type: arguments are sent with the generated codecs.";
                        return call;
                    }

                    args.Members.Add(new DtoMember { Name = p.Identifier, JsonName = p.Name, Type = member, Read = MemberRead.Setter });
                }
            }

            call.Args.Add(args);
            if (!server)
            {
                continue;
            }

            // The server builds flattened objects from the query string the way its codecs would build them.
            for (var i = 0; i < op.Params.Count; i++)
            {
                var p = op.Params[i];
                if (p.Fields is null)
                {
                    continue;
                }

                var flat = builder.Build(p.Symbol!, "The argument '" + p.Name + "' of " + contract.Display + "." + op.Method);
                if (flat is { Kind: DtoKind.Nullable })
                {
                    flat = flat.Element;
                }

                if (flat is not { Kind: DtoKind.Object })
                {
                    call.ProblemDescriptor = Descriptors.UnsupportedType;
                    call.Problem = (builder.Problem ?? "The argument '" + p.Name + "' of " + contract.Display + "." + op.Method + " is not an object.") + " Use a plain type with scalar properties.";
                    return call;
                }

                call.Flat[o + "|" + i] = flat;
            }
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

        // For NWUI212: a Public query needs AllowAnonymous(); opaque when a helper or a non-lambda could set access.
        var anonymous = false;
        var restricted = false;
        var opaque = !known;
        if (argument?.Expression is LambdaExpressionSyntax lambda)
        {
            var parameters = lambda switch
            {
                SimpleLambdaExpressionSyntax simple => new[] { simple.Parameter.Identifier.ValueText },
                ParenthesizedLambdaExpressionSyntax list => list.ParameterList.Parameters.Select(static p => p.Identifier.ValueText).ToArray(),
                _ => System.Array.Empty<string>(),
            };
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
                    // A helper given the options (Configure(o), o.MyDefaults()) could choose the format where the generator
                    // cannot see it; one that never sees them (o.AddFilter(CreateFilter())) cannot.
                    if (inner.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(id => parameters.Contains(id.Identifier.ValueText)))
                    {
                        known = false;
                        opaque = true;
                    }

                    continue;
                }

                if (m.Name == "AllowAnonymous")
                {
                    anonymous |= Unconditional(inner, lambda);
                }
                else if (m.Name is "RequireAuthorization" or "Authorize")
                {
                    restricted = true;
                }

                if (m.Name is "UseJson" or "UseMessagePack")
                {
                    use.Add(m);
                    known &= Unconditional(inner, lambda);
                }
            }
        }

        var help = $"The options of {call.Method} must be a lambda that calls one of UseJson(), UseJson(context) and UseMessagePack() unconditionally: o => o.UseMessagePack().";
        if (server && (restricted || (!opaque && !anonymous))
            && call.Contract!.Operations.FirstOrDefault(static op => op.HttpCache == 2) is { } shared)
        {
            call.ProblemDescriptor = Descriptors.InvalidCaching;
            call.Problem = $"'{call.Contract.Display}.{shared.Method}' sets HttpCache = HttpCacheMode.Public, but {call.Method} does not allow anonymous callers: a shared cache (a CDN or proxy) would serve one user's response to others. "
                + "Use HttpCacheMode.Private for data that depends on the user, or call o.AllowAnonymous() if the data is the same for everyone.";
            return;
        }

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
    internal static IMethodSymbol? Resolve(SemanticModel model, InvocationExpressionSyntax invocation, CancellationToken ct)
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

    internal static bool Unconditional(SyntaxNode node, SyntaxNode lambda)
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

                if (routes.TryGetValue(op.Http + " " + op.NormalizedRoute, out other))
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
                routes[op.Http + " " + op.NormalizedRoute] = contract.Display + "." + op.Method;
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
            b.Append(indent).Append("    public static readonly ").Append(Sf).Append("ServerOperation<").Append(OperationType(op)).Append("> ").Append(op.Method)
                .Append(" = new ").Append(Sf).Append("ServerOperation<").Append(OperationType(op)).Append(">(\n");
            b.Append(indent).Append("        ").Append(Literal(op.Id)).Append(", ").Append(Literal(op.Route)).Append(", ")
                .Append(Sf).Append("ServerMethod.").Append(op.Http).Append(", ").Append(Literal(op.Signature)).Append(",\n");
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
                        .Append(p.MinLength).Append(", ").Append(p.MaxLength).Append(", ").Append(Bool(p.Required)).Append(", ")
                        .Append(Bool(p.InBody)).Append("),\n");
                }

                b.Append(indent).Append("        }");
            }

            // Only what differs from the default: a property that is left out costs the browser nothing.
            var properties = new List<string>();
            if (op.Idempotent)
            {
                properties.Add("Idempotent = true");
            }

            if (op.Transfer)
            {
                properties.Add("Transfer = true");
            }

            if (op.Stream)
            {
                properties.Add("IsStream = true");
            }

            if (op.ResultNullable)
            {
                properties.Add("ResultNullable = true");
            }

            if (op.Retries >= 0)
            {
                properties.Add("Retries = " + op.Retries);
            }

            if (op.Invalidates.Count > 0)
            {
                properties.Add("Invalidates = new string[] { " + string.Join(", ", op.Invalidates.Select(Literal)) + " }");
            }

            b.Append(')');
            if (properties.Count > 0)
            {
                b.Append(" { ").Append(string.Join(", ", properties)).Append(" }");
            }

            b.Append(";\n\n");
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
        b.Append(indent).Append("/// <summary>Shared reactive queries and commands over <see cref=\"").Append(contract.Type).Append("\"/> (NwUi.Data).</summary>\n");
        b.Append(indent).Append(contract.Accessibility).Append(" static class ").Append(contract.QueriesName).Append('\n');
        b.Append(indent).Append("{\n");
        for (var i = 0; i < contract.Operations.Count; i++)
        {
            var op = contract.Operations[i];
            var name = names.Count(n => n == names[i]) > 1 ? op.Method : names[i];
            var api = op.Params.Any(static p => p.Identifier == "api") ? "__nwuiApi" : "api";
            if (op.Stream)
            {
                // A stream is read with await foreach, not kept as a query.
                continue;
            }

            if (op.IsQuery)
            {
                EmitQuery(b, indent, contract, op, name, api);
            }
            else
            {
                EmitCommand(b, indent, contract, op, name, api);
            }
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

    private static void EmitQuery(StringBuilder b, string indent, ContractModel contract, OperationModel op, string name, string api)
    {
        var operation = contract.OperationsType + "." + op.Method;
        var type = op.ResultType;
        var request = Data + "QueryRequest<" + type + ">";
        var query = Data + "Query<" + type + ">";
        var key = "__" + op.Method + "Key";
        var transfer = "__" + op.Method + "Transfer";
        var parameters = string.Join("", op.Params.Select(static p => ", " + p.Type + " " + p.Identifier));
        var arguments = string.Join("", op.Params.Select(static p => ", " + p.Identifier));

        b.Append(indent).Append("    private static readonly ").Append(Data).Append("QueryKey ").Append(key).Append(" = ").Append(Data)
            .Append("QueryKey.Create(").Append(operation).Append(".Id);\n");
        if (op.Transfer)
        {
            b.Append(indent).Append("    private static __NwuiTransferSlot<").Append(type).Append(">? ").Append(transfer).Append(";\n");
        }

        var cache = "__" + op.Method + "Cache";
        if (op.StaleTime > 0 || op.CacheTime > 0)
        {
            // new TimeSpan(ticks), not FromSeconds: one constructor call, no double math.
            b.Append(indent).Append("    private static readonly ").Append(Data).Append("QueryCache ").Append(cache).Append(" = new() { StaleTime = new global::System.TimeSpan(")
                .Append(op.StaleTime * 10_000_000L).Append("L), CacheTime = new global::System.TimeSpan(").Append(op.CacheTime * 10_000_000L).Append("L) };\n");
        }

        b.Append('\n');
        b.Append(indent).Append("    /// <summary>The <c>").Append(op.Id).Append("</c> query request, to compose with <c>Query.Create</c>.</summary>\n");
        b.Append(indent).Append("    public static ").Append(request).Append(' ').Append(name).Append("Request(this ").Append(contract.Type)
            .Append(' ').Append(api).Append(parameters).Append(") =>\n");
        b.Append(indent).Append("        new ").Append(request).Append("(").Append(key);
        AppendKeyArguments(b, op);

        b.Append(", __nwuiCt => ").Append(api).Append('.').Append(op.Method).Append('(').Append(string.Join("", op.Params.Select(static p => p.Identifier + ", ")))
            .Append("__nwuiCt)").Append(op.Return == ReturnKind.ValueTaskOf ? ".AsTask()" : "").Append(")\n");
        b.Append(indent).Append("        {\n");
        b.Append(indent).Append("            Source = ").Append(api).Append(",\n");
        if (op.Transfer)
        {
            b.Append(indent).Append("            Transfer = __NwuiTransfer(").Append(api).Append(", ").Append(operation).Append(", ref ").Append(transfer).Append("),\n");
        }

        if (op.StaleTime > 0 || op.CacheTime > 0)
        {
            b.Append(indent).Append("            Cache = ").Append(cache).Append(",\n");
        }

        b.Append(indent).Append("        };\n\n");

        // The key alone, for code without the api (a server pushing an invalidation, a test): equal to the request's.
        b.Append(indent).Append("    /// <summary>The <c>").Append(op.Id).Append("</c> query key for these arguments, as <c>").Append(name)
            .Append("Request</c> builds it: for <c>QueryClient.Invalidate</c> or <c>IServerInvalidator.InvalidateAsync</c>.</summary>\n");
        b.Append(indent).Append("    public static ").Append(Data).Append("QueryKey ").Append(name).Append("Key(")
            .Append(string.Join(", ", op.Params.Select(static p => p.Type + " " + p.Identifier))).Append(") =>\n");
        b.Append(indent).Append("        ").Append(key);
        AppendKeyArguments(b, op);
        b.Append(";\n\n");

        b.Append(indent).Append("    /// <summary>Reads <c>").Append(op.Id).Append("</c> as a shared query; call it while building a component.</summary>\n");
        b.Append(indent).Append("    public static ").Append(query).Append(' ').Append(name).Append("Query(this ").Append(contract.Type).Append(' ').Append(api)
            .Append(parameters).Append(") =>\n");
        b.Append(indent).Append("        ").Append(Data).Append("Query.Create(").Append(name).Append("Request(").Append(api).Append(arguments).Append("));\n\n");
    }

    // api.CreateCommand(): the operation as a Command (pending, error and result state); several arguments are a tuple.
    private static void EmitCommand(StringBuilder b, string indent, ContractModel contract, OperationModel op, string name, string api)
    {
        var result = op.ResultType;
        string command;
        string lambda;
        string call;
        if (op.Params.Count == 0)
        {
            command = Data + "Command<" + result + ">";
            lambda = "__nwuiCt";
            call = api + "." + op.Method + "(__nwuiCt)";
        }
        else if (op.Params.Count == 1)
        {
            command = Data + "Command<" + op.Params[0].Type + ", " + result + ">";
            lambda = "(__nwuiArgs, __nwuiCt)";
            call = api + "." + op.Method + "(__nwuiArgs, __nwuiCt)";
        }
        else
        {
            var tuple = "(" + string.Join(", ", op.Params.Select(static p => p.Type + " " + p.Identifier)) + ")";
            command = Data + "Command<" + tuple + ", " + result + ">";
            lambda = "(__nwuiArgs, __nwuiCt)";
            call = api + "." + op.Method + "(" + string.Join("", op.Params.Select(static p => "__nwuiArgs." + p.Identifier + ", ")) + "__nwuiCt)";
        }

        b.Append(indent).Append("    /// <summary>The <c>").Append(op.Id).Append("</c> command, with its pending, error and result state.</summary>\n");
        b.Append(indent).Append("    public static ").Append(command).Append(' ').Append(name).Append("Command(this ").Append(contract.Type).Append(' ').Append(api)
            .Append(") =>\n");
        b.Append(indent).Append("        new ").Append(command).Append('(');
        switch (op.Return)
        {
            case ReturnKind.TaskOf:
                b.Append(lambda).Append(" => ").Append(call);
                break;
            case ReturnKind.ValueTaskOf:
                b.Append(lambda).Append(" => ").Append(call).Append(".AsTask()");
                break;
            default:
                b.Append("async ").Append(lambda).Append(" =>\n");
                b.Append(indent).Append("        {\n");
                b.Append(indent).Append("            await ").Append(call).Append(".ConfigureAwait(true);\n");
                b.Append(indent).Append("            return default;\n");
                b.Append(indent).Append("        }");
                break;
        }

        b.Append(");\n\n");
    }

    // The key arguments of a query, after its operation's key.
    private static void AppendKeyArguments(StringBuilder b, OperationModel op)
    {
        foreach (var p in op.Params)
        {
            if (p.Fields is null)
            {
                b.Append(".With(").Append(KeyArgument(p.Kind, p.Identifier, p.Nullable)).Append(')');
                continue;
            }

            // A flattened object adds its fields in declaration order; a null object adds them all as null.
            foreach (var field in p.Fields)
            {
                var access = p.Identifier + (p.Nullable ? "?." : ".") + field.Member;
                b.Append(".With(").Append(KeyArgument(field.Kind, access, field.Nullable || p.Nullable)).Append(')');
            }
        }
    }

    // A query key argument: enums as their long value, DateOnly as its day number and TimeOnly as its ticks (QueryKey also
    // builds for netstandard2.1, which has neither).
    private static string KeyArgument(ParamKind kind, string value, bool nullable) => kind switch
    {
        ParamKind.Enum => "(long?)" + (nullable ? "(" + value + ")" : value),
        ParamKind.DateOnly => nullable ? "(" + value + ")?.DayNumber" : "(int?)" + value + ".DayNumber",
        ParamKind.TimeOnly => nullable ? "(" + value + ")?.Ticks" : "(long?)" + value + ".Ticks",
        _ => value,
    };

    // Browser app ------------------------------------------------------------------------------------------------

    private static string EmitClients(List<Call> calls)
    {
        var b = new StringBuilder();
        var codecs = new CodecWriter();
        b.Append("// <auto-generated/>\n#nullable enable\n\nnamespace NetWasm.UI.Generated\n{\n");
        b.Append("    internal static class ServerClientRegistrations\n    {\n");
        var i = 0;
        var proxies = new SortedDictionary<string, Call>(System.StringComparer.Ordinal);

        // The app has one ServerClient and the last registration sets it up, so every registration passes the same bridge.
        var invalidates = calls.Any(static c => c.WithData && c.Contract!.Operations.Any(static op => op.Invalidates.Count > 0));
        var groups = calls
            .GroupBy(static c => (c.Contract!.Type, c.Configure, c.Format, c.JsonContext))
            .OrderBy(static g => g.Key.Type + "|" + g.Key.Configure + "|" + g.Key.Format + "|" + g.Key.JsonContext, System.StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var call = group.First();
            var contract = call.Contract!;
            var proxy = "ServerClientProxy_" + Sanitize(contract.Type);
            proxies[proxy] = call;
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
            // The retry filter is only referenced, and so only in the Wasm, when the contract has something to retry.
            var retries = contract.Operations.Any(static op => (op.IsQuery || op.Idempotent) && op.Retries != 0)
                ? Sf + "ServerRetryFilter.Default"
                : "null";
            if (call.Configure)
            {
                b.Append("            var options = ").Append(Sf).Append("ServerClientOptions.Create(configure, ").Append(Sf).Append("ServerFormat.")
                    .Append(call.Format).Append(", ").Append(Bool(call.JsonContext)).Append(", ").Append(retries).Append(");\n");
            }

            var messagePack = call.Format == "MessagePack";
            var arguments = new StringBuilder();
            for (var o = 0; o < contract.Operations.Count; o++)
            {
                var op = contract.Operations[o];
                if (!op.Void)
                {
                    if (call.JsonContext)
                    {
                        b.Append("            var codec").Append(o).Append(" = ").Append(Sf).Append("ServerCodec.Json<").Append(op.ResultType).Append(">(options.JsonContext!);\n");
                        arguments.Append(", codec").Append(o);
                    }
                    else
                    {
                        arguments.Append(", ").Append(codecs.Codec(op.ResultType, call.Results[o]!, messagePack));
                    }
                }

                // The body is always written with generated codecs: its class is generated too, so a JSON context can't know it.
                if (call.Args[o] is { } args)
                {
                    arguments.Append(", ").Append(codecs.Codec(args.Type, args, messagePack));
                }
            }

            b.Append("            return ").Append(Sf).Append("ServerClient.Register<").Append(contract.Type).Append(">(services, ")
                .Append(call.JsonContext ? "" : "static ").Append("client => new ").Append(proxy).Append("(client").Append(arguments).Append(')');
            var invalidating = call.WithData && contract.Operations.Any(static op => op.Invalidates.Count > 0);
            b.Append(", ").Append(call.Configure
                    ? "options.Filters"
                    : retries == "null"
                        ? "global::System.Array.Empty<" + Sf + "IServerClientFilter>()"
                        : "new " + Sf + "IServerClientFilter[] { " + retries + " }")
                .Append(", ").Append(invalidating ? "Invalidate" : "null");

            b.Append(");\n        }\n\n");
        }

        if (invalidates)
        {
            // NwUi.Data: a command that succeeds refetches the queries it invalidates ([Invalidates]), across contracts.
            // The filter runs outside the retries, so it sees the final result once.
            b.Append("        private static ").Append(Sf).Append("IServerClientFilter? Invalidate() =>\n");
            if (calls.Any(static c => c.WithPush))
            {
                // NwUi.ServerFunctions.Realtime: the same, and the call names this app's realtime connection so the
                // server's broadcast of the invalidation skips it, and holding readers take the change as their own.
                b.Append("            global::NetWasm.UI.ServerFunctions.Realtime.ServerInvalidation.CreateClientFilter();\n");
            }
            else
            {
                b.Append("            global::NetWasm.UI.Html.TryInject<").Append(Data).Append("QueryClient>(out var queries) && queries is not null ? new InvalidateFilter(queries) : null;\n\n");
                b.Append("        private sealed class InvalidateFilter : ").Append(Sf).Append("IServerClientFilter\n        {\n");
                b.Append("            private readonly ").Append(Data).Append("QueryClient queries;\n\n");
                b.Append("            public InvalidateFilter(").Append(Data).Append("QueryClient queries) => this.queries = queries;\n\n");
                b.Append("            public async global::System.Threading.Tasks.Task SendAsync(").Append(Sf).Append("ServerRequestContext context, ")
                    .Append(Sf).Append("ServerClientDelegate next)\n            {\n");
                b.Append("                await next(context).ConfigureAwait(false);\n");
                b.Append("                foreach (var id in context.Operation.Invalidates)\n                {\n");
                b.Append("                    queries.Invalidate(id);\n");
                b.Append("                }\n            }\n        }\n");
            }
        }

        b.Append("    }\n");
        foreach (var pair in proxies)
        {
            b.Append('\n').Append(EmitProxy(pair.Value, pair.Key));
        }

        AppendArgsClasses(b, proxies.Values.Select(static c => c.Contract!).Distinct());
        codecs.Write(b);
        b.Append("}\n");
        AppendInterceptsLocation(b);
        return b.ToString();
    }

    private static void AppendArgsClasses(StringBuilder b, IEnumerable<ContractModel> contracts)
    {
        var written = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var contract in contracts)
        {
            foreach (var op in contract.Operations.Where(static op => op.HasBody))
            {
                var type = ArgsType(contract, op);
                if (!written.Add(type))
                {
                    continue;
                }

                b.Append("\n    file sealed class ").Append(type.Substring("global::NetWasm.UI.Generated.".Length)).Append("\n    {\n");
                foreach (var p in op.Params.Where(static p => p.InBody))
                {
                    b.Append("        public ").Append(p.Type).Append(' ').Append(p.Identifier).Append(" = default!;\n");
                }

                b.Append("    }\n");
            }
        }
    }

    private static string ReturnType(OperationModel op) => op.Return switch
    {
        ReturnKind.Task => "global::System.Threading.Tasks.Task",
        ReturnKind.ValueTask => "global::System.Threading.Tasks.ValueTask",
        ReturnKind.ValueTaskOf => "global::System.Threading.Tasks.ValueTask<" + op.ResultType + ">",
        ReturnKind.AsyncEnumerable => "global::System.Collections.Generic.IAsyncEnumerable<" + op.ResultType + ">",
        _ => "global::System.Threading.Tasks.Task<" + op.ResultType + ">",
    };

    private static string EmitProxy(Call call, string proxy)
    {
        var contract = call.Contract!;
        var b = new StringBuilder();
        b.Append("    file sealed class ").Append(proxy).Append(" : ").Append(contract.Type).Append(", ").Append(Sf).Append("IServerCodecSource\n    {\n");
        b.Append("        private readonly ").Append(Sf).Append("ServerClient __nwuiClient;\n");
        var parameters = new StringBuilder();
        var assignments = new StringBuilder();
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            var op = contract.Operations[o];
            if (!op.Void)
            {
                b.Append("        private readonly ").Append(Sf).Append("ServerCodec<").Append(op.ResultType).Append("> __nwuiCodec").Append(o).Append(";\n");
                parameters.Append(", ").Append(Sf).Append("ServerCodec<").Append(op.ResultType).Append("> codec").Append(o);
                assignments.Append("            __nwuiCodec").Append(o).Append(" = codec").Append(o).Append(";\n");
            }

            if (call.Args[o] is not null)
            {
                var args = ArgsType(contract, op);
                b.Append("        private readonly ").Append(Sf).Append("ServerCodec<").Append(args).Append("> __nwuiArgs").Append(o).Append(";\n");
                parameters.Append(", ").Append(Sf).Append("ServerCodec<").Append(args).Append("> args").Append(o);
                assignments.Append("            __nwuiArgs").Append(o).Append(" = args").Append(o).Append(";\n");
            }
        }

        b.Append("\n        public ").Append(proxy).Append('(').Append(Sf).Append("ServerClient client").Append(parameters).Append(")\n        {\n");
        b.Append("            __nwuiClient = client;\n").Append(assignments).Append("        }\n\n");
        AppendCodecSource(b, contract, o => "__nwuiCodec" + o);
        for (var index = 0; index < contract.Operations.Count; index++)
        {
            var op = contract.Operations[index];
            b.Append('\n');
            b.Append("        public ").Append(ReturnType(op)).Append(' ').Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n");
            b.Append("        {\n");
            var path = AppendPath(b, op);
            if (op.Stream)
            {
                // Streams are queries: no body and no idempotency key. The client reads the items as they arrive.
                b.Append("            return __nwuiClient.StreamAsync<").Append(op.ResultType).Append(">(").Append(contract.OperationsType).Append('.').Append(op.Method)
                    .Append(", __nwuiCodec").Append(index).Append(", ").Append(path).Append(", ").Append(op.Token).Append(");\n        }\n");
                continue;
            }

            var args = call.Args[index] is null ? Sf + "ServerVoid" : ArgsType(contract, op);
            var send = new StringBuilder();
            send.Append("__nwuiClient.SendAsync<").Append(args).Append(", ").Append(op.ResultType).Append(">(").Append(contract.OperationsType).Append('.').Append(op.Method)
                .Append(", ").Append(op.Void ? Sf + (call.Format == "MessagePack" && !call.JsonContext ? "MessagePackVoidCodec" : "JsonVoidCodec") + ".Instance" : "__nwuiCodec" + index).Append(", ").Append(path).Append(", ");
            if (call.Args[index] is null)
            {
                send.Append("null, default");
            }
            else
            {
                send.Append("__nwuiArgs").Append(index).Append(", new ").Append(args).Append(" { ")
                    .Append(string.Join(", ", op.Params.Where(static p => p.InBody).Select(static p => p.Identifier + " = " + p.Identifier))).Append(" }");
            }

            // One idempotency key per call of an idempotent command, the same for all its retries.
            send.Append(", ").Append(!op.IsQuery && op.Idempotent ? Sf + "ServerClient.NewIdempotencyKey()" : "null").Append(", ").Append(op.Token).Append(')');
            b.Append("            return ");
            switch (op.Return)
            {
                case ReturnKind.ValueTaskOf:
                    b.Append("new global::System.Threading.Tasks.ValueTask<").Append(op.ResultType).Append(">(").Append(send).Append(')');
                    break;
                case ReturnKind.ValueTask:
                    b.Append("new global::System.Threading.Tasks.ValueTask(").Append(send).Append(')');
                    break;
                default:
                    b.Append(send);
                    break;
            }

            b.Append(";\n        }\n");
        }

        b.Append("    }\n");
        return b.ToString();
    }

    // Writes the route with its path segments, and the query string of the other arguments that aren't in the body
    // (flattened objects one value per field); returns the expression of the path.
    private static string AppendPath(StringBuilder b, OperationModel op)
    {
        var query = op.Params.Where(static p => !p.InPath && !p.InBody).ToList();
        if (query.Count == 0 && !op.Params.Any(static p => p.InPath))
        {
            return Literal(op.Route.Substring(1));
        }

        b.Append("            var __nwuiPath = new global::System.Text.StringBuilder();\n");
        var literal = new StringBuilder();
        var segments = op.Route.Substring(1).Split('/');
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
            b.Append("            __nwuiPath.Append(").Append(Format(p.Kind, p.Identifier)).Append(");\n");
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
                if (p.Fields is null)
                {
                    AppendQueryValue(b, "            ", p.Name, p.Kind, p.Identifier, p.Nullable || p.Kind == ParamKind.String);
                    continue;
                }

                var inner = "            ";
                var target = p.Identifier;
                if (p.Nullable)
                {
                    b.Append("            if (").Append(p.Identifier).Append(" is { } __nwui").Append(p.Name).Append(")\n            {\n");
                    target = "__nwui" + p.Name;
                    inner = "                ";
                }

                foreach (var field in p.Fields)
                {
                    AppendQueryValue(b, inner, field.Key, field.Kind, target + "." + field.Member, field.Nullable || field.Kind == ParamKind.String);
                }

                if (p.Nullable)
                {
                    b.Append("            }\n\n");
                }
            }
        }

        return "__nwuiPath.ToString()";
    }

    private static void AppendQueryValue(StringBuilder b, string indent, string key, ParamKind kind, string value, bool nullable)
    {
        var name = Literal(key + "=");
        if (!nullable)
        {
            b.Append(indent).Append("__nwuiPath.Append(__nwuiSeparator).Append(").Append(name).Append(").Append(").Append(Format(kind, value)).Append(");\n");
            b.Append(indent).Append("__nwuiSeparator = '&';\n");
            return;
        }

        // A null value is left out; the server reads it as null.
        b.Append(indent).Append("if (").Append(value).Append(" is { } __nwuiValue_").Append(Sanitize(key)).Append(")\n").Append(indent).Append("{\n");
        b.Append(indent).Append("    __nwuiPath.Append(__nwuiSeparator).Append(").Append(name).Append(").Append(")
            .Append(Format(kind, "__nwuiValue_" + Sanitize(key))).Append(");\n");
        b.Append(indent).Append("    __nwuiSeparator = '&';\n").Append(indent).Append("}\n\n");
    }

    // Query-string and path values, in the formats ServerRequest reads; ASCII and culture-invariant.
    private static string Format(ParamKind kind, string value) => kind switch
    {
        ParamKind.Boolean => "(" + value + " ? \"true\" : \"false\")",
        ParamKind.String => Url + "(" + value + ")",
        ParamKind.Guid => value + ".ToString(\"D\")",
        ParamKind.Enum => "((long)" + value + ").ToString(" + Invariant + ")",
        ParamKind.DateTime or ParamKind.TimeOnly => Url + "(" + value + ".ToString(\"O\", " + Invariant + "))",
        ParamKind.DateOnly => value + ".ToString(\"O\", " + Invariant + ")",
        ParamKind.TimeSpan => Url + "(" + value + ".ToString(\"c\", " + Invariant + "))",
        _ => value + ".ToString(" + Invariant + ")",
    };

    private const string Url = "global::NetWasm.UI.Routing.Url.Encode";
    private const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";

    private static void AppendCodecSource(StringBuilder b, ContractModel contract, System.Func<int, string> codec)
    {
        b.Append("        ").Append(Sf).Append("ServerCodec<TResult>? ").Append(Sf).Append("IServerCodecSource.GetCodec<TResult>(")
            .Append(Sf).Append("ServerOperation<TResult> operation)\n        {\n");
        for (var o = 0; o < contract.Operations.Count; o++)
        {
            // A stream has no transfer state, and its codec is of the item, not of the operation's type.
            if (contract.Operations[o].Void || contract.Operations[o].Stream)
            {
                continue;
            }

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
                b.Append("            registration.").Append(op.Stream ? "AddStreamOperation(" : "AddOperation(").Append(contract.OperationsType).Append('.').Append(op.Method).Append(", ");
                if (result is null)
                {
                    b.Append("null, null, ");
                }
                else
                {
                    b.Append(codecs.Codec(op.ResultType, result, messagePack: false)).Append(", ")
                        .Append(codecs.Codec(op.ResultType, result, messagePack: true)).Append(", ");
                }

                if (op.HttpCache != 0)
                {
                    b.Append(Sf).Append("HttpCacheMode.").Append(op.HttpCache == 2 ? "Public" : "Private").Append(", ").Append(op.MaxAge).Append(", ");
                }

                b.Append("static (guard, request) =>\n            {\n");
                if (call.Args[o] is { } args)
                {
                    b.Append("                var __nwuiArgs = request.Body(").Append(codecs.Codec(args.Type, args, messagePack: false)).Append(", ")
                        .Append(codecs.Codec(args.Type, args, messagePack: true)).Append(");\n");
                }

                b.Append("                return ((").Append(guard).Append(")guard).Run_").Append(op.Method).Append("(request.Call, ");
                for (var p = 0; p < op.Params.Count; p++)
                {
                    b.Append(Argument(guard, op, p)).Append(", ");
                }

                b.Append("request.Call.CancellationToken).AsTask();\n            });\n");
            }

            if (!call.Host && call.WithBroadcasts)
            {
                // NwUi.ServerFunctions.Realtime: commands whose pushed invalidations don't go to everyone in the partition.
                foreach (var op in contract.Operations)
                {
                    if (op.Broadcast > 0)
                    {
                        b.Append("            global::Microsoft.Extensions.DependencyInjection.ServerInvalidationServiceCollectionExtensions.SetBroadcast(services, \"")
                            .Append(op.Id).Append("\", global::NetWasm.UI.ServerFunctions.Realtime.InvalidationAudience.")
                            .Append(op.Broadcast == 1 ? "User" : "None").Append(");\n");
                    }
                }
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

        AppendArgsClasses(b, guards.Values.Select(static c => c.Contract!).Distinct());
        codecs.Write(b);
        b.Append("}\n");
        AppendInterceptsLocation(b);
        return b.ToString();
    }

    // How the HTTP endpoint reads argument p: from the body, the path or the query string. Run_ validates it after.
    private static string Argument(string guard, OperationModel op, int index)
    {
        var p = op.Params[index];
        if (p.InBody)
        {
            return "__nwuiArgs." + p.Identifier;
        }

        if (p.Fields is not null)
        {
            return guard + ".Read_" + op.Method + "_" + index + "(request)";
        }

        var raw = "request.Raw(" + index + ")";
        if (p.Kind == ParamKind.String)
        {
            // Run_ validates a non-nullable string, so a missing one is still a 400, not a null in the implementation.
            return p.Nullable ? raw : raw + "!";
        }

        var read = "request." + p.Kind + "(" + raw + ", " + Literal(p.Name) + ")";
        if (!p.Nullable)
        {
            read = "(" + read + " ?? throw request.Required(" + Literal(p.Name) + "))";
        }

        return p.Kind == ParamKind.Enum ? "(" + p.ScalarType + (p.Nullable ? "?" : "") + ")" + read : read;
    }

    // Builds a flattened argument from its query-string values the way the codecs build an object: constructor
    // parameters, then init and settable properties. A nullable argument with none of its values is null.
    private static void AppendFlatReader(StringBuilder b, OperationModel op, int index, DtoType flat)
    {
        var p = op.Params[index];
        b.Append("\n        public static ").Append(flat.Type).Append(p.Nullable ? "?" : "").Append(" Read_").Append(op.Method).Append('_').Append(index)
            .Append('(').Append(Sf).Append("ServerRequest request)\n        {\n");
        CodecWriter.AppendLocals(b, flat);
        if (p.Nullable)
        {
            b.Append("            var any = false;\n");
        }

        for (var m = 0; m < flat.Members.Count; m++)
        {
            var member = flat.Members[m];
            var field = p.Fields!.FirstOrDefault(f => f.Member.TrimStart('@') == member.Name.TrimStart('@'));
            if (field is null || member.Read == MemberRead.Ignore)
            {
                continue;
            }

            string read;
            var key = Literal(field.Key);
            if (field.Kind == ParamKind.String)
            {
                read = "r" + m;
            }
            else
            {
                read = "request." + field.Kind + "(r" + m + ", " + key + ")";
                if (field.Kind == ParamKind.Enum)
                {
                    read = "(" + field.ScalarType + "?)" + read;
                }

                if (!field.Nullable)
                {
                    read += ".GetValueOrDefault()";
                }
            }

            b.Append("            var r").Append(m).Append(" = request.Raw(").Append(key).Append(");\n");
            b.Append("            if (r").Append(m).Append(" is not null)\n            {\n");
            b.Append("                p").Append(m).Append(" = ").Append(read).Append(";\n");
            if (CodecWriter.Tracked(member))
            {
                b.Append("                h").Append(m).Append(" = true;\n");
            }

            if (p.Nullable)
            {
                b.Append("                any = true;\n");
            }

            b.Append("            }\n\n");
        }

        if (p.Nullable)
        {
            b.Append("            if (!any)\n            {\n                return null;\n            }\n\n");
        }

        CodecWriter.AppendConstruct(b, flat);
        b.Append("        }\n");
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

        for (var o = 0; o < contract.Operations.Count; o++)
        {
            var op = contract.Operations[o];
            var operation = contract.OperationsType + "." + op.Method;
            var task = "global::System.Threading.Tasks.Task<" + OperationType(op) + ">";
            var valueTask = "global::System.Threading.Tasks.ValueTask<" + OperationType(op) + ">";
            var args = string.Join("", op.Params.Select(static p => p.Identifier + ", ")) + op.Token;
            var callParameter = Sf + "ServerCallContext __nwuiCall, ";

            // The contract method, for components on the server: authorizes, then runs.
            b.Append('\n');
            if (op.Stream)
            {
                // An iterator, so authorization runs on the first MoveNextAsync with the token WithCancellation gives.
                b.Append("        public ").Append(ReturnType(op)).Append(' ').Append(op.Method).Append('(').Append(Parameters(op)).Append(") =>\n");
                b.Append("            Stream_").Append(op.Method).Append('(').Append(args).Append(");\n\n");
                b.Append("        private async ").Append(ReturnType(op)).Append(" Stream_").Append(op.Method).Append('(')
                    .Append(string.Join("", op.Params.Select(static p => p.Type + " " + p.Identifier + ", ")))
                    .Append("[global::System.Runtime.CompilerServices.EnumeratorCancellation] global::System.Threading.CancellationToken ").Append(op.Token).Append(")\n        {\n");
                b.Append("            var __nwuiCall = __nwuiRegistration.Begin(__nwuiOrigin, ").Append(operation).Append(", ").Append(op.Token).Append(");\n");
                b.Append("            await __nwuiRegistration.AuthorizeAsync(__nwuiCall).ConfigureAwait(false);\n");
                b.Append("            var __nwuiItems = await Run_").Append(op.Method).Append("(__nwuiCall, ").Append(args).Append(").ConfigureAwait(false);\n");
                b.Append("            await foreach (var __nwuiItem in global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait(__nwuiItems, false))\n            {\n");
                b.Append("                yield return __nwuiItem;\n            }\n        }\n\n");
            }
            else
            {
                b.Append("        public async ").Append(ReturnType(op)).Append(' ').Append(op.Method).Append('(').Append(Parameters(op)).Append(")\n        {\n");
                b.Append("            var __nwuiCall = __nwuiRegistration.Begin(__nwuiOrigin, ").Append(operation).Append(", ").Append(op.Token).Append(");\n");
                b.Append("            await __nwuiRegistration.AuthorizeAsync(__nwuiCall).ConfigureAwait(false);\n");
                b.Append("            ").Append(op.Void ? "" : "return ").Append("await Run_").Append(op.Method).Append("(__nwuiCall, ").Append(args).Append(").ConfigureAwait(false);\n        }\n\n");
            }

            // Run_: validates the arguments and calls the implementation through the filters; the endpoint has authorized.
            b.Append("        public async ").Append(valueTask).Append(" Run_").Append(op.Method).Append('(').Append(callParameter).Append(Parameters(op)).Append(")\n        {\n");
            for (var i = 0; i < op.Params.Count; i++)
            {
                AppendValidation(b, "            ", operation + ".Parameters[" + i + "]", op.Params[i], op.Params[i].Identifier, "__nwuiArg" + i);
            }

            var direct = "__nwuiImpl." + op.Method + "(" + args + ")";
            b.Append("            try\n            {\n");
            if (op.Stream)
            {
                // The filters see the stream before its first item; GuardStream hides the exceptions of the items.
                b.Append("                return __nwuiRegistration.GuardStream(__nwuiCall, __nwuiRegistration.HasFilters\n");
                b.Append("                    ? await Filter_").Append(op.Method).Append("(__nwuiCall, ").Append(args).Append(").ConfigureAwait(false)\n");
                b.Append("                    : ").Append(direct).Append(");\n");
            }
            else
            {
                b.Append("                if (__nwuiRegistration.HasFilters)\n                {\n");
                b.Append("                    return await Filter_").Append(op.Method).Append("(__nwuiCall, ").Append(args).Append(").ConfigureAwait(false);\n");
                b.Append("                }\n\n");
                if (op.Void)
                {
                    b.Append("                await ").Append(direct).Append(".ConfigureAwait(false);\n");
                    b.Append("                return default;\n");
                }
                else
                {
                    b.Append("                return await ").Append(direct).Append(".ConfigureAwait(false);\n");
                }
            }

            b.Append("            }\n");
            b.Append("            catch (global::System.Exception __nwuiException) when (__nwuiRegistration.Hides(__nwuiException, ").Append(op.Token).Append("))\n");
            b.Append("            {\n");
            b.Append("                throw __nwuiRegistration.Fail(__nwuiCall, __nwuiException);\n");
            b.Append("            }\n        }\n\n");

            // A separate method, so the closure is allocated only when there are filters.
            b.Append("        private ").Append(task).Append(" Filter_").Append(op.Method).Append('(').Append(callParameter).Append(Parameters(op)).Append(") =>\n");
            b.Append("            __nwuiRegistration.FilterAsync(__nwuiCall, ");
            switch (op.Return)
            {
                case ReturnKind.AsyncEnumerable:
                    b.Append("() => global::System.Threading.Tasks.Task.FromResult(").Append(direct).Append(')');
                    break;
                case ReturnKind.TaskOf:
                    b.Append("() => ").Append(direct);
                    break;
                case ReturnKind.ValueTaskOf:
                    b.Append("() => ").Append(direct).Append(".AsTask()");
                    break;
                default:
                    b.Append("async ").Append(task).Append(" () =>\n            {\n");
                    b.Append("                await ").Append(direct).Append(".ConfigureAwait(false);\n");
                    b.Append("                return default;\n            }");
                    break;
            }

            b.Append(");\n");

            for (var i = 0; i < op.Params.Count; i++)
            {
                if (call.Flat.TryGetValue(o + "|" + i, out var flat))
                {
                    AppendFlatReader(b, op, i, flat);
                }
            }
        }

        foreach (var validator in contract.Validators)
        {
            b.Append('\n');
            for (var r = 0; r < validator.Rules.Count; r++)
            {
                b.Append("        private static readonly ").Append(Sf).Append("ServerParameter ").Append(validator.Name).Append("_").Append(r).Append(" = ")
                    .Append(NewParameter(validator.Rules[r])).Append(";\n");
            }

            b.Append("\n        private static void ").Append(validator.Name).Append('(').Append(validator.Type).Append(" value)\n        {\n");
            for (var r = 0; r < validator.Rules.Count; r++)
            {
                var rule = validator.Rules[r];
                AppendValidation(b, "            ", validator.Name + "_" + r, rule, "value." + rule.Identifier, "__nwuiRule" + r);
            }

            for (var n = 0; n < validator.Nested.Count; n++)
            {
                var (member, nest) = validator.Nested[n];
                AppendNested(b, "            ", nest, "value." + member, "__nwuiNested" + n);
            }

            b.Append("        }\n");
        }

        b.Append("    }\n");
        return b.ToString();
    }

    // Checks one argument or property against its rules ([Range], [Required], lengths), then the objects it holds.
    private static void AppendValidation(StringBuilder b, string indent, string parameter, ParamModel p, string value, string local)
    {
        switch (p.Kind)
        {
            case ParamKind.String when !p.Nullable || p.Required || p.MinLength > 0 || p.MaxLength >= 0:
                b.Append(indent).Append(parameter).Append(".Validate(").Append(value).Append(");\n");
                break;
            case ParamKind.Int32 or ParamKind.Int64 when p.HasRange:
                b.Append(indent).Append(parameter).Append(".Validate((long?)").Append(value).Append(");\n");
                break;
            case ParamKind.Object when !p.ValueType && (!p.Nullable || p.HasRules):
                b.Append(indent).Append(parameter).Append(".Validate((object?)").Append(value).Append(");\n");
                break;
        }

        if (p.Nested is { } nest)
        {
            AppendNested(b, indent, nest, value, local);
        }
    }

    private static void AppendNested(StringBuilder b, string indent, NestModel nest, string value, string local)
    {
        switch (nest.Shape)
        {
            case NestShape.Direct:
                b.Append(indent).Append("if (").Append(value).Append(" is { } ").Append(local).Append(")\n").Append(indent).Append("{\n");
                b.Append(indent).Append("    ").Append(nest.Validator).Append('(').Append(local).Append(");\n");
                b.Append(indent).Append("}\n\n");
                break;
            default:
                b.Append(indent).Append("if (").Append(value).Append(" is { } ").Append(local).Append(")\n").Append(indent).Append("{\n");
                b.Append(indent).Append("    foreach (var ").Append(local).Append("Item in ").Append(local).Append(nest.Shape == NestShape.Dictionary ? ".Values" : "").Append(")\n");
                b.Append(indent).Append("    {\n");
                b.Append(indent).Append("        if (").Append(local).Append("Item is { } ").Append(local).Append("Value)\n");
                b.Append(indent).Append("        {\n");
                b.Append(indent).Append("            ").Append(nest.Validator).Append('(').Append(local).Append("Value);\n");
                b.Append(indent).Append("        }\n");
                b.Append(indent).Append("    }\n");
                b.Append(indent).Append("}\n\n");
                break;
        }
    }

    private static string NewParameter(ParamModel p) =>
        "new " + Sf + "ServerParameter(" + Literal(p.Name) + ", " + Sf + "ServerParameterType." + p.Kind + ", " + Bool(p.Nullable) + ", " + Bool(p.InPath) + ", "
        + (p.Minimum is null ? "null" : p.Minimum + "L") + ", " + (p.Maximum is null ? "null" : p.Maximum + "L") + ", "
        + p.MinLength + ", " + p.MaxLength + ", " + Bool(p.Required) + ", " + Bool(p.InBody) + ")";

    // Shared -----------------------------------------------------------------------------------------------------

    private static string Parameters(OperationModel op) =>
        string.Join("", op.Params.Select(static p => p.Type + " " + p.Identifier + ", ")) + "global::System.Threading.CancellationToken " + op.Token;

    // The type argument of the operation: the item stream of a streaming query, otherwise the result.
    private static string OperationType(OperationModel op) =>
        op.Stream ? "global::System.Collections.Generic.IAsyncEnumerable<" + op.ResultType + ">" : op.ResultType;

    internal static void AppendInterceptsLocation(StringBuilder b)
    {
        b.Append("\nnamespace System.Runtime.CompilerServices\n{\n");
        b.Append("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]\n");
        b.Append("    file sealed class InterceptsLocationAttribute : global::System.Attribute\n    {\n");
        b.Append("        public InterceptsLocationAttribute(int version, string data)\n        {\n        }\n    }\n}\n");
    }

    // The class of a command's body: a file-local type, written into the clients and servers files that use it.
    private static string ArgsType(ContractModel contract, OperationModel op) =>
        "global::NetWasm.UI.Generated.__NwuiArgs_" + Sanitize(contract.Type) + "_" + op.Method;

    internal static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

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

        /// <summary>The body of each operation (its generated arguments class), or <c>null</c> where it has none.</summary>
        public List<DtoType?> Args = new();

        /// <summary>The server's flattened object arguments, keyed by "operation|parameter" index.</summary>
        public Dictionary<string, DtoType> Flat = new(System.StringComparer.Ordinal);

        /// <summary>Whether the app uses NwUi.Data: the client refetches the queries its commands invalidate.</summary>
        public bool WithData;

        /// <summary>Whether the app uses NwUi.ServerFunctions.Realtime: its commands' invalidations go through the package's filter.</summary>
        public bool WithPush;

        /// <summary>Whether the server uses NwUi.ServerFunctions.Realtime.AspNetCore: [BroadcastInvalidations] audiences are registered.</summary>
        public bool WithBroadcasts;
    }
}
