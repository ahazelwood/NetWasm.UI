using System.Collections.Generic;
using System.Text;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>A property of a generic component whose type mentions one of its type parameters.</summary>
internal sealed class InferableProp
{
    public InferableProp(string type, bool reactive)
    {
        Type = type;
        Reactive = reactive;
    }

    /// <summary>
    /// The property's type, fully qualified so that it means the same in any file, with the component's own type
    /// parameter names. For a <c>Prop&lt;X&gt;</c> property, <c>X</c>.
    /// </summary>
    public string Type { get; }

    /// <summary>Whether the property is a <c>Prop&lt;X&gt;</c>, which a parent's <c>@expr</c> fills with a getter.</summary>
    public bool Reactive { get; }
}

/// <summary>
/// What a parent's template needs to know about a generic component: its type parameter names, and, so that a tag
/// can leave them out (<c>&lt;DataList Items="@names"&gt;</c>), how to infer them from the tag's attributes.
/// </summary>
/// <remarks>
/// C# infers type arguments for methods but not for <c>new</c>, so an inferred tag calls a generic method generated
/// in the parent (<c>__nwInfer0(names)</c>) that takes the attributes whose property types mention a type parameter.
/// That method's parameter types are written in the parent's file, so they must be fully qualified: from a C#
/// component they come from its symbols; from a template, only types built from well-known names (lists, signals,
/// delegates, slots, predefined types) can be qualified, and a property of any other type isn't used for inference.
/// </remarks>
internal sealed class GenericComponent
{
    // Separators of the serialized form; none can appear in a type name.
    private const char Field = '\u001f';
    private const char Item = '\u001e';
    private const char Part = '\u001d';

    public GenericComponent(string name, string[] typeParams)
    {
        Name = name;
        TypeParams = typeParams;
    }

    public string Name { get; }
    public string[] TypeParams { get; }

    /// <summary>The fully qualified <c>where</c> clauses, repeated on the generated method; empty for none.</summary>
    public string Constraints { get; set; } = string.Empty;

    /// <summary>False when a constraint couldn't be qualified, so no method can repeat it.</summary>
    public bool CanInfer { get; set; }

    /// <summary>
    /// Whether a component without type parameters, or a global alias, has the same name, for a library's component: a
    /// tag is then this one only when it gives a type argument.
    /// </summary>
    public bool SharesName { get; set; }

    /// <summary>The settable properties that mention a type parameter, by name.</summary>
    public Dictionary<string, InferableProp> Props { get; } = new(System.StringComparer.Ordinal);

    /// <summary>
    /// <c>required</c> members: an inferred tag must give them all, as attributes the generated method sets in its
    /// object initializer (see <see cref="Settable"/>).
    /// </summary>
    public HashSet<string> Required { get; } = new(System.StringComparer.Ordinal);

    /// <summary>
    /// Properties with an <c>init</c> accessor, of any type. An inferred tag can only set them in the generated
    /// method's object initializer, so each must be inferring (<see cref="Props"/>) or have a known type (<see cref="Settable"/>).
    /// </summary>
    public HashSet<string> InitOnly { get; } = new(System.StringComparer.Ordinal);

    /// <summary>
    /// Every settable instance property whose type can be written in the parent's file, by name, with its full type
    /// (a <c>Prop&lt;X&gt;</c> as such, unlike <see cref="Props"/>). An inferred tag passes each of its attributes and
    /// slots to the generated method as a parameter of that type, so the method sets them all in its object
    /// initializer, as an explicit tag does. A property missing here is set after construction instead.
    /// </summary>
    public Dictionary<string, string> Settable { get; } = new(System.StringComparer.Ordinal);

