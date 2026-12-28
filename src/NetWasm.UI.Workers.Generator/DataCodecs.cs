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

    public DataCodecs(Compilation compilation) => this.compilation = compilation;

    /// <summary>Why the last <see cref="Add"/> returned null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The methods, for the class whose code calls them. Oblivious to nullability, as they pass values on as they are.</summary>
    public string Source => source.Length == 0 ? string.Empty : "\n#nullable disable\n" + source + "#nullable enable\n";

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
                .Append("            return ").Append(codec.Read).Append(";\n        }\n\n");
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
        return Fill(codec, type) ? codec : null;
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
                return codec.Call("Int", "unchecked((long)", "unchecked((" + codec.Type + ")");
            }

            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return Nullable(codec, named.TypeArguments[0]);
            }

            var ns = named.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            if (ns == "System.Collections.Generic" && named.MetadataName is "List`1" or "IList`1" or "IReadOnlyList`1")
            {
                return Sequence(codec, named.TypeArguments[0], "Count", "global::System.Collections.Generic.List<" + named.TypeArguments[0].ToDisplayString(Fq) + ">");
            }

            if (ns != "System" && !ns.StartsWith("System.", System.StringComparison.Ordinal)
                && named.TypeKind is TypeKind.Class or TypeKind.Struct && !named.IsAbstract && !named.IsRefLikeType)
            {
                return Object(codec, named);
            }
        }

        Fail(type, "does not cross natively, and isn't a type whose public properties can be sent one by one");
        return false;
    }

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
            "            var n = (int)r.Int();\n            if (n < 0)\n            {\n                return null;\n            }\n\n            var v = " + create + ";\n" +
            "            for (var i = 0; i < n; i++)\n            {\n                " + (list is null ? "v[i] = " + element.Read : "v.Add(" + element.Read + ")") + ";\n            }\n\n            return v;\n",
            "[" + element.Shape + "]");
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
        var values = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        var shape = new StringBuilder("{");
        if (type.IsReferenceType)
        {
            write.Append("            w.Bool(v is not null);\n            if (v is null)\n            {\n                return;\n            }\n\n");
            read.Append("            if (!r.Bool())\n            {\n                return null;\n            }\n\n");
        }

        foreach (var property in properties)
        {
            var given = constructor.Parameters.Any(p => string.Equals(p.Name, property.Name, System.StringComparison.OrdinalIgnoreCase));
            var settable = property.SetMethod is { DeclaredAccessibility: Accessibility.Public };
            if (!given && !settable)
            {
                if (property.IsRequired)
                {
                    Fail(type, "has the required property '" + property.Name + "' without a public setter");
                    return false;
                }

                continue; // computed from the others
            }

            if (Visit(property.Type) is not { } codecOf)
            {
                return false;
            }

            var name = "p" + values.Count;
            values[property.Name] = name;
            write.Append("            ").Append(codecOf.Write("v." + Escape(property.Name))).Append(";\n");
            read.Append("            var ").Append(name).Append(" = ").Append(codecOf.Read).Append(";\n");
            shape.Append(property.Name).Append(':').Append(codecOf.Shape).Append(',');
            if (!given)
            {
                set.Add(Escape(property.Name) + " = " + name);
            }
        }

        read.Append("            return new ").Append(codec.Type).Append('(').Append(string.Join(", ", constructor.Parameters.Select(p => values[p.Name]))).Append(')');
        if (set.Count > 0)
        {
            read.Append(" { ").Append(string.Join(", ", set)).Append(" }");
        }

        Methods(codec, write.ToString(), read.Append(";\n").ToString(), shape.Append('}').ToString());
        return true;
    }

    private void Methods(Codec codec, string write, string read, string shape)
    {
        source.Append("        private static void __write").Append(codec.Id).Append('(').Append(Ns).Append("WorkerWriter w, ").Append(codec.Type).Append(" v)\n        {\n")
            .Append(write).Append("        }\n\n        private static ").Append(codec.Type).Append(" __read").Append(codec.Id).Append('(').Append(Ns).Append("WorkerReader r)\n        {\n")
            .Append(read).Append("        }\n\n");
        codec.Own(shape);
    }

    // The public properties with a public getter, a base class's first; one that hides or overrides another replaces it.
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

        return result;
    }

    // [JsonIgnore], for a type that is also sent as JSON elsewhere. With a condition other than Always (1), the property counts.
    private static bool Ignores(AttributeData attribute) =>
        attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute"
        && attribute.NamedArguments.All(static a => a.Key != "Condition" || a.Value.Value is 1);

    // One that takes nothing, unless a struct has another: its own then leaves get-only properties empty.
    private static IMethodSymbol? Constructor(INamedTypeSymbol type, List<IPropertySymbol> properties)
    {
        var usable = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.All(p => p.RefKind == RefKind.None
            && properties.Any(x => string.Equals(x.Name, p.Name, System.StringComparison.OrdinalIgnoreCase)
                && SymbolEqualityComparer.Default.Equals(x.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), p.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated))))).ToList();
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

        /// <summary>The names and types of the members, all the way down; empty until the type was read.</summary>
        public string Shape { get; private set; } = string.Empty;

        public string Read { get; private set; } = string.Empty;

        public string Write(string value) => before + value + after;

        /// <summary>A type that a method of WorkerWriter and WorkerReader handles, with the start of a cast to and from what it takes.</summary>
        public bool Call(string method, string to, string from)
        {
            before = "w." + method + "(" + to;
            after = to.Length > 0 ? "))" : ")";
            Read = from.Length > 0 ? from + "r." + method + "())" : "r." + method + "()";
            Shape = Type;
            return true;
        }

        /// <summary>A type with methods of its own.</summary>
        public void Own(string shape)
        {
            before = "__write" + Id + "(w, ";
            after = ")";
            Read = "__read" + Id + "(r)";
            Shape = shape;
        }
    }
}
