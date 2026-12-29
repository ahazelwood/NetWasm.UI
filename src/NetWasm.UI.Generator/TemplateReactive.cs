using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// The reactive members of a <c>.nwui</c> <c>@code</c> block. The template generator's output isn't seen by the other
/// generators, so what a C# file gets from <see cref="ReactiveGenerator"/>, <see cref="ReactiveClassGenerator"/> and
/// <see cref="ComputedGenerator"/> is written here, by the same rules, for the component and for every type declared in
/// the block at any depth:
/// <list type="bullet">
/// <item>a <c>[Reactive]</c> property (a getter-only <c>SignalList&lt;T&gt;</c> or <c>SignalDictionary&lt;TKey, TValue&gt;</c>
/// gets the collection);</item>
/// <item>a <c>[Computed]</c> property, with its formula in a <c>ComputeX()</c> method of the same declaration;</item>
/// <item>a <c>[Reactive] partial class</c>: each of its <c>partial</c> properties, <c>[NotReactive]</c> ones plain.</item>
/// </list>
/// Only what is marked: a <c>partial</c> property of the component with no attribute stays as written.
/// </summary>
/// <remarks>
/// There is no semantic model here (the component isn't compiled yet), so attributes and collection types are recognized
/// by name, unqualified or qualified: <c>SignalList&lt;T&gt;</c>, <c>List&lt;T&gt;</c> and the rest of
/// <see cref="ReactiveCollections.Classify"/>. An app type of the same name would be taken for the standard one.
/// </remarks>
internal static class TemplateReactive
{
    private const string Prefix = "class __C {";

    /// <summary>
    /// Appends the members for <paramref name="block"/> to the component's class body. <paramref name="holder"/> is the
    /// component's type as its own body names it (<c>List&lt;TItem&gt;</c>). Errors are thrown; warnings are added.
    /// </summary>
    public static void Emit(Directive block, StringBuilder target, List<TemplateException> warnings, string holder)
    {
        // The common case: nothing reactive in the block, so no parse.
        if (block.Code.IndexOf("Reactive", System.StringComparison.Ordinal) < 0 && block.Code.IndexOf("Computed", System.StringComparison.Ordinal) < 0)
        {
            return;
        }

        var tree = CSharpSyntaxTree.ParseText(Prefix + block.Code + "\n}");
        var root = (ClassDeclarationSyntax)((CompilationUnitSyntax)tree.GetRoot()).Members[0];
        target.Append(Members(block, root, holder, reactive: false, warnings));

        // The types declared in the block, nested ones included, each with the declarations around it inside the
        // component. An explicit stack keeps the walk iterative however deep the nesting.
        var pending = new Stack<(TypeDeclarationSyntax Type, List<TypeDeclarationSyntax> Outer)>();
        foreach (var member in root.Members)
        {
            if (member is TypeDeclarationSyntax t)
            {
                pending.Push((t, new List<TypeDeclarationSyntax>()));
            }
        }

        while (pending.Count > 0)
        {
            var (type, outer) = pending.Pop();
            var path = new List<TypeDeclarationSyntax>(outer) { type };
            foreach (var member in type.Members)
            {
                if (member is TypeDeclarationSyntax nested)
                {
                    pending.Push((nested, path));
                }
            }

            var reactive = Attribute(type.AttributeLists, "Reactive");
            if (reactive is not null)
            {
                CheckReactiveClass(block, type, reactive);
            }

            var body = Members(block, type, Name(type), reactive is not null, warnings);
            if (body.Length == 0)
            {
                continue;
            }

            // The generated part joins each declaration on the way, so each must be partial.
            foreach (var t in path)
            {
                if (!t.Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    var (id, what) = reactive is not null ? ("NWUI002", "[Reactive] class '" + type.Identifier.ValueText + "'") : MemberNeedingPartial(type);
                    throw Error(block, type.Identifier, id, what + " is in or is '" + t.Identifier.ValueText + "', which must be declared partial.");
                }
            }

            target.Append('\n').Append(Wrap(path, body));
        }
    }