    /// <summary>One line: <c>Name\tT1\tT2</c>, then the inference data after a separator.</summary>
    public string Serialize()
    {
        var b = new StringBuilder(Name);
        foreach (var t in TypeParams)
        {
            b.Append('\t').Append(t);
        }

        b.Append(Field).Append(Constraints).Append(Field).Append(CanInfer ? '1' : '0').Append(Field);
        b.Append(string.Join("\t", new SortedSet<string>(Required, System.StringComparer.Ordinal))).Append(Field);
        var first = true;
        foreach (var p in new SortedDictionary<string, InferableProp>(Props, System.StringComparer.Ordinal))
        {
            b.Append(first ? string.Empty : Item.ToString()).Append(p.Key).Append(Part).Append(p.Value.Type).Append(Part).Append(p.Value.Reactive ? '1' : '0');
            first = false;
        }

        // Added last, so that a line written without them still reads.
        b.Append(Field).Append(string.Join("\t", new SortedSet<string>(InitOnly, System.StringComparer.Ordinal)));
        b.Append(Field);
        first = true;
        foreach (var p in new SortedDictionary<string, string>(Settable, System.StringComparer.Ordinal))
        {
            b.Append(first ? string.Empty : Item.ToString()).Append(p.Key).Append(Part).Append(p.Value);
            first = false;
        }

        if (SharesName)
        {
            b.Append(Field).Append('1');
        }

        return b.ToString();
    }

    /// <summary>
    /// Reads the lines of <see cref="Serialize"/> (a line may also be just <c>Name\tT1</c>, which knows no props).
    /// When two components share a simple name and differ, the name is dropped, as for injected constructors.
    /// </summary>
    public static Dictionary<string, GenericComponent> ParseAll(string? all)
    {
        var result = new Dictionary<string, GenericComponent>(System.StringComparer.Ordinal);
        if (string.IsNullOrEmpty(all))
        {
            return result;
        }

        var ambiguous = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var line in all!.Split('\n'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            var g = Parse(line);
            if (!result.TryGetValue(g.Name, out var existing))
            {
                result[g.Name] = g;
            }
            else if (string.Join("\t", existing.TypeParams) != string.Join("\t", g.TypeParams))
            {
                // Two components with the same simple name and different type parameters: leave both to the C# compiler.
                ambiguous.Add(g.Name);
            }
            else
            {
                // The same class seen twice: a template and a hand-written C# part of it. Each side knows its own members.
                existing.Merge(g);
            }
        }

        foreach (var name in ambiguous)
        {
            result.Remove(name);
        }

        return result;
    }

    private void Merge(GenericComponent other)
    {
        if (Constraints.Length == 0)
        {
            Constraints = other.Constraints;
        }

        CanInfer = CanInfer && other.CanInfer;
        Required.UnionWith(other.Required);
        InitOnly.UnionWith(other.InitOnly);
        foreach (var p in other.Props)
        {
            if (!Props.ContainsKey(p.Key))
            {
                Props[p.Key] = p.Value;
            }
        }

        foreach (var p in other.Settable)
        {
            if (!Settable.ContainsKey(p.Key))
            {
                Settable[p.Key] = p.Value;
            }
        }
    }

