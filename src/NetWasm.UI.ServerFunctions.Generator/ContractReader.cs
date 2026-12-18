using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NetWasm.UI.ServerFunctions.Generator;

internal enum ParamKind
{
    Int32,
    Int64,
    Boolean,
    String,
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

internal sealed class ParamModel
{
    public string Name = "";
    public string Identifier = "";
    public string Type = "";
    public ParamKind Kind;
    public bool Nullable;
    public bool InPath;
    public long? Minimum;
    public long? Maximum;
    public int MinLength;
    public int MaxLength = -1;
    public bool Required;

    public bool HasRange => Minimum is not null || Maximum is not null;
}

internal sealed class OperationModel
{
    public string Method = "";
    public string Id = "";
    public string Route = "";
    public string NormalizedRoute = "";
    public bool Transfer;
    public string ResultType = "";
    public string ResultInfo = "";
    public bool ResultNullable;
    public string Signature = "";
    public string Token = "";
    public List<ParamModel> Params = new();
    public Location? Location;
}

/// <summary>A <c>[JsonSerializable]</c> type of a contract's JSON context.</summary>
internal sealed class Serializable
{
    public Serializable(ITypeSymbol type, string property)
    {
        Type = type;
        Property = property;
    }

    public ITypeSymbol Type { get; }

    /// <summary>The JSON context's generated <c>JsonTypeInfo&lt;T&gt;</c> property.</summary>
    public string Property { get; }
}

/// <summary>A <c>[ServerContract]</c> interface, read from source or metadata.</summary>
internal sealed class ContractModel
{
    public string Type = "";
    public string Display = "";
    public string? Namespace;
    public string OperationsName = "";
    public string OperationsType = "";
    public string Accessibility = "public";
    public string JsonContext = "";
    public bool InSource;
    public List<OperationModel> Operations = new();
    public List<Problem> Problems = new();

    public string OperationsMetadataName => Namespace is null ? OperationsName : Namespace + "." + OperationsName;

    public string QueriesName => OperationsName.Substring(0, OperationsName.Length - "Operations".Length) + "Queries";

    public string QueriesMetadataName => Namespace is null ? QueriesName : Namespace + "." + QueriesName;
}

internal static class ContractReader
{
    public const string ContractAttribute = "NetWasm.UI.ServerFunctions.ServerContractAttribute";
    private const string QueryAttribute = "NetWasm.UI.ServerFunctions.QueryAttribute";
    private const string DataAnnotations = "System.ComponentModel.DataAnnotations.";

    public static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly Regex IdPattern = new("^[a-z0-9]+([._-][a-z0-9]+)*\\.v[0-9]+$", RegexOptions.CultureInvariant);

    public static bool IsContract(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Interface && type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == ContractAttribute);