    /// <summary>
    /// The statements that start the <c>[Effect]</c> and <c>[Watch]</c> methods of a template, in source order: the code
    /// before the call of the method, the call at the method's place in the template, so that C# reports a parameter of the
    /// wrong type there, and the code after it.
    /// </summary>
    /// <param name="ns">The template's namespace.</param>
    /// <param name="own">The app's own attributes of these names (<see cref="EffectNames.OwnOf"/>).</param>
    /// <param name="symbols">The preprocessor symbols, separated by <c>;</c>: a method in <c>#if DEBUG</c> starts when it exists.</param>
    public static List<(string Before, Directive Call, string After)> Starts(TemplateFile file, string? ns, string? own, string? symbols)
    {
        var starts = new List<(string, Directive, string)>();
        if (!file.CodeBlocks.Exists(static b => EffectNames.MayBeIn(b.Code)))
        {
            return starts;
        }

        var options = CSharpParseOptions.Default.WithPreprocessorSymbols((symbols ?? string.Empty).Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries));
        var blocks = file.CodeBlocks.Select(b => (Block: b, Root: (ClassDeclarationSyntax)((CompilationUnitSyntax)CSharpSyntaxTree.ParseText(Prefix + b.Code + "\n}", options).GetRoot()).Members[0])).ToList();
        var members = blocks.SelectMany(static b => b.Root.Members).ToList();
        var names = new EffectNames(ns, file.Usings, own, members.OfType<BaseTypeDeclarationSyntax>());
        foreach (var (block, root) in blocks)
        {
            Starts(block, root, names, members, starts);
        }

