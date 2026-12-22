using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NetWasm.UI.ServerFunctions.Generator;

internal enum DtoKind
{
    Boolean,
    Signed,
    Unsigned,
    Single,
    Double,
    Decimal,
    String,
    Enum,
    Bytes,
    Guid,
    DateTime,
    DateTimeOffset,
    DateOnly,
    TimeOnly,
    TimeSpan,
    Nullable,
    Sequence,
    Dictionary,
    Object,
}

/// <summary>How a sequence is walked when written: by index, by count and enumerator, or copied first.</summary>
internal enum SequenceKind
{
    Array,
    Indexed,
    Counted,
    Enumerable,
}

internal enum MemberRead
{
    /// <summary>Written but not read: no public setter and no constructor parameter.</summary>
    Ignore,
    Constructor,
    Initializer,
    Setter,
}

/// <summary>A type a generated codec reads and writes. Holds no symbols, so it can outlive the compilation.</summary>
internal sealed class DtoType
{
    public DtoKind Kind;

    /// <summary>Fully qualified, without nullable reference annotations.</summary>
    public string Type = "";

    /// <summary>The C# keyword of a number, or of an enum's underlying type.</summary>
    public string Number = "";

    public bool Reference;
    public DtoType? Element;
    public SequenceKind Sequence;
    public bool ToArray;
    public List<DtoMember> Members = new();
    public List<DtoMember> Constructor = new();

    // Assigned by CodecWriter.
    public int Id = -1;
    public bool Json;
    public bool MessagePack;

    public bool Composite => Kind is DtoKind.Sequence or DtoKind.Dictionary or DtoKind.Object;
}

internal sealed class DtoMember
{
    public string Name = "";
    public string JsonName = "";
    public DtoType Type = null!;
    public MemberRead Read;

    /// <summary>For a constructor parameter, the value when the data lacks it.</summary>
    public string Missing = "default";
}

/// <summary>
/// Reads the types of server function results into <see cref="DtoType"/>s: what the generated JSON and MessagePack
/// codecs support, following System.Text.Json's defaults (public properties, camelCase names, constructors).
/// </summary>
internal sealed class DtoBuilder
{
    private const string Stj = "System.Text.Json.Serialization.";

    private readonly Compilation compilation;
    private readonly Dictionary<ITypeSymbol, DtoType> types = new(SymbolEqualityComparer.Default);

    public DtoBuilder(Compilation compilation) => this.compilation = compilation;

    /// <summary>Why the last <see cref="Build"/> returned <c>null</c>.</summary>
    public string? Problem { get; private set; }

    public static readonly SymbolDisplayFormat KeyFormat = SymbolDisplayFormat.FullyQualifiedFormat;

    public DtoType? Build(ITypeSymbol type, string path)
    {
        Problem = null;
        var dto = Visit(type, path);
        if (dto is null)
        {
            // Half-read types are cached; drop them so a later result does not take one as supported.
            types.Clear();
        }

        return dto;
    }

    private DtoType? Fail(ITypeSymbol type, string path, string reason)
    {
        Problem ??= $"{path} is a {type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}, which generated codecs do not support: {reason}";
        return null;
    }