    public static ContractModel Read(INamedTypeSymbol type, CancellationToken ct)
    {
        var display = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var location = type.Locations.FirstOrDefault();
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : null;
        var name = type.Name.Length > 1 && type.Name[0] == 'I' && char.IsUpper(type.Name[1]) ? type.Name.Substring(1) : type.Name;
        var model = new ContractModel
        {
            Type = type.ToDisplayString(TypeFormat),
            Display = display,
            Namespace = ns,
            OperationsName = name + "Operations",
            InSource = type.Locations.Any(static l => l.IsInSource),
        };
        model.OperationsType = "global::" + model.OperationsMetadataName;

        void Fail(DiagnosticDescriptor d, Location? at, string message) => model.Problems.Add(new Problem(d, at ?? location, message));

        if (type.TypeKind != TypeKind.Interface)
        {
            Fail(Descriptors.InvalidContract, location, $"[ServerContract] applies to interfaces; '{display}' is not one.");
            return model;
        }

        if (type.ContainingType is not null || type.IsGenericType)
        {
            Fail(Descriptors.InvalidContract, location, $"The server contract '{display}' must be a top-level, non-generic interface.");
        }

        if (!type.Interfaces.IsEmpty)
        {
            Fail(Descriptors.InvalidContract, location, $"The server contract '{display}' must not inherit other interfaces; declare every operation in it.");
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

        // The JSON context: every result must be declared with [JsonSerializable] on it.
        var serializable = new List<Serializable>();
        var attribute = type.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == ContractAttribute);
        if (attribute is { ConstructorArguments.Length: 1 } && attribute.ConstructorArguments[0].Value is INamedTypeSymbol json)
        {
            if (!DerivesFrom(json, "System.Text.Json.Serialization.JsonSerializerContext"))
            {
                Fail(Descriptors.MissingJson, location, $"The JSON context of '{display}', '{json.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}', must be a System.Text.Json JsonSerializerContext.");
            }

            model.JsonContext = json.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            foreach (var a in json.GetAttributes())
            {
                if (a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonSerializableAttribute"
                    && a.ConstructorArguments.Length > 0 && a.ConstructorArguments[0].Value is ITypeSymbol t)
                {
                    string? property = null;
                    foreach (var named in a.NamedArguments)
                    {
                        if (named.Key == "TypeInfoPropertyName" && named.Value.Value is string { Length: > 0 } s)
                        {
                            property = s;
                        }
                    }

                    serializable.Add(new Serializable(t, property ?? TypeInfoPropertyName(t)));
                }
            }
        }
        else
        {
            Fail(Descriptors.MissingJson, location, $"Name the JSON context of '{display}': [ServerContract(typeof(MyJsonContext))].");
        }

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

            var query = method.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == QueryAttribute);
            if (query is null)
            {
                Fail(Descriptors.InvalidContract, at, $"'{display}.{method.Name}' needs [Query(\"id.v1\")]: every method of a server contract is an operation.");
                continue;
            }

            var op = ReadOperation(model, method, query, serializable, at, Fail);
            if (op is null)
            {
                continue;
            }

            if (!ids.Add(op.Id))
            {
                Fail(Descriptors.InvalidId, at, $"The operation ID '{op.Id}' is used by more than one method of '{display}'.");
                continue;
            }

            if (!routes.Add(op.NormalizedRoute))
            {
                Fail(Descriptors.InvalidRoute, at, $"The route '{op.Route}' of '{display}.{method.Name}' is used by another operation of the contract.");
                continue;
            }

            model.Operations.Add(op);
        }

