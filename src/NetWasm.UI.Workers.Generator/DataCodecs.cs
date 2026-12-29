using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NetWasm.UI.Workers.Generator;

/// <summary>
/// Writes the methods that send the types of contracts without a <c>JsonContext</c> as bytes: one that writes and one that
/// reads per type, both walking its public properties in the same order. The app and the worker get the same code from the
/// same contract, so no names are sent and System.Text.Json isn't needed.
/// </summary>
internal sealed class DataCodecs
{
    private const string Ns = "global::NetWasm.UI.Workers.";

    private static readonly SymbolDisplayFormat Fq = SymbolDisplayFormat.FullyQualifiedFormat;

    private readonly Compilation compilation;
    private readonly Dictionary<ITypeSymbol, Codec> codecs = new(SymbolEqualityComparer.Default);
    private readonly StringBuilder source = new();
    private readonly HashSet<int> roots = new();
    private int depth;

    public DataCodecs(Compilation compilation) => this.compilation = compilation;

    /// <summary>Why the last <see cref="Add"/> returned null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The methods, for the class whose code calls them. Oblivious to nullability, as they pass values on as they are.</summary>
    public string Source => source.Length == 0 ? string.Empty : "\n#nullable disable\n#pragma warning disable CS0612, CS0618\n" + source + "#pragma warning restore CS0612, CS0618\n#nullable enable\n";

    /// <summary>The number of the methods for a type a contract sends (<c>__send</c> and <c>__receive</c>), or null when it can't be.</summary>
    public int? Add(ITypeSymbol type)
    {
        Problem = null;
        if (Visit(type) is not { } codec)
        {
            return null;
        }

        if (roots.Add(codec.Id))
        {
            source.Append("        private static byte[] __send").Append(codec.Id).Append('(').Append(codec.Type).Append(" v)\n        {\n")
                .Append("            var w = new ").Append(Ns).Append("WorkerWriter(").Append(Hash(codec.Shape)).Append(");\n")
                .Append("            ").Append(codec.Write("v")).Append(";\n            return w.ToArray();\n        }\n\n")
                .Append("        private static ").Append(codec.Type).Append(" __receive").Append(codec.Id).Append("(byte[] data)\n        {\n")
                .Append("            var r = new ").Append(Ns).Append("WorkerReader(data, ").Append(Hash(codec.Shape)).Append(");\n")
                .Append("            var v = ").Append(codec.Read).Append(";\n            r.End();\n            return v;\n        }\n\n");
        }

        return codec.Id;
    }

    private Codec? Fail(ITypeSymbol type, string reason)
    {
        Problem ??= $"'{type.ToDisplayString()}' {reason}; set [WorkerContract(JsonContext = typeof(...))] to a JsonSerializerContext that lists the contract's types.";
        return null;
    }

    private Codec? Visit(ITypeSymbol type)
    {
        type = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        if (codecs.TryGetValue(type, out var known))
        {
            // Still being read, so it contains itself: writing one that forms a cycle would never end.
            return known.Shape.Length == 0 ? Fail(type, "contains itself") : known;
        }

        var codec = new Codec(codecs.Count, type.ToDisplayString(Fq));
        codecs[type] = codec;

        // class A<T> { A<A<T>> } never repeats a type and never ends.
        if (depth == 16)
        {
            return Fail(type, "is nested too deeply");
        }

        depth++;
        var filled = Fill(codec, type);
        depth--;
        return filled ? codec : null;
    }