    private DtoType? Visit(ITypeSymbol type, string path)
    {
        type = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        if (types.TryGetValue(type, out var known))
        {
            return known;
        }

        var dto = new DtoType { Type = type.ToDisplayString(KeyFormat), Reference = type.IsReferenceType };
        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                dto.Kind = DtoKind.Boolean;
                return dto;
            case SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64:
                dto.Kind = DtoKind.Signed;
                dto.Number = Keyword(type.SpecialType);
                return dto;
            case SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64:
                dto.Kind = DtoKind.Unsigned;
                dto.Number = Keyword(type.SpecialType);
                return dto;
            case SpecialType.System_Single:
                dto.Kind = DtoKind.Single;
                return dto;
            case SpecialType.System_Double:
                dto.Kind = DtoKind.Double;
                return dto;
            case SpecialType.System_Decimal:
                dto.Kind = DtoKind.Decimal;
                return dto;
            case SpecialType.System_String:
                dto.Kind = DtoKind.String;
                return dto;
            case SpecialType.System_DateTime:
                dto.Kind = DtoKind.DateTime;
                return dto;
        }

        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
        {
            return Fail(type, path, "it is not accessible from this project.");
        }

        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank != 1)
            {
                return Fail(type, path, "multi-dimensional arrays are not supported; use T[][] or List<List<T>>.");
            }

            if (array.ElementType.SpecialType == SpecialType.System_Byte)
            {
                dto.Kind = DtoKind.Bytes;
                return dto;
            }

            dto.Kind = DtoKind.Sequence;
            dto.Sequence = SequenceKind.Array;
            dto.ToArray = true;
            types[type] = dto;
            dto.Element = Visit(array.ElementType, path + "[]");
            return dto.Element is null ? null : dto;
        }

        if (type is not INamedTypeSymbol named)
        {
            return Fail(type, path, "use a class, record, struct, enum, collection or primitive.");
        }

        if (named.TypeKind == TypeKind.Enum)
        {
            dto.Kind = DtoKind.Enum;
            dto.Number = Keyword(named.EnumUnderlyingType!.SpecialType);
            return HasAttribute(named, Stj + "JsonConverterAttribute")
                ? Fail(type, path, "it has a [JsonConverter]; generated codecs write enums as numbers.")
                : dto;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            dto.Kind = DtoKind.Nullable;
            dto.Element = Visit(named.TypeArguments[0], path);
            return dto.Element is null ? null : dto;
        }

        var ns = named.ContainingNamespace?.ToDisplayString() ?? "";
        if (ns == "System" && named.Arity == 0)
        {
            switch (named.Name)
            {
                case "Guid":
                    dto.Kind = DtoKind.Guid;
                    return dto;
                case "DateTimeOffset":
                    dto.Kind = DtoKind.DateTimeOffset;
                    return dto;
                case "DateOnly":
                    dto.Kind = DtoKind.DateOnly;
                    return dto;
                case "TimeOnly":
                    dto.Kind = DtoKind.TimeOnly;
                    return dto;
                case "TimeSpan":
                    dto.Kind = DtoKind.TimeSpan;
                    return dto;
            }
        }

        if (ns == "System.Collections.Generic" && named.IsGenericType)
        {
            var definition = named.OriginalDefinition.MetadataName;
            switch (definition)
            {
                case "List`1" or "IList`1" or "IReadOnlyList`1":
                    return Sequence(dto, named, SequenceKind.Indexed, path);
                case "ICollection`1" or "IReadOnlyCollection`1":
                    return Sequence(dto, named, SequenceKind.Counted, path);
                case "IEnumerable`1":
                    return Sequence(dto, named, SequenceKind.Enumerable, path);
                case "Dictionary`2" or "IDictionary`2" or "IReadOnlyDictionary`2":
                    if (named.TypeArguments[0].SpecialType != SpecialType.System_String)
                    {
                        return Fail(type, path, "dictionary keys must be strings.");
                    }

                    dto.Kind = DtoKind.Dictionary;
                    types[type] = dto;
                    dto.Element = Visit(named.TypeArguments[1], path + "[key]");
                    return dto.Element is null ? null : dto;
            }
        }

        if (ns == "System" || ns.StartsWith("System.", System.StringComparison.Ordinal) || ns == "Microsoft" || ns.StartsWith("Microsoft.", System.StringComparison.Ordinal))
        {
            return Fail(type, path, "framework types other than primitives, Guid, dates, times and List, Dictionary and their interfaces are not supported.");
        }

        if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || named.IsAbstract || named.IsRefLikeType || named.IsUnboundGenericType)
        {
            return Fail(type, path, "interfaces, abstract classes and polymorphic results need a JsonSerializerContext.");
        }

        if (HasAttribute(named, Stj + "JsonConverterAttribute") || HasAttribute(named, Stj + "JsonPolymorphicAttribute") || HasAttribute(named, Stj + "JsonDerivedTypeAttribute"))
        {
            return Fail(type, path, "it has a custom converter or is polymorphic.");
        }

        return Object(dto, named, path);
    }

    private DtoType? Sequence(DtoType dto, INamedTypeSymbol named, SequenceKind kind, string path)
    {
        dto.Kind = DtoKind.Sequence;
        dto.Sequence = kind;
        types[named] = dto;
        dto.Element = Visit(named.TypeArguments[0], path + "[]");
        return dto.Element is null ? null : dto;
    }

    private DtoType? Object(DtoType dto, INamedTypeSymbol named, string path)
    {
        dto.Kind = DtoKind.Object;
        types[named] = dto;
        var properties = DtoMembers.Properties(named);
        var byName = new Dictionary<string, (IPropertySymbol Property, DtoMember Member)>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var (property, json) in properties)
        {
            if (HasAttribute(property, Stj + "JsonConverterAttribute") || HasAttribute(property, Stj + "JsonExtensionDataAttribute"))
            {
                return Fail(property.Type, path + "." + property.Name, "it has a [JsonConverter] or [JsonExtensionData].");
            }

            var type = Visit(property.Type, path + "." + property.Name);
            if (type is null)
            {
                return null;
            }

            var member = new DtoMember { Name = ContractReader.Escape(property.Name), JsonName = json, Type = type };
            dto.Members.Add(member);
            if (!byName.ContainsKey(property.Name))
            {
                byName.Add(property.Name, (property, member));
            }
        }

        var constructor = Constructor(named);
        if (constructor is null)
        {
            return Fail(named, path, "it needs a public parameterless constructor, a single public constructor, or one marked [JsonConstructor].");
        }

        if (!compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly))
        {
            return Fail(named, path, "its [JsonConstructor] is not accessible from this project.");
        }

        foreach (var parameter in constructor.Parameters)
        {
            if (parameter.RefKind != RefKind.None || !byName.TryGetValue(parameter.Name, out var match)
                || !SymbolEqualityComparer.Default.Equals(match.Property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated))
                || match.Member.Read == MemberRead.Constructor)
            {
                return Fail(named, path, $"the constructor parameter '{parameter.Name}' must match a public property of the same type (ignoring case).");
            }

            match.Member.Read = MemberRead.Constructor;
            match.Member.Missing = Missing(parameter);
            dto.Constructor.Add(match.Member);
        }

        foreach (var (property, member) in byName.Values)
        {
            if (member.Read == MemberRead.Constructor)
            {
                continue;
            }

            if (property.SetMethod is { DeclaredAccessibility: Accessibility.Public } set)
            {
                member.Read = set.IsInitOnly || property.IsRequired ? MemberRead.Initializer : MemberRead.Setter;
            }
            else if (property.IsRequired)
            {
                return Fail(named, path, $"the required property '{property.Name}' has no public setter.");
            }
        }

        return dto;
    }

    // System.Text.Json's choice: [JsonConstructor], else a public parameterless constructor, else the only public one.
    // A struct with one public constructor uses it, since its implicit parameterless one would leave get-only properties empty.
    private static IMethodSymbol? Constructor(INamedTypeSymbol type)
    {
        var marked = type.InstanceConstructors.FirstOrDefault(static c => HasAttribute(c, Stj + "JsonConstructorAttribute"));
        if (marked is not null)
        {
            return marked;
        }

        var candidates = type.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public && !IsCopyConstructor(c, type))
            .ToList();
        var explicitParameterless = candidates.FirstOrDefault(static c => c.Parameters.Length == 0 && !c.IsImplicitlyDeclared);
        if (explicitParameterless is not null)
        {
            return explicitParameterless;
        }

        var parameterized = candidates.Where(static c => c.Parameters.Length > 0).ToList();
        if (type.IsValueType && parameterized.Count == 1)
        {
            return parameterized[0];
        }

        var parameterless = candidates.FirstOrDefault(static c => c.Parameters.Length == 0);
        if (parameterless is not null)
        {
            return parameterless;
        }

        return parameterized.Count == 1 ? parameterized[0] : null;
    }

    private static bool IsCopyConstructor(IMethodSymbol constructor, INamedTypeSymbol type) =>
        constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), type);

    private static string Missing(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue is null)
        {
            return "default";
        }

        var value = parameter.ExplicitDefaultValue;
        var literal = value switch
        {
            double d when double.IsNaN(d) || double.IsInfinity(d) => null,
            float f when float.IsNaN(f) || float.IsInfinity(f) => null,
            _ => SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false),
        };

        if (literal is null)
        {
            return "default";
        }

        var type = parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(KeyFormat);
        return "(" + type + ")(" + literal + ")";
    }

    private static string Keyword(SpecialType type) => type switch
    {
        SpecialType.System_SByte => "sbyte",
        SpecialType.System_Int16 => "short",
        SpecialType.System_Int32 => "int",
        SpecialType.System_Int64 => "long",
        SpecialType.System_Byte => "byte",
        SpecialType.System_UInt16 => "ushort",
        SpecialType.System_UInt32 => "uint",
        _ => "ulong",
    };

    public static bool HasAttribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == name);
}