        return starts;
    }

    private static void Starts(Directive block, ClassDeclarationSyntax root, EffectNames names, List<MemberDeclarationSyntax> members, List<(string, Directive, string)> starts)
    {
        foreach (var node in root.DescendantNodes())
        {
            // A method, or a local function, whose attributes would do nothing.
            var (lists, id) = node switch
            {
                MethodDeclarationSyntax m => (m.AttributeLists, m.Identifier),
                LocalFunctionStatementSyntax f => (f.AttributeLists, f.Identifier),
                _ => default,
            };
            var effect = false;
            foreach (var a in lists.SelectMany(static l => l.Attributes))
            {
                var isEffect = names.Is(a, EffectNames.Effect);
                if (!isEffect && !names.Is(a, EffectNames.Watch))
                {
                    continue;
                }

                var name = id.ValueText;
                if (node is not MethodDeclarationSyntax method)
                {
                    throw Error(block, id, "NWUI025", (isEffect ? "[Effect]" : "[Watch]") + " on '" + name + "', a function inside a method, does nothing. Make it a method of the component, or write 'new Effect(" + name + ")' there.");
                }

                var what = (isEffect ? "[Effect]" : "[Watch]") + " method '" + name + "' ";
                if (method.Parent != root)
                {
                    throw Error(block, method.Identifier, "NWUI025", what + "is in a type inside the component, which nothing would start. Put it in the component itself.");
                }

                if (method.TypeParameterList is not null || !(method.ReturnType is PredefinedTypeSyntax p && p.Keyword.IsKind(SyntaxKind.VoidKeyword)))
                {
                    throw Error(block, method.Identifier, "NWUI025", what + "must return void and have no type parameters.");
                }

                var count = method.ParameterList.Parameters.Count;
                if (isEffect)
                {
                    if (count != 0)
                    {
                        throw Error(block, method.Identifier, "NWUI025", what + "can't have parameters. To get the old and new value of one member, use [Watch(nameof(Member))].");
                    }

                    if (!effect)
                    {
                        starts.Add(("_ = new global::NetWasm.UI.Reactive.Effect(", At(method.Identifier.Text), ")"));
                    }

                    effect = true;
                    continue;
                }

                if (count > 2)
                {
                    throw Error(block, method.Identifier, "NWUI025", what + "takes the new value and the old one, only the new one, or nothing.");
                }

                if (Watched(a) is not { } member)
                {
                    throw Error(block, method.Identifier, "NWUI025", what + "needs the member to follow: [Watch(nameof(Selected))].");
                }

                if (IsPlain(member, members))
                {
                    throw Error(block, method.Identifier, "NWUI025", what + "follows '" + member + "', whose changes nothing can see, so it would never run. Make '" + member + "' a [Reactive] partial property or a Signal<T>.");
                }

                // SignalGetter: a field that holds a signal is followed by its value, as @count shows it.
                starts.Add((
                    "global::NetWasm.UI.Html.Watch(global::NetWasm.UI.TemplateRuntime.SignalGetter.Of(() => " + member + "), (__nwNow, __nwBefore) => ",
                    At(method.Identifier.Text + (count == 0 ? "()" : count == 1 ? "(__nwNow)" : "(__nwNow, __nwBefore)")),
                    ")"));

                Directive At(string code) => new(code, block.Start + method.Identifier.SpanStart - Prefix.Length);
            }
        }
    }

    // A field, or a property that only stores a value, of a type that can't be a signal. Any other type may be one, or hold
    // one: without a compilation its name doesn't tell.
    private static bool IsPlain(string member, List<MemberDeclarationSyntax> members)
    {
        foreach (var m in members)
        {
            var type = m switch
            {
                FieldDeclarationSyntax f when f.Declaration.Variables.Any(v => v.Identifier.ValueText == member) => f.Declaration.Type,
                PropertyDeclarationSyntax { ExpressionBody: null, AccessorList: { } accessors } p when p.Identifier.ValueText == member
                    && !p.Modifiers.Any(SyntaxKind.PartialKeyword)
                    && accessors.Accessors.All(static a => a.Body is null && a.ExpressionBody is null) => p.Type,
                _ => null,
            };
            if (type is not null)
            {
                return IsValue(type);
            }
        }

        return false;

        bool IsValue(TypeSyntax type) => type switch
        {
            NullableTypeSyntax n => IsValue(n.ElementType),
            PredefinedTypeSyntax or ArrayTypeSyntax or TupleTypeSyntax => true,
            IdentifierNameSyntax n => members.OfType<EnumDeclarationSyntax>().Any(e => e.Identifier.ValueText == n.Identifier.ValueText),
            _ => false,
        };
    }

    // nameof(Room.Selected) follows what it names, not only its last part, which is all the string has. Text works too,
    // when it is a member's name.
    private static string? Watched(AttributeSyntax attribute)
    {
        if (attribute.ArgumentList is not { Arguments: { Count: 1 } arguments })
        {
            return null;
        }

        return arguments[0].Expression switch
        {
            InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" }, ArgumentList.Arguments: { Count: 1 } named } => named[0].Expression.ToString(),
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } text when IsMember(text.Token.ValueText) => text.Token.ValueText,
            _ => null,
        };
    }

    private static bool IsMember(string text) => text.Split('.').All(SyntaxFacts.IsValidIdentifier);

    // The members one declaration gets. 'reactive': it is a [Reactive] class, so every partial property is implemented.
    private static string Members(Directive block, TypeDeclarationSyntax type, string holder, bool reactive, List<TemplateException> warnings)
    {
        var b = new StringBuilder();
        foreach (var member in type.Members)
        {
            if (member is not PropertyDeclarationSyntax p)
            {
                continue;
            }

            if (ReactiveMember.Find(p, "Computed") is not null)
            {
                b.Append(Computed(block, type, p, holder));
            }
            else if (ReactiveMember.Find(p) is { } attribute)
            {
                // As ReactiveGenerator: a struct's copies would share the signal, and an interface can't hold it.
                if (type is StructDeclarationSyntax or InterfaceDeclarationSyntax || type is RecordDeclarationSyntax r && r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword))
                {
                    throw Error(block, p.Identifier, "NWUI002", "[Reactive] property '" + p.Identifier.ValueText + "' must be in a class or record class, not a " + (type is InterfaceDeclarationSyntax ? "interface" : "struct") + ".");
                }

                b.Append(Property(block, p, attribute, reactive));
            }
            else if (reactive && p.Modifiers.Any(SyntaxKind.PartialKeyword) && !IsImplementation(p) && !HasImplementation(type, p))
            {
                b.Append(ClassMember(block, type, p, warnings));
            }
        }

        return b.ToString();
    }

    /// <summary>
    /// A <c>[Reactive]</c> property, as <see cref="ReactiveGenerator"/> writes it. <paramref name="inReactiveClass"/>: its
    /// class is <c>[Reactive]</c> too, so a settable signal collection is created as well.
    /// </summary>
    private static string Property(Directive block, PropertyDeclarationSyntax p, AttributeSyntax attribute, bool inReactiveClass)
    {
        var name = p.Identifier.ValueText;
        var args = attribute.ArgumentList?.Arguments;
        var collection = Classify(p.Type);
        if (collection.Kind is CollectionKind.List or CollectionKind.Dictionary && p.Modifiers.Any(SyntaxKind.PartialKeyword)
            && (inReactiveClass || ReactiveMember.IsGetterOnly(p)))
        {
            if (args is { Count: > 0 })
            {
                throw Error(block, p.Identifier, "NWUI002", "[Reactive] collection property '" + name + "' cannot have an initial value; it starts empty. Add items in OnInit.");
            }

            var emitted = ReactiveCollections.EmitCollection(p, p.Type.ToString(), collection);
            return emitted.Error is null ? "\n" + emitted.Source : throw Error(block, p.Identifier, "NWUI002", "[Reactive] property '" + name + "' " + emitted.Error);
        }

        var problem = ReactiveMember.CheckShape(p);
        if (problem is not null)
        {
            throw Error(block, p.Identifier, "NWUI002", "[Reactive] property '" + name + "' " + problem);
        }

        return "\n" + ReactiveMember.Emit(p, p.Type.ToString(), args is { Count: 1 } ? args.Value[0].Expression.ToString() : "default!");
    }

    /// <summary>An unmarked partial property of a <c>[Reactive]</c> class, as <see cref="ReactiveClassGenerator"/> writes it.</summary>
    private static string ClassMember(Directive block, TypeDeclarationSyntax type, PropertyDeclarationSyntax p, List<TemplateException> warnings)
    {
        var name = p.Identifier.ValueText;
        var owner = "Property '" + name + "' of [Reactive] class '" + type.Identifier.ValueText + "'";
        if (ReactiveMember.Find(p, "NotReactive") is not null)
        {
            var plain = ReactiveCollections.EmitPlain(p, p.Type.ToString());
            return plain.Error is null ? "\n" + plain.Source : throw Error(block, p.Identifier, "NWUI002", "[NotReactive] property '" + name + "' " + plain.Error);
        }

        var collection = Classify(p.Type);
        if (collection.Kind is CollectionKind.List or CollectionKind.Dictionary)
        {
            var emitted = ReactiveCollections.EmitCollection(p, p.Type.ToString(), collection);
            return emitted.Error is null ? "\n" + emitted.Source : throw Error(block, p.Identifier, "NWUI002", owner + " " + emitted.Error);
        }

        var shape = ReactiveMember.CheckShape(p);
        if (shape is not null)
        {
            throw Error(block, p.Identifier, "NWUI002", owner + " " + shape + " Or mark it [NotReactive].");
        }

        if (collection.Kind == CollectionKind.Mutable)
        {
            warnings.Add(Error(block, p.Identifier, "NWUI021",
                owner + " is a " + p.Type.ToString() + ": replacing it is seen, but adding, removing or setting items in place is not. Declare it as " + collection.Suggestion + "."));
        }

        return "\n" + ReactiveMember.Emit(p, p.Type.ToString(), "default!");
    }

    /// <summary>A <c>[Computed]</c> property, as <see cref="ComputedGenerator"/> writes it, with the same rules.</summary>
    private static string Computed(Directive block, TypeDeclarationSyntax type, PropertyDeclarationSyntax p, string holder)
    {
        var name = p.Identifier.ValueText;
        var method = "Compute" + name;
        var typeName = p.Type.ToString();
        var form = "[Computed] public partial " + typeName + " " + name + " { get; } with private " + typeName + " " + method + "() => …;";
        if (!p.Modifiers.Any(SyntaxKind.PartialKeyword) || p.ExpressionBody is not null || p.AccessorList is null)
        {
            throw Error(block, p.Identifier, "NWUI024", "[Computed] property '" + name + "' must be partial with its formula in a method: " + form);
        }

        if (p.AccessorList.Accessors.Count != 1 || !p.AccessorList.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration)
            || p.AccessorList.Accessors[0].Body is not null || p.AccessorList.Accessors[0].ExpressionBody is not null)
        {
            throw Error(block, p.Identifier, "NWUI024", "[Computed] property '" + name + "' has only a getter, with no body: " + form);
        }

        if (p.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            throw Error(block, p.Identifier, "NWUI024", "[Computed] property '" + name + "' can't be static: its cache belongs to an instance.");
        }

        // As in a C# file: a struct copy, a record's 'with' copy would share the original's cache; an interface can't hold it.
        var kind = type switch
        {
            RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "a struct" : "record '" + type.Identifier.ValueText + "'",
            StructDeclarationSyntax => "a struct",
            InterfaceDeclarationSyntax => "interface '" + type.Identifier.ValueText + "'",
            _ => null,
        };
        if (kind is not null)
        {
            throw Error(block, p.Identifier, "NWUI024", "[Computed] property '" + name + "' can't be in " + kind + ": a copy would share the original's cache, or it couldn't hold one. Make the type a class.");
        }

        if (HasImplementation(type, p))
        {
            throw Error(block, p.Identifier, "NWUI024", "[Computed] property '" + name + "' already has an implementation; the generator writes it. Remove the implementing declaration.");
        }

        // Without a semantic model the formula can only be looked for where it can be seen: in the same declaration.
        var found = false;
        foreach (var m in type.Members)
        {
            found |= m is MethodDeclarationSyntax { ParameterList.Parameters.Count: 0, TypeParameterList: null } md
                && md.Identifier.ValueText == method && !md.Modifiers.Any(SyntaxKind.StaticKeyword);
        }

        if (!found)
        {
            throw Error(block, p.Identifier, "NWUI024", "[Computed] property '" + name + "' needs its formula in a parameterless instance method named '" + method + "' in the same @code declaration: " + form);
        }

        // The implementing part repeats every modifier of the declaring one but 'partial' (CS8800 otherwise).
        var modifiers = new StringBuilder();
        foreach (var m in p.Modifiers)
        {
            if (!m.IsKind(SyntaxKind.PartialKeyword))
            {
                modifiers.Append(m.ValueText).Append(' ');
            }
        }

        var field = "__nwComputed_" + name;
        return "\n    private global::NetWasm.UI.Reactive.Computed<" + typeName + ">? " + field + ";\n\n"
            + "    " + modifiers.ToString() + "partial " + typeName + " " + name
            + " => global::NetWasm.UI.Reactive.ComputedProperty.Get(this, ref " + field + ", static __nwHolder => ((" + holder + ")__nwHolder)." + method + "());\n";
    }

    // Classes only, and no value: as ReactiveClassGenerator.
    private static void CheckReactiveClass(Directive block, TypeDeclarationSyntax type, AttributeSyntax attribute)
    {
        var name = type.Identifier.ValueText;
        var kind = type switch
        {
            RecordDeclarationSyntax => "record",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            _ => null,
        };
        if (kind is not null)
        {
            throw Error(block, type.Identifier, "NWUI002", "[Reactive] cannot be put on " + kind + " '" + name + "': only a partial class can be reactive. A record compares by value, and the signals behind its properties would make two equal records unequal; a struct's copies would share its signals. Make it a partial class.");
        }

        if (attribute.ArgumentList is { Arguments.Count: > 0 })
        {
            throw Error(block, type.Identifier, "NWUI002", "[Reactive] on class '" + name + "' takes no initial value; give each property its own with [Reactive(value)], or set it in the constructor.");
        }
    }

    // Which marked member of a non-[Reactive] type needs it partial, for the message: a [Computed] one first. It is only
    // asked for a type that gave members, so one of the two is there.
    private static (string Id, string What) MemberNeedingPartial(TypeDeclarationSyntax type)
    {
        var properties = type.Members.OfType<PropertyDeclarationSyntax>();
        var computed = properties.FirstOrDefault(p => ReactiveMember.Find(p, "Computed") is not null);
        return computed is not null
            ? ("NWUI024", "[Computed] property '" + computed.Identifier.ValueText + "'")
            : ("NWUI002", "[Reactive] property '" + properties.First(p => ReactiveMember.Find(p) is not null).Identifier.ValueText + "'");
    }

    /// <summary>
    /// Like <see cref="ReactiveCollections.Classify"/>, by the type's name as written: the right-most name and its number
    /// of type arguments, or an array.
    /// </summary>
    internal static CollectionInfo Classify(TypeSyntax type)
    {
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }

        if (type is ArrayTypeSyntax array)
        {
            return ReactiveCollections.Mutable("SignalList<" + array.ElementType.ToString() + ">");
        }

        var simple = type switch
        {
            QualifiedNameSyntax q => q.Right,
            AliasQualifiedNameSyntax a => a.Name,
            _ => type as SimpleNameSyntax,
        };
        if (simple is not GenericNameSyntax g
            || !ByName.TryGetValue(g.Identifier.ValueText + "`" + g.TypeArgumentList.Arguments.Count.ToString(CultureInfo.InvariantCulture), out var shape))
        {
            return default;
        }

        // As written in the block for both: the generated code sits in the component, under the block's usings.
        var args = g.TypeArgumentList.Arguments;
        return ReactiveCollections.Info(shape, i => args[i].ToString(), i => args[i].ToString());
    }

    // ReactiveCollections' shapes by the name as written: the right-most identifier and the number of type arguments
    // ("System.Collections.Generic.Dictionary<TKey, TValue>" is "Dictionary`2"). One table for both generators.
    private static readonly Dictionary<string, ReactiveCollections.Shape> ByName = ShapesByName();

    private static Dictionary<string, ReactiveCollections.Shape> ShapesByName()
    {
        var byName = new Dictionary<string, ReactiveCollections.Shape>();
        foreach (var shape in ReactiveCollections.Shapes)
        {
            var open = shape.Key.IndexOf('<');
            var start = shape.Key.LastIndexOf('.', open) + 1;
            byName.Add(shape.Key.Substring(start, open - start) + "`" + shape.Key.Split(',').Length.ToString(CultureInfo.InvariantCulture), shape.Value);
        }

        return byName;
    }

    // A declaration with accessor bodies implements a partial property; it isn't one to implement.
    private static bool IsImplementation(PropertyDeclarationSyntax p)
    {
        if (p.ExpressionBody is not null || p.AccessorList is null)
        {
            return true;
        }

        foreach (var a in p.AccessorList.Accessors)
        {
            if (a.Body is not null || a.ExpressionBody is not null)
            {
                return true;
            }
        }

        return false;
    }

    // Whether the same declaration also implements the property itself.
    private static bool HasImplementation(TypeDeclarationSyntax type, PropertyDeclarationSyntax p)
    {
        foreach (var m in type.Members)
        {
            if (m != p && m is PropertyDeclarationSyntax other && other.Identifier.ValueText == p.Identifier.ValueText
                && other.Modifiers.Any(SyntaxKind.PartialKeyword) && IsImplementation(other))
            {
                return true;
            }
        }

        return false;
    }

    private static AttributeSyntax? Attribute(SyntaxList<AttributeListSyntax> lists, string name)
    {
        foreach (var list in lists)
        {
            foreach (var a in list.Attributes)
            {
                var found = (a.Name switch
                {
                    QualifiedNameSyntax q => q.Right,
                    AliasQualifiedNameSyntax q => q.Name,
                    _ => (SimpleNameSyntax)a.Name,
                }).Identifier.ValueText;
                if (found == name || found == name + "Attribute")
                {
                    return a;
                }
            }
        }

        return null;
    }

    // A type as its own body names it: Name, or Name<T, U>.
    private static string Name(TypeDeclarationSyntax type) =>
        type.TypeParameterList is null ? type.Identifier.Text : type.Identifier.Text + type.TypeParameterList.ToString();

    // The declarations of a path of types in the block, outermost first, around the body.
    private static string Wrap(List<TypeDeclarationSyntax> path, string body)
    {
        var b = new StringBuilder();
        foreach (var t in path)
        {
            var keyword = t switch
            {
                RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : "record",
                StructDeclarationSyntax => "struct",
                InterfaceDeclarationSyntax => "interface",
                _ => "class",
            };
            b.Append("partial ").Append(keyword).Append(' ').Append(Name(t)).Append("\n{\n");
        }

        b.Append(body);
        for (var i = 0; i < path.Count; i++)
        {
            b.Append("}\n");
        }

        return b.ToString();
    }

    private static TemplateException Error(Directive block, SyntaxToken token, string id, string message) =>
        new(id, message, block.Start + token.SpanStart - Prefix.Length, token.Span.Length);
}