    private bool Fill(Codec codec, ITypeSymbol type)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                return codec.Call("Bool", string.Empty, string.Empty);
            case SpecialType.System_Single:
                return codec.Call("Single", string.Empty, string.Empty);
            case SpecialType.System_Double:
                return codec.Call("Double", string.Empty, string.Empty);
            case SpecialType.System_String:
                return codec.Call("String", string.Empty, string.Empty);
            case SpecialType.System_Char or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16
                or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64:
                return codec.Call("Int", "unchecked((long)", "unchecked((" + codec.Type + ")");
            case SpecialType.System_Decimal:
                return codec.Call("Decimal", string.Empty, string.Empty);
            case SpecialType.System_DateTime:
                return codec.Call("DateTime", string.Empty, string.Empty);
        }

        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
        {
            Fail(type, "is not accessible from this project");
            return false;
        }

        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank == 1 && array.ElementType.SpecialType == SpecialType.System_Byte)
            {
                return codec.Call("Bytes", string.Empty, string.Empty);
            }

            if (array.Rank == 1)
            {
                return Sequence(codec, array.ElementType, "Length", null);
            }
        }

        if (type is INamedTypeSymbol named)
        {
            if (named.TypeKind == TypeKind.Enum)
            {
                // The values too: a number stands for another name when the members change.
                return codec.Call("Int", "unchecked((long)", "unchecked((" + codec.Type + ")",
                    string.Concat(named.GetMembers().OfType<IFieldSymbol>().Where(static f => f.HasConstantValue).Select(static f => "|" + f.Name + "=" + f.ConstantValue)));
            }

            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return Nullable(codec, named.TypeArguments[0]);
            }

            var ns = named.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            if (ns == "System" && named.MetadataName is "DateTimeOffset" or "DateOnly" or "TimeOnly" or "Guid")
            {
                return codec.Call(named.MetadataName, string.Empty, string.Empty);
            }

            if (ns == "System" && named.MetadataName == "TimeSpan")
            {
                return codec.Ticks();
            }

            if (ns == "System.Collections.Generic" && named.MetadataName is "Dictionary`2" or "IDictionary`2" or "IReadOnlyDictionary`2")
            {
                return Entries(codec, named.TypeArguments[0], named.TypeArguments[1]);
            }

            if (ns == "System.Collections.Generic" && named.MetadataName is "List`1" or "IList`1" or "IReadOnlyList`1")
            {
                return Sequence(codec, named.TypeArguments[0], "Count", "global::System.Collections.Generic.List<" + named.TypeArguments[0].ToDisplayString(Fq) + ">");
            }

            if (!InSystem(named) && named.TypeKind is TypeKind.Class or TypeKind.Struct && !named.IsAbstract && !named.IsRefLikeType)
            {
                // What these hold isn't in their public properties, or not only.
                if (named.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
                {
                    Fail(type, "is a collection of its own, whose elements would be lost");
                    return false;
                }

                for (var t = named.BaseType; t is not null; t = t.BaseType)
                {
                    if (InSystem(t) && t.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType))
                    {
                        Fail(type, "derives from '" + t.ToDisplayString() + "', whose data would be lost");
                        return false;
                    }
                }

                return Object(codec, named);
            }
        }

        Fail(type, "does not cross natively, and isn't a type whose public properties can be sent one by one");
        return false;
    }

    private static bool InSystem(INamedTypeSymbol type) =>
        type.ContainingNamespace?.ToDisplayString() is { } ns && (ns == "System" || ns.StartsWith("System.", System.StringComparison.Ordinal));

    private bool Nullable(Codec codec, ITypeSymbol valueType)
    {
        if (Visit(valueType) is not { } value)
        {
            return false;
        }

        Methods(
            codec,
            "            w.Bool(v.HasValue);\n            if (v.HasValue)\n            {\n                " + value.Write("v.Value") + ";\n            }\n",
            "            return r.Bool() ? " + value.Read + " : (" + codec.Type + ")null;\n",
            value.Shape + "?");
        return true;
    }

    private bool Sequence(Codec codec, ITypeSymbol elementType, string count, string? list)
    {
        if (Visit(elementType) is not { } element)
        {
            return false;
        }

        // An array of arrays is new T[n][]: the length goes before the element's own brackets.
        var name = element.Type.Length;
        while (list is null && name > 1 && element.Type[name - 1] == ']')
        {
            name -= 2;
        }

        var create = "new " + (list is null ? element.Type.Insert(name, "[n]") : list + "(n)");
        Methods(
            codec,
            "            w.Int(v is null ? -1 : v." + count + ");\n            for (var i = 0; v is not null && i < v." + count + "; i++)\n            {\n                " + element.Write("v[i]") + ";\n            }\n",
            "            var n = r.Count();\n            if (n < 0)\n            {\n                return null;\n            }\n\n            var v = " + create + ";\n" +
            "            for (var i = 0; i < n; i++)\n            {\n                " + (list is null ? "v[i] = " + element.Read : "v.Add(" + element.Read + ")") + ";\n            }\n\n            return v;\n",
            "[" + element.Shape + "]");
        return true;
    }

    private bool Entries(Codec codec, ITypeSymbol keyType, ITypeSymbol valueType)
    {
        if (Visit(keyType) is not { } key || Visit(valueType) is not { } value)
        {
            return false;
        }

        Methods(
            codec,
            "            w.Int(v is null ? -1 : v.Count);\n            if (v is null)\n            {\n                return;\n            }\n\n" +
            "            foreach (var e in v)\n            {\n                " + key.Write("e.Key") + ";\n                " + value.Write("e.Value") + ";\n            }\n",
            "            var n = r.Count();\n            if (n < 0)\n            {\n                return null;\n            }\n\n" +
            "            var v = new global::System.Collections.Generic.Dictionary<" + key.Type + ", " + value.Type + ">(n);\n" +
            "            for (var i = 0; i < n; i++)\n            {\n                r.Add(v, " + key.Read + ", " + value.Read + ");\n            }\n\n            return v;\n",
            "[" + key.Shape + "=" + value.Shape + "]");
        return true;
    }

    private bool Object(Codec codec, INamedTypeSymbol type)
    {
        var properties = Properties(type);
        var constructor = Constructor(type, properties);
        if (constructor is null)
        {
            Fail(type, "needs a public constructor that takes nothing, or one whose parameters are its public properties");
            return false;
        }

        var write = new StringBuilder();
        var read = new StringBuilder();
        var set = new List<string>();
        var values = new Dictionary<IPropertySymbol, string>(SymbolEqualityComparer.Default);
        var given = constructor.Parameters.Select(p => Match(p, properties)!).ToList();
        var setsRequired = constructor.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
        var obsolete = IsObsolete(constructor);
        var shape = new StringBuilder("{");
        if (type.IsReferenceType)
        {
            shape.Insert(0, '?'); // the byte for null, which a struct doesn't have
            write.Append("            w.Bool(v is not null);\n            if (v is null)\n            {\n                return;\n            }\n\n");
            read.Append("            if (!r.Bool())\n            {\n                return null;\n            }\n\n");
        }

        foreach (var property in properties)
        {
            var passed = given.Contains(property, SymbolEqualityComparer.Default);
            if (!passed && property.SetMethod is not { DeclaredAccessibility: Accessibility.Public })
            {
                continue; // computed from the others
            }

            if (Hidden(type, property))
            {
                Fail(type, "has the property '" + property.Name + "', which another member hides");
                return false;
            }

            if (Visit(property.Type) is not { } codecOf)
            {
                return false;
            }

            var name = "p" + values.Count;
            values[property] = name;
            obsolete |= IsObsolete(property);
            write.Append("            ").Append(codecOf.Write("v." + Escape(property.Name))).Append(";\n");
            read.Append("            var ").Append(name).Append(" = ").Append(codecOf.Read).Append(";\n");
            shape.Append(property.Name).Append(':').Append(codecOf.Shape).Append(',');
            if (!passed || (property.IsRequired && !setsRequired))
            {
                set.Add(Escape(property.Name) + " = " + name);
            }
        }

        if (Lost(type, properties, values) is { } lost)
        {
            Fail(type, "has the member '" + lost.Name + "', which JSON keeps and which is not a public property that can be read and set");
            return false;
        }

        if (values.Count == 0)
        {
            Fail(type, "has no public property that can be read and set");
            return false;
        }

        // Without this, the generated code would not compile.
        if (!setsRequired && Required(type).FirstOrDefault(m => m is not IPropertySymbol p || !values.ContainsKey(p)) is { } missing)
        {
            Fail(type, "has the required member '" + missing.Name + "', which is not a public property that can be read and set");
            return false;
        }

        read.Append("            return new ").Append(codec.Type).Append('(').Append(string.Join(", ", given.Select(p => values[p]))).Append(')');
        if (set.Count > 0)
        {
            read.Append(" { ").Append(string.Join(", ", set)).Append(" }");
        }

        Methods(codec, write.ToString(), read.Append(";\n").ToString(), shape.Append('}').ToString(), obsolete);
        return true;
    }

    // Obsolete code may use what is obsolete, also where that is an error, which no pragma turns off.
    private void Methods(Codec codec, string write, string read, string shape, bool obsolete = false)
    {
        var attribute = obsolete ? "        [global::System.Obsolete]\n" : string.Empty;
        source.Append(attribute).Append("        private static void __write").Append(codec.Id).Append('(').Append(Ns).Append("WorkerWriter w, ").Append(codec.Type).Append(" v)\n        {\n")
            .Append(write).Append("        }\n\n").Append(attribute).Append("        private static ").Append(codec.Type).Append(" __read").Append(codec.Id).Append('(').Append(Ns).Append("WorkerReader r)\n        {\n")
            .Append(read).Append("        }\n\n");
        codec.Own(shape);
    }

    // The property a constructor's parameter sets: the one of its name, or else one that differs only in case.
    private static IPropertySymbol? Match(IParameterSymbol parameter, List<IPropertySymbol> properties)
    {
        var property = properties.FirstOrDefault(x => x.Name == parameter.Name)
            ?? properties.FirstOrDefault(x => string.Equals(x.Name, parameter.Name, System.StringComparison.OrdinalIgnoreCase));
        return property is not null && parameter.RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type) ? property : null;
    }

    // The required members; of one that is overridden, only the override.
    private static IEnumerable<ISymbol> Required(INamedTypeSymbol type)
    {
        var seen = new HashSet<string>();
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true } && seen.Add(member.Name))
                {
                    yield return member;
                }
            }
        }
    }

    // Whether v.Name means another member in the generated code: a static one, a field or a method of a derived class.
    private bool Hidden(INamedTypeSymbol type, IPropertySymbol property)
    {
        for (var t = type; t is not null && !SymbolEqualityComparer.Default.Equals(t, property.ContainingType); t = t.BaseType)
        {
            if (t.GetMembers(property.Name).Any(m => compilation.IsSymbolAccessibleWithin(m, compilation.Assembly)))
            {
                return true;
            }
        }

        return false;
    }

    // A member that System.Text.Json sets because an attribute says so, and that isn't sent: it would arrive empty.
    private static ISymbol? Lost(INamedTypeSymbol type, List<IPropertySymbol> properties, Dictionary<IPropertySymbol, string> sent)
    {
        var names = new HashSet<string>(sent.Keys.Select(static p => p.Name));
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol { SetMethod: not null } or IFieldSymbol { IsReadOnly: false } && !names.Contains(member.Name)
                    && member.GetAttributes().Any(static a => Is(a, "JsonInclude")) && !member.GetAttributes().Any(Ignores))
                {
                    return member;
                }
            }
        }

        return type.InstanceConstructors.FirstOrDefault(static c => c.GetAttributes().Any(static a => Is(a, "JsonConstructor")))?.Parameters
            .Select(p => Match(p, properties)).FirstOrDefault(p => p is not null && !sent.ContainsKey(p));
    }

    // Using an override also reports the attribute of what it overrides.
    private static bool IsObsolete(ISymbol? symbol)
    {
        for (; symbol is not null; symbol = (symbol as IPropertySymbol)?.OverriddenProperty)
        {
            if (symbol.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    // The public properties with a public getter; one that hides or overrides another replaces it. By name, as the app and
    // the worker can see the files of a partial class in a different order.
    private static List<IPropertySymbol> Properties(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var t = type; t is not null && t.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); t = t.BaseType)
        {
            chain.Add(t);
        }

        var seen = new HashSet<string>();
        var result = new List<IPropertySymbol>();
        foreach (var declaring in chain)
        {
            foreach (var member in declaring.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false } property && seen.Add(property.Name)
                    && property is { DeclaredAccessibility: Accessibility.Public, GetMethod.DeclaredAccessibility: Accessibility.Public }
                    && !property.GetAttributes().Any(Ignores))
                {
                    result.Add(property);
                }
            }
        }

        result.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    // [JsonIgnore], for a type that is also sent as JSON elsewhere. With a condition other than Always (1), the property counts.
    private static bool Ignores(AttributeData attribute) =>
        Is(attribute, "JsonIgnore")
        && attribute.NamedArguments.All(static a => a.Key != "Condition" || a.Value.Value is 1);

    private static bool Is(AttributeData attribute, string name) =>
        attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization." + name + "Attribute";

    // One that takes nothing, unless a struct has another: its own then leaves get-only properties empty.
    private static IMethodSymbol? Constructor(INamedTypeSymbol type, List<IPropertySymbol> properties)
    {
        var usable = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.All(p => Match(p, properties) is not null)).ToList();
        var empty = usable.FirstOrDefault(static c => c.Parameters.Length == 0);
        var full = usable.Where(static c => c.Parameters.Length > 0).ToList();
        return empty is not null && !(type.IsValueType && empty.IsImplicitlyDeclared && full.Count == 1) ? empty : full.Count == 1 ? full[0] : null;
    }

    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    // FNV-1a: string.GetHashCode differs from run to run.
    private static string Hash(string shape)
    {
        var hash = 2166136261;
        foreach (var c in shape)
        {
            hash = unchecked((hash ^ c) * 16777619);
        }

        return unchecked((int)hash).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class Codec
    {
        private string before = string.Empty;
        private string after = string.Empty;

        public Codec(int id, string type)
        {
            Id = id;
            Type = type;
        }

        public int Id { get; }

        public string Type { get; }

        /// <summary>Stands for the names and types of the members, all the way down; empty until the type was read.</summary>
        public string Shape { get; private set; } = string.Empty;

        public string Read { get; private set; } = string.Empty;

        public string Write(string value) => before + value + after;

        /// <summary>A type that a method of WorkerWriter and WorkerReader handles, with the start of a cast to and from what it takes.</summary>
        public bool Call(string method, string to, string from, string members = "")
        {
            before = "w." + method + "(" + to;
            after = to.Length > 0 ? "))" : ")";
            Read = from.Length > 0 ? from + "r." + method + "())" : "r." + method + "()";
            Shape = Type + members;
            return true;
        }

        /// <summary>A TimeSpan: any number of ticks is one.</summary>
        public bool Ticks()
        {
            before = "w.Int(";
            after = ".Ticks)";
            Read = "new " + Type + "(r.Int())";
            Shape = Type;
            return true;
        }

        /// <summary>A type with methods of its own.</summary>
        public void Own(string shape)
        {
            before = "__write" + Id + "(w, ";
            after = ")";
            Read = "__read" + Id + "(r)";
            Shape = Hash(shape); // it goes into the shape of every type that has this one
        }
    }
}