/// <summary>The properties System.Text.Json writes for a type, with their JSON names, base class first.</summary>
internal static class DtoMembers
{
    public static List<(IPropertySymbol Property, string JsonName)> Properties(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var t = type; t is not null && t.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); t = t.BaseType)
        {
            chain.Add(t);
        }

        // System.Text.Json's order: the most derived type's properties first (an override or a hiding property replaces the
        // base one), then each base type's, then a stable sort by [JsonPropertyOrder].
        var result = new List<IPropertySymbol>();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var declaring in chain)
        {
            foreach (var member in declaring.GetMembers())
            {
                if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property || !seen.Add(property.Name))
                {
                    continue;
                }

                if (property is { DeclaredAccessibility: Accessibility.Public, GetMethod.DeclaredAccessibility: Accessibility.Public }
                    && !property.Type.IsRefLikeType)
                {
                    result.Add(property);
                }
            }
        }

        var properties = new List<(IPropertySymbol Property, string JsonName, int Order, int Index)>(result.Count);
        foreach (var property in result)
        {
            if (!Ignored(property))
            {
                properties.Add((property, JsonName(property), Order(property), properties.Count));
            }
        }

        properties.Sort(static (a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Index.CompareTo(b.Index));
        return properties.ConvertAll(static p => (p.Property, p.JsonName));
    }

    private static bool Ignored(IPropertySymbol property)
    {
        foreach (var a in property.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() != "System.Text.Json.Serialization.JsonIgnoreAttribute")
            {
                continue;
            }

            foreach (var named in a.NamedArguments)
            {
                // JsonIgnoreCondition.Always is 1; Never and the WhenWriting… conditions still read the property.
                if (named.Key == "Condition" && named.Value.Value is int condition)
                {
                    return condition == 1;
                }
            }

            return true;
        }

        return false;
    }

    private static string JsonName(IPropertySymbol property)
    {
        foreach (var a in property.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute"
                && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is string name)
            {
                return name;
            }
        }

        return CamelCase(property.Name);
    }

    private static int Order(IPropertySymbol property)
    {
        foreach (var a in property.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyOrderAttribute"
                && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int order)
            {
                return order;
            }
        }

        return 0;
    }

    // JsonNamingPolicy.CamelCase: lower-cases the leading run of capitals, but not the last one before a lower-case
    // letter (URLValue -> urlValue, ID -> id).
    public static string CamelCase(string name)
    {
        if (name.Length == 0 || !char.IsUpper(name[0]))
        {
            return name;
        }

        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (i == 1 && !char.IsUpper(chars[i]))
            {
                break;
            }

            var hasNext = i + 1 < chars.Length;
            if (i > 0 && hasNext && !char.IsUpper(chars[i + 1]))
            {
                if (chars[i + 1] == ' ')
                {
                    chars[i] = char.ToLowerInvariant(chars[i]);
                }

                break;
            }

            chars[i] = char.ToLowerInvariant(chars[i]);
        }

        return new string(chars);
    }
}
