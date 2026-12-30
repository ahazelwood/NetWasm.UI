using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace NetWasm.UI.Generator;

/// <summary>
/// The type of a component property that a literal attribute value converts to, as in Blazor:
/// <c>&lt;PopoverContent SideOffset="4" AvoidCollisions="true"&gt;</c> passes <c>4</c> and <c>true</c>, and
/// <c>Placement="Bottom"</c> passes the enum member. The generator reads the property's type from the compilation (see
/// <see cref="TemplateCompiler.CompileWithTypes"/>, with declarations of the components written as templates), so
/// components from other assemblies and <c>.nwui</c> components work too, and a value that doesn't convert is a build
/// error on the template line. Strings, and types not listed here, keep the text as it is. Only with
/// <c>NetWasmUIModelBinding</c> on: without it no template needs the compilation, and every literal is a string.
/// </summary>
internal sealed class LiteralType : System.IEquatable<LiteralType>
{
    private readonly SpecialType special;
    private readonly string? enumType;
    private readonly string[]? members;

    private LiteralType(SpecialType special, string name, string? enumType = null, string[]? members = null)
    {
        this.special = special;
        Name = name;
        this.enumType = enumType;
        this.members = members;
    }

    public bool Equals(LiteralType? other) =>
        other is not null && special == other.special && Name == other.Name && enumType == other.enumType
        && (members is null ? other.members is null : other.members is not null && members.SequenceEqual(other.members));

    public override bool Equals(object? obj) => Equals(obj as LiteralType);

    public override int GetHashCode() => Name.GetHashCode();

    /// <summary>The type as the error messages name it: <c>int</c>, <c>bool</c>, <c>Shade</c>.</summary>
    public string Name { get; }

    /// <summary>
    /// The literal type of a property of type <paramref name="type"/>: the type itself, or the <c>T</c> of a
    /// <c>Prop&lt;T&gt;</c> or <c>T?</c> (a literal converts to either). Null for a string or a type with no literal
    /// form, whose value stays text.
    /// </summary>
    public static LiteralType? Of(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } prop
            && prop.OriginalDefinition.ToDisplayString() == "NetWasm.UI.Prop<T>")
        {
            type = prop.TypeArguments[0];
        }

        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        if (type is null)
        {
            return null;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            var names = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst).Select(f => f.Name).ToArray();
            return new LiteralType(SpecialType.None, type.Name, type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), names);
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean => new LiteralType(type.SpecialType, "bool"),
            SpecialType.System_Byte => new LiteralType(type.SpecialType, "byte"),
            SpecialType.System_Int16 => new LiteralType(type.SpecialType, "short"),
            SpecialType.System_Int32 => new LiteralType(type.SpecialType, "int"),
            SpecialType.System_Int64 => new LiteralType(type.SpecialType, "long"),
            SpecialType.System_Single => new LiteralType(type.SpecialType, "float"),
            SpecialType.System_Double => new LiteralType(type.SpecialType, "double"),
            SpecialType.System_Decimal => new LiteralType(type.SpecialType, "decimal"),
            _ => null,
        };
    }

    /// <summary>
    /// Whether a literal value could be of a non-string type: <c>true</c>/<c>false</c>, a number, or a name (an enum
    /// member, or members joined by commas). Only templates with such values on a component need the compilation.
    /// </summary>
    public static bool MayConvert(string value)
    {
        var text = value.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        var c = text[0];
        if (c is '-' or '+' or '.' || (c >= '0' && c <= '9'))
        {
            return true;
        }

        foreach (var part in text.Split(','))
        {
            var name = part.Trim();
            if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_') || !name.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The C# constant for <paramref name="value"/>: <c>2</c>, <c>2L</c>, <c>0.5d</c>, <c>true</c>,
    /// <c>global::Ns.Shade.Red</c>. Numbers are read in the invariant culture, as everywhere in templates. Throws a
    /// template error naming the property when the value doesn't convert.
    /// </summary>
    public string Emit(string value, string property, int start, int length)
    {
        var text = value.Trim();
        var inv = CultureInfo.InvariantCulture;
        string? result = special switch
        {
            SpecialType.System_Boolean => bool.TryParse(text, out var b) ? (b ? "true" : "false") : null,
            SpecialType.System_Byte => byte.TryParse(text, NumberStyles.Integer, inv, out var n) ? "(byte)" + n.ToString(inv) : null,
            SpecialType.System_Int16 => short.TryParse(text, NumberStyles.Integer, inv, out var n) ? "(short)" + Parenthesize(n.ToString(inv)) : null,
            SpecialType.System_Int32 => int.TryParse(text, NumberStyles.Integer, inv, out var n) ? Parenthesize(n.ToString(inv)) : null,
            SpecialType.System_Int64 => long.TryParse(text, NumberStyles.Integer, inv, out var n) ? Parenthesize(n.ToString(inv) + "L") : null,
            SpecialType.System_Single => float.TryParse(text, NumberStyles.Float, inv, out var n) && !float.IsInfinity(n) && !float.IsNaN(n)
                ? Parenthesize(n.ToString("R", inv) + "f") : null,
            SpecialType.System_Double => double.TryParse(text, NumberStyles.Float, inv, out var n) && !double.IsInfinity(n) && !double.IsNaN(n)
                ? Parenthesize(n.ToString("R", inv) + "d") : null,
            SpecialType.System_Decimal => decimal.TryParse(text, NumberStyles.Float, inv, out var n) ? Parenthesize(n.ToString(inv) + "m") : null,
            _ => EnumValue(text),
        };

        if (result is not null)
        {
            return result;
        }

        var hint = special switch
        {
            SpecialType.System_Boolean => " Use true or false.",
            SpecialType.None => $" Use one of: {string.Join(", ", members!)}.",
            _ => " Numbers are written as in C#, with a '.' for decimals.",
        };
        throw new TemplateException(
            "NWUI001",
            $"'{property}' is {("aeiouAEIOU".IndexOf(Name[0]) >= 0 ? "an" : "a")} {Name}: \"{value}\" isn't one.{hint} Write {property}=\"@(…)\" for a C# expression.",
            start,
            length);
    }

    // An enum member, or flags members joined by commas ("Bold, Italic"), as Enum.Parse reads them.
    private string? EnumValue(string text)
    {
        var parts = new List<string>();
        foreach (var part in text.Split(','))
        {
            var name = part.Trim();
            if (!members!.Contains(name))
            {
                return null;
            }

            parts.Add(enumType + "." + name);
        }

        return parts.Count == 1 ? parts[0] : "(" + string.Join(" | ", parts) + ")";
    }

    // A negative number is parenthesized, so the constant reads the same wherever it lands.
    private static string Parenthesize(string number) => number.StartsWith("-", System.StringComparison.Ordinal) ? "(" + number + ")" : number;
}