    private static GenericComponent Parse(string line)
    {
        var fields = line.Split(Field);
        var head = fields[0].Split('\t');
        var typeParams = new string[head.Length - 1];
        System.Array.Copy(head, 1, typeParams, 0, typeParams.Length);
        var g = new GenericComponent(head[0], typeParams);
        if (fields.Length < 5)
        {
            return g;
        }

        g.Constraints = fields[1];
        g.CanInfer = fields[2] == "1";
        foreach (var r in fields[3].Split(new[] { '\t' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            g.Required.Add(r);
        }

        foreach (var item in fields[4].Split(new[] { Item }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split(Part);
            g.Props[parts[0]] = new InferableProp(parts[1], parts[2] == "1");
        }

        if (fields.Length > 5)
        {
            foreach (var name in fields[5].Split(new[] { '\t' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                g.InitOnly.Add(name);
            }
        }

        if (fields.Length > 6)
        {
            foreach (var item in fields[6].Split(new[] { Item }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split(Part);
                g.Settable[parts[0]] = parts[1];
            }
        }

        g.SharesName = fields.Length > 7;
        return g;
    }

    // ---- from C# symbols ----

    private static readonly SymbolDisplayFormat Qualified = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>The inference data of a generic C# component class.</summary>
    public static GenericComponent FromSymbol(INamedTypeSymbol type)
    {
        var names = new string[type.TypeParameters.Length];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = type.TypeParameters[i].Name;
        }

        var g = new GenericComponent(type.Name, names) { CanInfer = true };
        var constraints = new StringBuilder();
        foreach (var t in type.TypeParameters)
        {
            var parts = new List<string>();
            if (t.HasReferenceTypeConstraint)
            {
                parts.Add(t.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
            }
            else if (t.HasUnmanagedTypeConstraint)
            {
                parts.Add("unmanaged");
            }
            else if (t.HasValueTypeConstraint)
            {
                parts.Add("struct");
            }
            else if (t.HasNotNullConstraint)
            {
                parts.Add("notnull");
            }

            foreach (var c in t.ConstraintTypes)
            {
                parts.Add(c.ToDisplayString(Qualified));
            }

            if (t.HasConstructorConstraint && !t.HasValueTypeConstraint)
            {
                parts.Add("new()");
            }

            if (parts.Count > 0)
            {
                constraints.Append(" where ").Append(t.Name).Append(" : ").Append(string.Join(", ", parts));
            }
        }

        g.Constraints = constraints.ToString();
        var own = new HashSet<ITypeParameterSymbol>(type.TypeParameters, SymbolEqualityComparer.Default);
        for (var t = type; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member.IsStatic)
                {
                    continue;
                }

                if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                {
                    g.Required.Add(member.Name);
                }

                if (member is not IPropertySymbol { IsIndexer: false, SetMethod: { } setter } p
                    || setter.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                {
                    continue;
                }

                if (setter.IsInitOnly)
                {
                    g.InitOnly.Add(p.Name);
                }

                // The most derived declaration wins, as for Props: the walk starts at the class itself.
                if (!g.Settable.ContainsKey(p.Name))
                {
                    g.Settable[p.Name] = p.Type.ToDisplayString(Qualified);
                }

                if (g.Props.ContainsKey(p.Name) || !Mentions(p.Type, own))
                {
                    continue;
                }

                if (p.Type is INamedTypeSymbol { Name: "Prop", TypeArguments.Length: 1 } prop
                    && prop.ContainingNamespace?.ToDisplayString() == "NetWasm.UI")
                {
                    g.Props[p.Name] = new InferableProp(prop.TypeArguments[0].ToDisplayString(Qualified), reactive: true);
                }
                else
                {
                    g.Props[p.Name] = new InferableProp(p.Type.ToDisplayString(Qualified), reactive: false);
                }
            }
        }

        return g;
    }

    private static bool Mentions(ITypeSymbol type, HashSet<ITypeParameterSymbol> own) => type switch
    {
        ITypeParameterSymbol t => own.Contains(t),
        IArrayTypeSymbol a => Mentions(a.ElementType, own),
        INamedTypeSymbol n => AnyMentions(n.TypeArguments, own),
        _ => false,
    };

    private static bool AnyMentions(System.Collections.Immutable.ImmutableArray<ITypeSymbol> types, HashSet<ITypeParameterSymbol> own)
    {
        foreach (var t in types)
        {
            if (Mentions(t, own))
            {
                return true;
            }
        }

        return false;
    }

    // ---- from a template ----

    // Generic types a template can name without a using, and where they live. Anything else can't be qualified
    // outside the template's own file.
    private static readonly Dictionary<string, string> WellKnown = new(System.StringComparer.Ordinal)
    {
        ["Func"] = "global::System.Func",
        ["Action"] = "global::System.Action",
        ["Nullable"] = "global::System.Nullable",
        ["IEnumerable"] = "global::System.Collections.Generic.IEnumerable",
        ["IReadOnlyList"] = "global::System.Collections.Generic.IReadOnlyList",
        ["IReadOnlyCollection"] = "global::System.Collections.Generic.IReadOnlyCollection",
        ["IList"] = "global::System.Collections.Generic.IList",
        ["ICollection"] = "global::System.Collections.Generic.ICollection",
        ["List"] = "global::System.Collections.Generic.List",
        ["IReadOnlyDictionary"] = "global::System.Collections.Generic.IReadOnlyDictionary",
        ["IDictionary"] = "global::System.Collections.Generic.IDictionary",
        ["Dictionary"] = "global::System.Collections.Generic.Dictionary",
        ["ISet"] = "global::System.Collections.Generic.ISet",
        ["HashSet"] = "global::System.Collections.Generic.HashSet",
        ["KeyValuePair"] = "global::System.Collections.Generic.KeyValuePair",
        ["Prop"] = "global::NetWasm.UI.Prop",
        ["Slot"] = "global::NetWasm.UI.Slot",
        ["Content"] = "global::NetWasm.UI.Content",
        ["Node"] = "global::NetWasm.UI.Node",
        ["Element"] = "global::NetWasm.UI.Element",
        ["Fragment"] = "global::NetWasm.UI.Fragment",
        ["Component"] = "global::NetWasm.UI.Component",
        ["Signal"] = "global::NetWasm.UI.Reactive.Signal",
        ["IReadOnlySignal"] = "global::NetWasm.UI.Reactive.IReadOnlySignal",
        ["Computed"] = "global::NetWasm.UI.Reactive.Computed",
        ["Field"] = "global::NetWasm.UI.Forms.Field",
    };

    /// <summary>The inference data of a template with <c>@typeparam</c>.</summary>
    public static GenericComponent FromTemplate(TemplateFile file, string className)
    {
        var names = new string[file.TypeParams.Count];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = file.TypeParams[i].Name.Code;
        }

        var own = new HashSet<string>(names, System.StringComparer.Ordinal);
        var g = new GenericComponent(className, names) { CanInfer = true };
        var constraints = new StringBuilder();
        foreach (var (_, constraint) in file.TypeParams)
        {
            if (constraint is null)
            {
                continue;
            }

            // "where T : notnull, IFoo": the constraints are types or keywords; each type must be qualifiable.
            foreach (var clause in constraint.Code.Split(new[] { "where " }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = clause.IndexOf(':');
                if (colon < 0)
                {
                    g.CanInfer = false;
                    continue;
                }

                var parts = new List<string>();
                foreach (var raw in SplitTopLevel(clause.Substring(colon + 1)))
                {
                    var c = raw.Trim();
                    if (c is "class" or "class?" or "struct" or "notnull" or "unmanaged" or "new()" or "default")
                    {
                        parts.Add(c);
                    }
                    else if (Qualify(c, own) is { } q)
                    {
                        parts.Add(q);
                    }
                    else
                    {
                        g.CanInfer = false;
                    }
                }

                constraints.Append(" where ").Append(clause.Substring(0, colon).Trim()).Append(" : ").Append(string.Join(", ", parts));
            }
        }

        g.Constraints = constraints.ToString();

        // Component's own settable property; for a C# component, FromSymbol walks the base classes instead.
        g.Settable["Attributes"] = "global::NetWasm.UI.Content[]";
        foreach (var p in file.Props)
        {
            Add(p.Name.Code, p.Type.Code, reactive: true);
            if (p.Required)
            {
                // It must be set in the factory's object initializer (CS9035 in generated code otherwise).
                g.Required.Add(p.Name.Code);
            }
        }

        // '@event Action<T> Choose;' declares 'Action<T>? OnChoose', which a parent's @onchoose sets. Never inferred from.
        foreach (var ev in file.Events)
        {
            if (Qualify(ev.Type.Code, own) is { } qualified)
            {
                g.Settable["On" + ev.Name.Code] = qualified.EndsWith("?", System.StringComparison.Ordinal) ? qualified : qualified + "?";
            }
        }

        foreach (var block in file.CodeBlocks)
        {
            var tree = CSharpSyntaxTree.ParseText("class __C {" + block.Code + "\n}");
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node is not PropertyDeclarationSyntax { Parent: ClassDeclarationSyntax { Identifier.ValueText: "__C" } } prop
                    || prop.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    continue;
                }

                var name = prop.Identifier.ValueText;
                if (prop.Modifiers.Any(SyntaxKind.RequiredKeyword))
                {
                    g.Required.Add(name);
                }

                var settable = (prop.Modifiers.Any(SyntaxKind.PublicKeyword) || prop.Modifiers.Any(SyntaxKind.InternalKeyword))
                    && prop.AccessorList is { } accessors
                    && accessors.Accessors.Any(a => (a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)) && a.Modifiers.Count == 0);
                if (!settable)
                {
                    continue;
                }

                if (prop.AccessorList!.Accessors.Any(a => a.IsKind(SyntaxKind.InitAccessorDeclaration)))
                {
                    g.InitOnly.Add(name);
                }

                if (TemplateCompiler.IsPropType(prop.Type))
                {
                    var inner = ((GenericNameSyntax)(prop.Type is QualifiedNameSyntax q ? q.Right : prop.Type is AliasQualifiedNameSyntax a ? a.Name : prop.Type)).TypeArgumentList.Arguments[0];
                    Add(name, inner.ToString(), reactive: true);
                }
                else
                {
                    Add(name, prop.Type.ToString(), reactive: false);
                }
            }
        }

        return g;

        void Add(string name, string type, bool reactive)
        {
            var qualified = Qualify(type, own);
            if (qualified is null)
            {
                return;
            }

            if (!g.Settable.ContainsKey(name))
            {
                g.Settable[name] = reactive ? "global::NetWasm.UI.Prop<" + qualified + ">" : qualified;
            }

            if (!g.Props.ContainsKey(name) && MentionsName(type, own))
            {
                g.Props[name] = new InferableProp(qualified, reactive);
            }
        }
    }

    /// <summary>Whether the type text names one of <paramref name="own"/>.</summary>
    private static bool MentionsName(string type, HashSet<string> own)
    {
        foreach (var token in SyntaxFactory.ParseTypeName(type).DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.IdentifierToken) && own.Contains(token.ValueText))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="type"/> with every name fully qualified, or null when it names something other than a type
    /// parameter, a predefined type or a well-known type.
    /// </summary>
    internal static string? Qualify(string type, HashSet<string> own)
    {
        var syntax = SyntaxFactory.ParseTypeName(type);
        return syntax.ContainsDiagnostics ? null : Qualify(syntax, own);
    }

    private static string? Qualify(TypeSyntax type, HashSet<string> own)
    {
        switch (type)
        {
            case PredefinedTypeSyntax p:
                return p.ToString();
            case NullableTypeSyntax n:
                return Qualify(n.ElementType, own) is { } inner ? inner + "?" : null;
            case ArrayTypeSyntax a:
            {
                var element = Qualify(a.ElementType, own);
                if (element is null)
                {
                    return null;
                }

                var b = new StringBuilder(element);
                foreach (var rank in a.RankSpecifiers)
                {
                    b.Append('[').Append(',', rank.Rank - 1).Append(']');
                }

                return b.ToString();
            }

            case QualifiedNameSyntax qn:
            {
                // "System.Collections.Generic.IReadOnlyList<T>" or "global::System.…": accepted when it spells out the
                // same type as the well-known short name.
                var left = qn.Left.ToString().Replace(" ", string.Empty);
                var full = (left.StartsWith("global::", System.StringComparison.Ordinal) ? left : "global::" + left) + "." + qn.Right.Identifier.ValueText;
                return WellKnown.TryGetValue(qn.Right.Identifier.ValueText, out var known) && known == full ? Qualify(qn.Right, own) : null;
            }

            case IdentifierNameSyntax id:
                // A type parameter, or a non-generic well-known type such as Content in Func<TItem, Content>.
                return own.Contains(id.Identifier.ValueText) ? id.Identifier.ValueText
                    : WellKnown.TryGetValue(id.Identifier.ValueText, out var plain) ? plain : null;
            case GenericNameSyntax g:
            {
                if (!WellKnown.TryGetValue(g.Identifier.ValueText, out var qualified))
                {
                    return null;
                }

                var b = new StringBuilder(qualified).Append('<');
                for (var i = 0; i < g.TypeArgumentList.Arguments.Count; i++)
                {
                    var arg = Qualify(g.TypeArgumentList.Arguments[i], own);
                    if (arg is null)
                    {
                        return null;
                    }

                    b.Append(i == 0 ? string.Empty : ", ").Append(arg);
                }

                return b.Append('>').ToString();
            }

            case TupleTypeSyntax t:
            {
                var b = new StringBuilder("(");
                for (var i = 0; i < t.Elements.Count; i++)
                {
                    var element = Qualify(t.Elements[i].Type, own);
                    if (element is null)
                    {
                        return null;
                    }

                    b.Append(i == 0 ? string.Empty : ", ").Append(element);
                    if (t.Elements[i].Identifier.ValueText.Length > 0)
                    {
                        b.Append(' ').Append(t.Elements[i].Identifier.ValueText);
                    }
                }

                return b.Append(')').ToString();
            }

            default:
                return null;
        }
    }

    // "A, B<C, D>" → "A", "B<C, D>"
    private static List<string> SplitTopLevel(string text)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '<' or '(' or '[':
                    depth++;
                    break;
                case '>' or ')' or ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    result.Add(text.Substring(start, i - start));
                    start = i + 1;
                    break;
            }
        }

        result.Add(text.Substring(start));
        return result;
    }
}