        return model;
    }

    private static OperationModel? ReadOperation(ContractModel model, IMethodSymbol method, AttributeData query, List<Serializable> serializable, Location? at, System.Action<DiagnosticDescriptor, Location?, string> fail)
    {
        var where = model.Display + "." + method.Name;
        var id = query.ConstructorArguments.Length == 1 ? query.ConstructorArguments[0].Value as string : null;
        string? path = null;
        var transfer = false;
        foreach (var named in query.NamedArguments)
        {
            if (named.Key == "Path")
            {
                path = named.Value.Value as string;
            }
            else if (named.Key == "Transfer" && named.Value.Value is bool b)
            {
                transfer = b;
            }
        }

        if (id is null || !IdPattern.IsMatch(id))
        {
            fail(Descriptors.InvalidId, at, $"The operation ID '{id}' of '{where}' must be lower-case letters and digits separated by '.', '-' or '_', ending in a version: 'weather.forecast.v1'.");
            return null;
        }

        var ok = true;
        if (method.IsGenericMethod)
        {
            fail(Descriptors.UnsupportedSignature, at, $"'{where}' must not be generic.");
            ok = false;
        }

        ITypeSymbol? result = null;
        if (method.ReturnType is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1, MetadataName: "Task`1" } task
            && task.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
        {
            result = task.TypeArguments[0];
        }
        else
        {
            fail(Descriptors.UnsupportedSignature, at, $"'{where}' must return Task<T>.");
            ok = false;
        }

        var parameters = method.Parameters;
        if (parameters.Length == 0 || parameters[parameters.Length - 1].Type.ToDisplayString() != "System.Threading.CancellationToken")
        {
            fail(Descriptors.UnsupportedSignature, at, $"The last parameter of '{where}' must be a CancellationToken.");
            return null;
        }

        var op = new OperationModel
        {
            Method = method.Name,
            Id = id,
            Transfer = transfer,
            Token = Escape(parameters[parameters.Length - 1].Name),
            Location = at,
        };

        for (var i = 0; i < parameters.Length - 1; i++)
        {
            var p = parameters[i];
            var param = ReadParameter(p, where, fail);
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
            op.ResultType = result.ToDisplayString(TypeFormat);
            op.ResultNullable = result.NullableAnnotation == NullableAnnotation.Annotated
                || result is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            var declared = serializable.FirstOrDefault(s => SymbolEqualityComparer.Default.Equals(s.Type, result));
            if (declared is not null)
            {
                op.ResultInfo = model.JsonContext + ".Default." + declared.Property;
            }
            else
            {
                fail(Descriptors.MissingJson, at, $"The JSON context of '{model.Display}' does not declare the result of '{method.Name}': add [JsonSerializable(typeof({result.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}))].");
                ok = false;
            }
        }

        var route = path ?? "/api/fn/" + id;
        var routeError = BindRoute(route, op.Params, out var normalized);
        if (routeError is not null)
        {
            fail(Descriptors.InvalidRoute, at, $"The route '{route}' of '{where}' {routeError}");
            return null;
        }

        if (!ok || result is null)
        {
            return null;
        }

        op.Route = route;
        op.NormalizedRoute = normalized;
        op.Signature = id + "@" + Hash(id, route, op.Params, result);
        return op;
    }

    // The name of the JsonTypeInfo<T> property System.Text.Json's source generator gives a [JsonSerializable] type
    // without TypeInfoPropertyName: List<Order> is ListOrder, int? NullableInt32, int[,] Int32Array2D.
    private static string TypeInfoPropertyName(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return TypeInfoPropertyName(array.ElementType) + (array.Rank == 1 ? "Array" : "Array" + array.Rank + "D");
        }

        if (type is not INamedTypeSymbol { IsGenericType: true } named)
        {
            return type.Name;
        }

        var arguments = new List<ITypeSymbol>();
        for (var t = named; t is not null; t = t.ContainingType)
        {
            arguments.InsertRange(0, t.TypeArguments);
        }

        var b = new StringBuilder(named.Name);
        foreach (var argument in arguments)
        {
            b.Append(TypeInfoPropertyName(argument));
        }

        return b.ToString();
    }

    private static ParamModel? ReadParameter(IParameterSymbol p, string where, System.Action<DiagnosticDescriptor, Location?, string> fail)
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
                fail(Descriptors.UnsupportedSignature, at, $"The parameter '{p.Name}' of '{where}' is also its query-string key: use ASCII letters, digits and '_'.");
                return null;
            }
        }

        var type = p.Type;
        var nullable = false;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n)
        {
            type = n.TypeArguments[0];
            nullable = true;
        }

        ParamKind kind;
        switch (type.SpecialType)
        {
            case SpecialType.System_Int32:
                kind = ParamKind.Int32;
                break;
            case SpecialType.System_Int64:
                kind = ParamKind.Int64;
                break;
            case SpecialType.System_Boolean:
                kind = ParamKind.Boolean;
                break;
            case SpecialType.System_String:
                kind = ParamKind.String;
                nullable = p.Type.NullableAnnotation == NullableAnnotation.Annotated;
                break;
            default:
                fail(Descriptors.UnsupportedSignature, at, $"The parameter '{p.Name}' of '{where}' is a {p.Type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}: server functions take int, long, bool (each optionally nullable) and string arguments.");
                return null;
        }

        var param = new ParamModel
        {
            Name = p.Name,
            Identifier = Escape(p.Name),
            Type = p.Type.ToDisplayString(TypeFormat),
            Kind = kind,
            Nullable = nullable,
        };

        var ok = true;
        foreach (var a in p.GetAttributes())
        {
            var cls = a.AttributeClass;
            if (cls is null)
            {
                continue;
            }

            var full = cls.ToDisplayString();
            var number = kind is ParamKind.Int32 or ParamKind.Int64;
            var text = kind == ParamKind.String;
            switch (full)
            {
                case DataAnnotations + "RangeAttribute" when number && a.NamedArguments.IsEmpty
                    && a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is int min && a.ConstructorArguments[1].Value is int max:
                    param.Minimum = min;
                    param.Maximum = max;
                    break;
                case DataAnnotations + "RequiredAttribute" when text:
                    var allowEmpty = a.NamedArguments.Any(static x => x.Key == "AllowEmptyStrings" && x.Value.Value is true);
                    if (allowEmpty)
                    {
                        param.Nullable = false;
                    }
                    else
                    {
                        param.Required = true;
                    }

                    break;
                case DataAnnotations + "StringLengthAttribute" when text && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int length:
                    param.MaxLength = length;
                    foreach (var named in a.NamedArguments)
                    {
                        if (named.Key == "MinimumLength" && named.Value.Value is int minimum)
                        {
                            param.MinLength = minimum;
                        }
                    }

                    break;
                case DataAnnotations + "MinLengthAttribute" when text && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int minLength:
                    param.MinLength = minLength;
                    break;
                case DataAnnotations + "MaxLengthAttribute" when text:
                    param.MaxLength = a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int maxLength ? maxLength : -1;
                    break;
                default:
                    if (DerivesFrom(cls, DataAnnotations + "ValidationAttribute"))
                    {
                        fail(Descriptors.UnsupportedSignature, at, $"[{cls.Name}] on '{p.Name}' of '{where}' is not supported: server functions check [Range(int, int)] on int and long, and [Required], [StringLength], [MinLength] and [MaxLength] on string.");
                        ok = false;
                    }

                    break;
            }
        }

        return ok ? param : null;
    }

    // Binds {name} segments to parameters and checks that the route is an unambiguous GET path.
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

                if (param.Kind == ParamKind.String || param.Nullable)
                {
                    return $"takes '{name}', which must be an int, long or bool to be a route segment; pass strings and nullable values in the query string instead.";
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

    // FNV-1a over the operation's route, arguments and result shape: the server answers a client built from a different
    // contract with ContractMismatch.
    private static string Hash(string id, string route, List<ParamModel> ps, ITypeSymbol result)
    {
        var s = new StringBuilder();
        s.Append(id).Append('|').Append(route).Append('|');
        foreach (var p in ps)
        {
            s.Append(p.Name).Append(':').Append(p.Kind).Append(p.Nullable ? "?" : "").Append(',');
        }

        s.Append('|');
        Shape(s, result, 0, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
        var hash = 2166136261u;
        foreach (var by in Encoding.UTF8.GetBytes(s.ToString()))
        {
            hash = unchecked((hash ^ by) * 16777619u);
        }

        return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Shape(StringBuilder s, ITypeSymbol type, int depth, HashSet<ITypeSymbol> visiting)
    {
        if (type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            s.Append('?');
        }

        if (type is IArrayTypeSymbol array)
        {
            Shape(s, array.ElementType, depth, visiting);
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
                Shape(s, arg, depth, visiting);
                s.Append(',');
            }

            s.Append('>');
        }

        var ns = named.ContainingNamespace?.ToDisplayString() ?? "";
        if (named.SpecialType != SpecialType.None || named.TypeKind == TypeKind.Enum || ns == "System" || ns.StartsWith("System.", System.StringComparison.Ordinal)
            || depth >= 4 || !visiting.Add(named))
        {
            return;
        }

        s.Append('{');
        foreach (var property in named.GetMembers().OfType<IPropertySymbol>())
        {
            if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public || property.GetMethod is null)
            {
                continue;
            }

            s.Append(property.Name).Append(':');
            Shape(s, property.Type, depth + 1, visiting);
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

    public static readonly DiagnosticDescriptor MissingJson = new(
        "NWUI205", "Missing JSON metadata", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRegistration = new(
        "NWUI206", "Invalid server function registration", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
