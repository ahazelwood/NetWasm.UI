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
/// Writes NwUi.Realtime registrations: at each <c>AddRealtime(...)</c> call, in a browser app or on the server, the codecs
/// of every <c>IRealtimeEvent</c> type the project sees (or of the app's <c>Receive&lt;T&gt;()</c> types), passed to the
/// runtime with their wire IDs and signatures. The calls are rewritten with C# interceptors.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class RealtimeGenerator : IIncrementalGenerator
{
    private const string Rt = "global::NetWasm.UI.Realtime.";
    private const string Sf = "global::NetWasm.UI.ServerFunctions.";
    private const string Marker = "NetWasm.UI.Realtime.IRealtimeEvent";
    internal const string InvalidationEvent = "NetWasm.UI.ServerFunctions.Realtime.ServerInvalidated";
    private const string Assembly = "NetWasm.UI.Realtime";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var calls = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "AddRealtime" } } },
                static (ctx, ct) => Analyze(ctx, ct))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!);

        context.RegisterSourceOutput(calls.Collect(), static (spc, all) =>
        {
            var client = new List<Call>();
            var server = new List<Call>();
            foreach (var call in all)
            {
                if (call.Problems.Count > 0)
                {
                    foreach (var (descriptor, location, message) in call.Problems)
                    {
                        spc.ReportDiagnostic(Diagnostic.Create(descriptor, location, message));
                    }
                }
                else
                {
                    (call.Server ? server : client).Add(call);
                }
            }

            if (client.Count > 0)
            {
                spc.AddSource("NetWasm.UI.Realtime.Client.g.cs", Emit(client, server: false));
            }

            if (server.Count > 0)
            {
                spc.AddSource("NetWasm.UI.Realtime.Server.g.cs", Emit(server, server: true));
            }
        });
    }

    private static Call? Analyze(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        var invocation = (InvocationExpressionSyntax)ctx.Node;
        if (ServerFunctionGenerator.Resolve(ctx.SemanticModel, invocation, ct) is not IMethodSymbol method)
        {
            return null;
        }

        var owner = method.ContainingType;
        var server = owner is { Name: "RealtimeServiceCollectionExtensions" } && owner.ContainingAssembly?.Name == Assembly + ".AspNetCore";
        if (!server && !(owner is { Name: "RealtimeAppServicesExtensions" } && owner.ContainingAssembly?.Name == Assembly))
        {
            return null;
        }

        var compilation = ctx.SemanticModel.Compilation;
        var marker = compilation.GetTypeByMetadataName(Marker);
        if (marker is null)
        {
            return null;
        }

        var location = ((MemberAccessExpressionSyntax)invocation.Expression).Name.GetLocation();
        var call = new Call { Location = location, Server = server, Configure = server || (method.ReducedFrom ?? method).Parameters.Length == 2 };
        List<INamedTypeSymbol>? receive = null;
        if (!server && call.Configure)
        {
            receive = ReadOptions(call, invocation, ctx.SemanticModel, ct);
            if (call.Problems.Count > 0)
            {
                return call;
            }
        }

        var found = Discover(compilation, marker, ct);
        IEnumerable<INamedTypeSymbol> selected = found;
        if (receive is not null)
        {
            foreach (var type in receive)
            {
                if (!found.Contains(type, SymbolEqualityComparer.Default))
                {
                    call.Problems.Add((Descriptors.InvalidReceive, location,
                        $"Receive<{Display(type)}>(): the type is not a realtime event this app can see. It must implement IRealtimeEvent, be accessible from this project and be declared in this project or in one that references NwUi.Realtime."));
                }
            }

            // NwUi.ServerFunctions.Realtime's invalidation event rides on the same connection: referencing the package
            // is the opt-in, so a Receive<T>() list does not have to name it.
            if (compilation.GetTypeByMetadataName(InvalidationEvent) is { } invalidation
                && found.Contains(invalidation, SymbolEqualityComparer.Default)
                && !receive.Contains(invalidation, SymbolEqualityComparer.Default))
            {
                receive.Add(invalidation);
            }

            selected = receive;
        }

        var builder = new DtoBuilder(compilation);
        var ids = new Dictionary<string, INamedTypeSymbol>(System.StringComparer.Ordinal);
        foreach (var type in selected)
        {
            ct.ThrowIfCancellationRequested();
            var at = type.Locations.FirstOrDefault(static l => l.IsInSource) is { } l && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly) ? l : location;
            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsAbstract || type.IsStatic || type.IsGenericType || IsInGeneric(type))
            {
                call.Problems.Add((Descriptors.InvalidEvent, at,
                    $"'{Display(type)}' implements IRealtimeEvent, but a realtime event type must be a concrete, non-generic class, record or struct. Mark the concrete event types instead."));
                continue;
            }

            if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            {
                call.Problems.Add((Descriptors.InvalidEvent, at, $"'{Display(type)}' implements IRealtimeEvent, but it is not accessible to generated code: make it internal or public."));
                continue;
            }

            var id = IdOf(type, out var explicitId);
            if (!ValidId(id))
            {
                call.Problems.Add((Descriptors.InvalidEvent, at, explicitId
                    ? $"'{Display(type)}' has the realtime event ID \"{id}\", which must be 1 to 128 ASCII letters, digits, '.', '_' and '-'."
                    : $"The realtime event ID of '{Display(type)}' would be \"{id}\", which is not 1 to 128 ASCII letters, digits, '.', '_' and '-': set one with [RealtimeEvent(\"...\")]."));
                continue;
            }

            if (ids.TryGetValue(id, out var other))
            {
                call.Problems.Add((Descriptors.DuplicateEventId, at,
                    $"'{Display(type)}' and '{Display(other)}' have the same realtime event ID \"{id}\": give one of them another with [RealtimeEvent(\"...\")]."));
                continue;
            }

            ids.Add(id, type);
            var dto = builder.Build(type, "The realtime event " + Display(type));
            if (dto is null)
            {
                call.Problems.Add((Descriptors.UnsupportedType, at, builder.Problem + " Use a supported type: realtime events are sent with the generated codecs."));
                continue;
            }

            call.Events.Add(new Event
            {
                Type = type.ToDisplayString(ContractReader.TypeFormat),
                Id = id,
                Signature = ContractReader.EventSignature(id, type),
                Dto = dto,
            });
        }

        if (call.Problems.Count > 0)
        {
            return call;
        }

        call.Events.Sort(static (a, b) => System.StringComparer.Ordinal.Compare(a.Id, b.Id));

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

    // The browser app's options decide, at compile time, which codecs are written: the format (UseJson, UseMessagePack)
    // and the Receive<T>() types. They must be calls on the lambda's parameter, made unconditionally (NWUI213).
    private static List<INamedTypeSymbol>? ReadOptions(Call call, InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken ct)
    {
        const string help = "The options of AddRealtime must be a lambda whose UseJson(), UseMessagePack() and Receive<T>() calls are made on its parameter, unconditionally: o => o.UseMessagePack().Receive<OrderUpdated>().";
        var arguments = invocation.ArgumentList.Arguments;
        var argument = arguments.FirstOrDefault(static a => a.NameColon?.Name.Identifier.ValueText == "configure") ?? arguments.LastOrDefault();
        if (argument?.Expression is not LambdaExpressionSyntax lambda)
        {
            call.Problems.Add((Descriptors.InvalidRealtimeOptions, call.Location, "The source generator reads the format and the received event types from the options at compile time, so they must be a lambda. " + help));
            return null;
        }

        var parameters = lambda switch
        {
            SimpleLambdaExpressionSyntax simple => new[] { simple.Parameter.Identifier.ValueText },
            ParenthesizedLambdaExpressionSyntax list => list.ParameterList.Parameters.Select(static p => p.Identifier.ValueText).ToArray(),
            _ => System.Array.Empty<string>(),
        };
        var formats = 0;
        List<INamedTypeSymbol>? receive = null;
        foreach (var inner in lambda.Body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (inner.FirstAncestorOrSelf<AnonymousFunctionExpressionSyntax>() != lambda)
            {
                continue;
            }

            if (ServerFunctionGenerator.Resolve(model, inner, ct) is not IMethodSymbol m
                || m.ContainingType is not { Name: "RealtimeOptions" } owner || owner.ContainingAssembly?.Name != Assembly)
            {
                if (inner.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(id => parameters.Contains(id.Identifier.ValueText)))
                {
                    call.Problems.Add((Descriptors.InvalidRealtimeOptions, inner.GetLocation(), "The options of AddRealtime are passed to another method, which could choose the format or the received types where the source generator cannot see it. " + help));
                    return null;
                }

                continue;
            }

            if (m.Name is "UseJson" or "UseMessagePack" or "Receive" && !ServerFunctionGenerator.Unconditional(inner, lambda))
            {
                call.Problems.Add((Descriptors.InvalidRealtimeOptions, inner.GetLocation(), $"{m.Name}() is called conditionally, so the source generator cannot know whether it runs. " + help));
                return null;
            }

            if (m.Name is "UseJson" or "UseMessagePack")
            {
                formats++;
                call.Format = m.Name == "UseMessagePack" ? "MessagePack" : "Json";
            }
            else if (m.Name == "Receive" && m.TypeArguments[0] is INamedTypeSymbol type)
            {
                receive ??= new List<INamedTypeSymbol>();
                if (receive.Contains(type, SymbolEqualityComparer.Default))
                {
                    call.Problems.Add((Descriptors.InvalidReceive, inner.GetLocation(), $"Receive<{Display(type)}>() is called twice."));
                    return null;
                }

                receive.Add(type);
            }
            else if (m.Name == "Receive")
            {
                call.Problems.Add((Descriptors.InvalidReceive, inner.GetLocation(), $"Receive<{m.TypeArguments[0].ToDisplayString()}>(): the type must be a realtime event class, record or struct."));
                return null;
            }
        }

        if (formats > 1)
        {
            call.Problems.Add((Descriptors.InvalidRealtimeOptions, call.Location, "The options of AddRealtime choose a format more than once. " + help));
        }

        return receive;
    }

    // Every IRealtimeEvent type in this project and in the referenced assemblies that reference NwUi.Realtime.
    private static List<INamedTypeSymbol> Discover(Compilation compilation, INamedTypeSymbol marker, CancellationToken ct)
    {
        var found = new List<INamedTypeSymbol>();
        var assemblies = new List<IAssemblySymbol> { compilation.Assembly };
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (assembly.Modules.Any(static m => m.ReferencedAssemblies.Any(static r => r.Name == Assembly)))
            {
                assemblies.Add(assembly);
            }
        }

        foreach (var assembly in assemblies)
        {
            var own = SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly);
            Walk(assembly.GlobalNamespace, type =>
            {
                ct.ThrowIfCancellationRequested();
                if (type.AllInterfaces.Contains(marker, SymbolEqualityComparer.Default)
                    && (own || compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
                    && type.TypeKind != TypeKind.Interface)
                {
                    found.Add(type);
                }
            });
        }

        return found;
    }

    private static void Walk(INamespaceSymbol ns, System.Action<INamedTypeSymbol> visit)
    {
        foreach (var member in ns.GetMembers())
        {
            if (member is INamespaceSymbol child)
            {
                Walk(child, visit);
            }
            else if (member is INamedTypeSymbol type)
            {
                WalkType(type, visit);
            }
        }
    }

    private static void WalkType(INamedTypeSymbol type, System.Action<INamedTypeSymbol> visit)
    {
        visit(type);
        foreach (var nested in type.GetTypeMembers())
        {
            WalkType(nested, visit);
        }
    }

    private static bool IsInGeneric(INamedTypeSymbol type)
    {
        for (var t = type.ContainingType; t is not null; t = t.ContainingType)
        {
            if (t.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    // [RealtimeEvent("id")], or the type's full name with '.' between namespaces and nested types.
    private static string IdOf(INamedTypeSymbol type, out bool explicitId)
    {
        foreach (var a in type.GetAttributes())
        {
            if (a.AttributeClass is { Name: "RealtimeEventAttribute" } c && c.ContainingAssembly?.Name == Assembly
                && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is string id)
            {
                explicitId = true;
                return id;
            }
        }

        explicitId = false;
        var parts = new List<string>();
        for (var t = type; t is not null; t = t.ContainingType)
        {
            parts.Insert(0, t.Name);
        }

        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() + "." : "";
        return ns + string.Join(".", parts);
    }

    private static bool ValidId(string id)
    {
        if (id.Length is 0 or > 128)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static string Display(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

    private static string Emit(List<Call> calls, bool server)
    {
        var b = new StringBuilder();
        var codecs = new CodecWriter();
        b.Append("// <auto-generated/>\n#nullable enable\n\nnamespace NetWasm.UI.Generated\n{\n");
        b.Append("    internal static class ").Append(server ? "RealtimeServerRegistrations" : "RealtimeClientRegistrations").Append("\n    {\n");
        var groups = calls
            .GroupBy(static c => c.Configure + "|" + c.Format + "|" + string.Join(",", c.Events.Select(static e => e.Id)))
            .OrderBy(static g => g.Key, System.StringComparer.Ordinal);
        var i = 0;
        foreach (var group in groups)
        {
            var call = group.First();
            foreach (var attribute in group.Select(static c => c.Attribute!).OrderBy(static a => a, System.StringComparer.Ordinal))
            {
                b.Append("        ").Append(attribute).Append('\n');
            }

            var types = new StringBuilder();
            foreach (var e in call.Events)
            {
                // The server answers both formats. The browser app carries the codec of its format only, and registers the
                // type's EventChannel<T> as it goes.
                types.Append("                ").Append(Rt).Append(server ? "RealtimeEventType.Create<" : "RealtimeEventType.Client<").Append(e.Type).Append(">(");
                if (!server)
                {
                    types.Append("services, ");
                }

                types.Append(ServerFunctionGenerator.Literal(e.Id)).Append(", ").Append(ServerFunctionGenerator.Literal(e.Signature)).Append(", ");
                if (server)
                {
                    types.Append(codecs.Codec(e.Type, e.Dto, messagePack: false)).Append(", ").Append(codecs.Codec(e.Type, e.Dto, messagePack: true));
                }
                else
                {
                    types.Append(codecs.EventCodec(e.Type, e.Dto, messagePack: call.Format == "MessagePack"));
                }

                types.Append("),\n");
            }

            var array = call.Events.Count == 0
                ? "global::System.Array.Empty<" + Rt + "RealtimeEventType>()"
                : "new " + Rt + "RealtimeEventType[]\n            {\n" + types + "            }";
            if (server)
            {
                b.Append("        public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddRealtime").Append(i++)
                    .Append("(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services, global::System.Action<").Append(Rt).Append("RealtimeServerOptions> configure) =>\n");
                b.Append("            global::Microsoft.Extensions.DependencyInjection.RealtimeServiceCollectionExtensions.Register(services, configure, ").Append(array).Append(");\n\n");
            }
            else
            {
                b.Append("        public static global::NetWasm.UI.NetWasmAppServices AddRealtime").Append(i++).Append("(this global::NetWasm.UI.NetWasmAppServices services");
                if (call.Configure)
                {
                    b.Append(", global::System.Action<").Append(Rt).Append("RealtimeOptions> configure");
                }

                b.Append(") =>\n            ").Append(Rt).Append("RealtimeClient.Register(services, ").Append(call.Configure ? "configure" : "null")
                    .Append(", ").Append(Sf).Append("ServerFormat.").Append(call.Format).Append(", ").Append(array).Append(");\n\n");
            }
        }

        b.Append("    }\n");
        codecs.Write(b);
        b.Append("}\n");
        ServerFunctionGenerator.AppendInterceptsLocation(b);
        return b.ToString();
    }

    private sealed class Call
    {
        public Location Location = Location.None;
        public bool Server;
        public bool Configure;
        public string Format = "Json";
        public string? Attribute;
        public List<(DiagnosticDescriptor Descriptor, Location Location, string Message)> Problems = new();
        public List<Event> Events = new();
    }

    private sealed class Event
    {
        public string Type = "";
        public string Id = "";
        public string Signature = "";
        public DtoType Dto = null!;
    }
}
