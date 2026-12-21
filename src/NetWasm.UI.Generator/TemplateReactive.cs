using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetWasm.UI.Generator;

/// <summary>
/// <c>[Reactive]</c> in a <c>.nwui</c> <c>@code</c> block: the template generator's output is not seen by the other
/// generators, so the reactive members a C# file gets from <see cref="ReactiveGenerator"/> and
/// <see cref="ReactiveClassGenerator"/> are written here, by the same rules:
/// <list type="bullet">
/// <item>a <c>partial</c> property of the component, with or without <c>[Reactive]</c> (a getter-only collection gets a
/// reactive collection; <c>[NotReactive]</c> keeps it plain);</item>
/// <item>a <c>[Reactive] partial class</c> or <c>record</c> declared in the block, at any depth: each of its <c>partial</c>
/// properties, <c>[NotReactive]</c> ones plain.</item>
/// </list>
/// </summary>
/// <remarks>
/// There is no semantic model here (the component isn't compiled yet), so collection types are recognized by name:
/// <c>IList&lt;T&gt;</c>, <c>SignalList&lt;T&gt;</c>, <c>List&lt;T&gt;</c> and the rest of
/// <see cref="ReactiveCollections.Classify"/>, unqualified or qualified with their own namespace. An app type of the same
/// name in another namespace, written unqualified, would be taken for the standard one; qualify it.
/// </remarks>
internal static class TemplateReactive
{
    private const string Prefix = "class __C {";

    public static void Emit(Directive block, StringBuilder target, List<TemplateException> warnings)
    {
        var tree = CSharpSyntaxTree.ParseText(Prefix + block.Code + "\n}");
        var root = (ClassDeclarationSyntax)((CompilationUnitSyntax)tree.GetRoot()).Members[0];
        // The component's own properties. The component class has no place for an attribute, so a partial property
        // declared here with no body is reactive, as every partial property of a [Reactive] class is: without this it
        // would not compile (nothing implements it), so no template that compiles changes meaning. [Reactive(value)]
        // still gives an initial value; [NotReactive] keeps one plain.
        foreach (var member in root.Members)
        {
            if (member is not PropertyDeclarationSyntax p)
            {
                continue;
            }

            if (ReactiveMember.Find(p) is { } attribute)
            {
                target.Append('\n').Append(Property(block, p, attribute));
            }
            else if (p.Modifiers.Any(SyntaxKind.PartialKeyword) && !IsImplementation(p) && !HasAttribute(p.AttributeLists, "Computed"))
            {
                target.Append('\n').Append(PartialMember(block, p, "of the component", warnings, out _));
            }
        }

        // The cache of each [Computed] property (RewriteComputed wraps its expression in a read of it), in the type
        // that declares it: the component, or a class in the block, which must then be partial.
        foreach (var p in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
        {
            if (!HasAttribute(p.AttributeLists, "Computed"))
            {
                continue;
            }

            var field = "private global::NetWasm.UI.Reactive.Computed<" + p.Type + ">? __nwComputed_" + p.Identifier.ValueText + ";\n";
            target.Append('\n').Append(p.Parent is TypeDeclarationSyntax owner && owner != root ? Wrap(block, owner, field) : field);
        }

        // Classes in the block, nested ones included: an explicit stack keeps the walk iterative.
        var pending = new Stack<TypeDeclarationSyntax>();
        foreach (var member in root.Members)
        {
            if (member is TypeDeclarationSyntax t)
            {
                pending.Push(t);
            }
        }

        while (pending.Count > 0)
        {
            var type = pending.Pop();
            foreach (var member in type.Members)
            {
                if (member is TypeDeclarationSyntax nested)
                {
                    pending.Push(nested);
                }
            }

            if (HasAttribute(type.AttributeLists, "Reactive"))
            {
                target.Append('\n').Append(Class(block, type, warnings));
            }
            else
            {
                // A [Reactive] property of a plain class in the block: as ReactiveGenerator does in a C# file.
                var body = new StringBuilder();
                foreach (var m in type.Members)
                {
                    if (m is PropertyDeclarationSyntax p && ReactiveMember.Find(p) is { } attribute)
                    {
                        body.Append(Property(block, p, attribute)).Append('\n');
                    }
                }

                if (body.Length > 0)
                {
                    target.Append('\n').Append(Wrap(block, type, body.ToString()));
                }
            }
        }
    }

    /// <summary>
    /// The <c>@code</c> text with each <c>[Computed]</c> property's expression wrapped in its cache:
    /// <c>=&gt; Count * 2</c> becomes <c>=&gt; ComputedProperty.Get(ref __nwComputed_X, () =&gt; Count * 2)</c>. Only text is
    /// inserted, never a line, so the expression keeps its line and its errors point into the template. The field
    /// itself comes from <see cref="Emit"/>.
    /// </summary>
    public static Directive RewriteComputed(Directive block)
    {
        if (block.Code.IndexOf("Computed", System.StringComparison.Ordinal) < 0)
        {
            return block;   // the common case: no parse
        }

        var tree = CSharpSyntaxTree.ParseText(Prefix + block.Code + "\n}");
        var edits = new List<(int At, string Text)>();
        foreach (var p in tree.GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>())
        {
            if (!HasAttribute(p.AttributeLists, "Computed"))
            {
                continue;
            }

            var expression = ComputedExpression(block, p);
            edits.Add((expression.SpanStart - Prefix.Length, "global::NetWasm.UI.Reactive.ComputedProperty.Get(ref __nwComputed_" + p.Identifier.ValueText + ", () => "));
            edits.Add((expression.Span.End - Prefix.Length, ")"));
        }

        if (edits.Count == 0)
        {
            return block;
        }

        // From the end, so earlier offsets stay valid.
        var code = new StringBuilder(block.Code);
        for (var i = edits.Count - 1; i >= 0; i--)
        {
            code.Insert(edits[i].At, edits[i].Text);
        }

        return new Directive(code.ToString(), block.Start);
    }

    // The expression a [Computed] property computes: its '=> expr' or '{ get => expr; }'; anything else is an error.
    private static ExpressionSyntax ComputedExpression(Directive block, PropertyDeclarationSyntax p)
    {
        var name = p.Identifier.ValueText;
        if (p.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            throw Error(block, p.Identifier, "[Computed] property '" + name + "' can't be static: its cache belongs to an instance.");
        }

        // A struct copy, and the copy constructor the compiler writes for a record, copy the cache field: the copy would
        // read the original's cached value. A [Reactive] record's generated copy constructor starts a new cache instead.
        if (p.Parent is StructDeclarationSyntax || p.Parent is RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: (int)SyntaxKind.StructKeyword })
        {
            throw Error(block, p.Identifier, "[Computed] property '" + name + "' can't be in a struct: a copy would share the original's cache. Make the type a class.");
        }

        if (p.Parent is RecordDeclarationSyntax r && !HasAttribute(r.AttributeLists, "Reactive"))
        {
            throw Error(block, p.Identifier, "[Computed] property '" + name + "' is in record '" + r.Identifier.ValueText + "', which needs [Reactive]: then a 'with' copy gets its own cache instead of sharing the original's.");
        }

        if (p.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            throw Error(block, p.Identifier, "[Computed] property '" + name + "' in @code is written with its formula, not partial: [Computed] public int " + name + " => …;");
        }

        if (p.ExpressionBody is { } arrow)
        {
            return arrow.Expression;
        }

        if (p.AccessorList is { Accessors.Count: 1 } list && list.Accessors[0] is { RawKind: (int)SyntaxKind.GetAccessorDeclaration, ExpressionBody: { } getter })
        {
            return getter.Expression;
        }

        throw Error(block, p.Identifier, "[Computed] property '" + name + "' needs a getter written as one expression and no setter: [Computed] public int " + name + " => …;");
    }

    private static string Property(Directive block, PropertyDeclarationSyntax p, AttributeSyntax attribute)
    {
        var name = p.Identifier.ValueText;
        var collection = Classify(p.Type);
        var getterOnly = p.AccessorList is { Accessors.Count: 1 } list && list.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration);
        if (getterOnly && collection.Kind is CollectionKind.List or CollectionKind.Dictionary)
        {
            if (attribute.ArgumentList is { Arguments.Count: > 0 })
            {
                throw Error(block, p.Identifier, "[Reactive] property '" + name + "' is a collection: it starts empty and cannot take an initial value. Add the items in OnInit.");
            }

            if (!p.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                throw Error(block, p.Identifier, "[Reactive] property '" + name + "' must be declared partial.");
            }

            var emitted = ReactiveCollections.EmitCollection(p, p.Type.ToString(), collection);
            return emitted.Source ?? throw Error(block, p.Identifier, "[Reactive] property '" + name + "' " + emitted.Error);
        }

        var problem = ReactiveMember.CheckShape(p);
        if (problem is not null)
        {
            throw Error(block, p.Identifier, "[Reactive] property '" + name + "' " + problem);
        }

        var args = attribute.ArgumentList?.Arguments;
        var initial = args is { Count: 1 } ? args.Value[0].Expression.ToString() : "default!";
        return ReactiveMember.Emit(p, p.Type.ToString(), initial);
    }

    /// <summary>
    /// A partial property with no body and no [Reactive] of its own, in a [Reactive] class or the component: reactive
    /// (a getter-only IList or IDictionary gets a reactive collection), or plain when marked [NotReactive].
    /// <paramref name="copy"/> is the line a record's copy constructor copies it with.
    /// </summary>
    private static string PartialMember(Directive block, PropertyDeclarationSyntax p, string owner, List<TemplateException> warnings, out string copy)
    {
        var name = p.Identifier.ValueText;
        if (HasAttribute(p.AttributeLists, "NotReactive"))
        {
            var plain = ReactiveCollections.EmitPlain(p, p.Type.ToString());
            copy = ReactiveCollections.CopyField("__nwPlain_" + name, CollectionKind.Mutable);
            return plain.Source ?? throw Error(block, p.Identifier, "[NotReactive] property '" + name + "' " + plain.Error);
        }

        var collection = Classify(p.Type);
        if (collection.Kind is CollectionKind.List or CollectionKind.Dictionary)
        {
            var emitted = ReactiveCollections.EmitCollection(p, p.Type.ToString(), collection);
            copy = ReactiveCollections.CopyField("__nwReactive_" + name, collection.Kind);
            return emitted.Source ?? throw Error(block, p.Identifier, "Property '" + name + "' " + owner + " " + emitted.Error);
        }

        var shape = ReactiveMember.CheckShape(p);
        if (shape is not null)
        {
            throw Error(block, p.Identifier, "Property '" + name + "' " + owner + " " + shape + " Or mark it [NotReactive].");
        }

        if (collection.Kind == CollectionKind.Mutable)
        {
            warnings.Add(new TemplateException(
                "NWUI021",
                "Property '" + name + "' " + owner + " is a " + p.Type + ": replacing it is seen, but adding, removing or setting items in place is not. Declare it as " + collection.Suggestion + " to get a reactive collection behind it.",
                Offset(block, p.Identifier),
                p.Identifier.Span.Length));
        }

        copy = ReactiveCollections.CopyField("__nwReactive_" + name, CollectionKind.None);
        return ReactiveMember.Emit(p, p.Type.ToString(), "default!");
    }

    private static string Class(Directive block, TypeDeclarationSyntax type, List<TemplateException> warnings)
    {
        var typeName = type.Identifier.ValueText;
        if (type is StructDeclarationSyntax || type is RecordDeclarationSyntax r && r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword))
        {
            throw Error(block, type.Identifier, "[Reactive] cannot be put on struct '" + typeName + "': copies of it would share its signals. Use a partial class, or keep the struct as the value of a [Reactive] property and replace it whole.");
        }

        // Up to, not including, the __C wrapper that stands for the component (always partial).
        for (var t = type; t is { Parent: not CompilationUnitSyntax }; t = t.Parent as TypeDeclarationSyntax)
        {
            if (!t.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                throw Error(block, type.Identifier, "[Reactive] class '" + typeName + "' is in or is '" + t.Identifier.ValueText + "', which must be declared partial.");
            }
        }

        var body = new StringBuilder();
        var copies = new List<string>();
        foreach (var member in type.Members)
        {
            if (member is not PropertyDeclarationSyntax p)
            {
                continue;
            }

            // Its own [Reactive] first: a property missing 'partial' is an error there, as in a C# file.
            if (ReactiveMember.Find(p) is { } own)
            {
                body.Append(Property(block, p, own)).Append('\n');
                var ownKind = Classify(p.Type).Kind;
                var getterOnly = p.AccessorList is { Accessors.Count: 1 } only && only.Accessors[0].IsKind(SyntaxKind.GetAccessorDeclaration);
                copies.Add(ReactiveCollections.CopyField("__nwReactive_" + p.Identifier.ValueText, getterOnly && ownKind is CollectionKind.List or CollectionKind.Dictionary ? ownKind : CollectionKind.None));
                continue;
            }

            if (!p.Modifiers.Any(SyntaxKind.PartialKeyword) || IsImplementation(p) || HasAttribute(p.AttributeLists, "Computed"))
            {
                continue;
            }

            body.Append(PartialMember(block, p, "of [Reactive] class '" + typeName + "'", warnings, out var copy)).Append('\n');
            copies.Add(copy);
        }

        if (body.Length == 0)
        {
            return string.Empty;
        }

        if (type is RecordDeclarationSyntax record)
        {
            body.Append(CopyConstructor(block, record, copies));
        }

        return Wrap(block, type, body.ToString());
    }

    /// <summary>
    /// As ReactiveClassGenerator's: a record's copy constructor that gives a <c>with</c> copy its own signals. Without a
    /// semantic model a base type can't be told from an interface, so a record here can't have a base list.
    /// </summary>
    private static string CopyConstructor(Directive block, RecordDeclarationSyntax record, List<string> copies)
    {
        var name = record.Identifier.ValueText;
        if (record.BaseList is not null)
        {
            throw Error(block, record.Identifier, "[Reactive] record '" + name + "' in @code can't have a base list: whether it names a base record decides its copy constructor. Declare it in a C# file.");
        }

        var self = name + (record.TypeParameterList?.ToString() ?? string.Empty);
        var assignments = new List<string>(copies);
        if (record.ParameterList is { } positional)
        {
            foreach (var parameter in positional.Parameters)
            {
                assignments.Add("this." + parameter.Identifier.ValueText + " = original." + parameter.Identifier.ValueText + ";");
            }
        }

        foreach (var member in record.Members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax c when c.ParameterList.Parameters.Count == 1 && c.ParameterList.Parameters[0].Type?.ToString() == self:
                    throw Error(block, c.Identifier, "[Reactive] record '" + name + "' declares its own copy constructor. Remove it: the generator writes one, so a 'with' copy gets its own signals instead of sharing the original's.");
                case BaseFieldDeclarationSyntax f when !f.Modifiers.Any(SyntaxKind.StaticKeyword) && !f.Modifiers.Any(SyntaxKind.ConstKeyword):
                    foreach (var v in f.Declaration.Variables)
                    {
                        assignments.Add("this." + v.Identifier.ValueText + " = original." + v.Identifier.ValueText + ";");
                    }

                    break;
                case PropertyDeclarationSyntax p when !p.Modifiers.Any(SyntaxKind.StaticKeyword) && !p.Modifiers.Any(SyntaxKind.PartialKeyword):
                    if (!IsImplementation(p))
                    {
                        assignments.Add("this." + p.Identifier.ValueText + " = original." + p.Identifier.ValueText + ";");   // an auto-property
                    }
                    else if (UsesFieldKeyword(p))
                    {
                        throw Error(block, p.Identifier, "[Reactive] record '" + name + "' has property '" + p.Identifier.ValueText + "' whose body uses its backing field: the copy constructor can't copy it. Declare the record in a C# file.");
                    }

                    break;
            }
        }

        var b = new StringBuilder();
        b.Append("    /// <summary>For <c>with</c>: the copy gets its own signals, holding the original's values.</summary>\n");
        b.Append("    ").Append(record.Modifiers.Any(SyntaxKind.SealedKeyword) ? "private " : "protected ").Append(name).Append('(').Append(self).Append(" original)\n    {\n");
        foreach (var a in assignments)
        {
            b.Append("        ").Append(a).Append('\n');
        }

        b.Append("    }\n");
        return b.ToString();
    }

    private static bool UsesFieldKeyword(PropertyDeclarationSyntax p)
    {
        foreach (var token in p.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.FieldKeyword) || token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == "field")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The members inside the declarations of <paramref name="type"/> and the types it is nested in, up to the component.</summary>
    private static string Wrap(Directive block, TypeDeclarationSyntax type, string body)
    {
        var chain = new List<TypeDeclarationSyntax>();
        for (var t = type; t is not null; t = t.Parent as TypeDeclarationSyntax)
        {
            if (t.Parent is CompilationUnitSyntax)
            {
                break;   // the __C wrapper: the component class itself
            }

            if (!t.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                throw Error(block, type.Identifier, "'" + t.Identifier.ValueText + "' holds a [Reactive] or [Computed] property, so it must be declared partial.");
            }

            chain.Add(t);
        }

        var b = new StringBuilder();
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var t = chain[i];
            b.Append("partial ").Append(Keyword(t)).Append(' ').Append(t.Identifier.ValueText);
            if (t.TypeParameterList is { } tp)
            {
                b.Append(tp.ToString());
            }

            b.Append("\n{\n");
        }

        b.Append(body);
        for (var i = 0; i < chain.Count; i++)
        {
            b.Append("}\n");
        }

        return b.ToString();
    }

    private static string Keyword(TypeDeclarationSyntax t) => t switch
    {
        RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.None) ? "record" : "record " + r.ClassOrStructKeyword.ValueText,
        _ => t.Keyword.ValueText,
    };

    // The implementing part of a partial property has accessor bodies; only the defining part is ours to implement.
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

    private static bool HasAttribute(SyntaxList<AttributeListSyntax> lists, string shortName)
    {
        foreach (var list in lists)
        {
            foreach (var a in list.Attributes)
            {
                var name = a.Name switch
                {
                    QualifiedNameSyntax q => q.Right.Identifier.ValueText,
                    AliasQualifiedNameSyntax q => q.Name.Identifier.ValueText,
                    SimpleNameSyntax s => s.Identifier.ValueText,
                    _ => string.Empty,
                };
                if (name == shortName || name == shortName + "Attribute")
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>As <see cref="ReactiveCollections.Classify"/>, by the type's name as written.</summary>
    internal static CollectionInfo Classify(TypeSyntax type)
    {
        if (type is NullableTypeSyntax n)
        {
            type = n.ElementType;
        }

        if (type is ArrayTypeSyntax array)
        {
            return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IList<" + array.ElementType + ">");
        }

        string? qualifier = null;
        var name = type;
        if (type is QualifiedNameSyntax q)
        {
            qualifier = q.Left.ToString();
            name = q.Right;
        }
        else if (type is AliasQualifiedNameSyntax a)
        {
            qualifier = a.Alias + "::";
            name = a.Name;
        }

        if (name is not GenericNameSyntax g)
        {
            return default;
        }

        var args = g.TypeArgumentList.Arguments;
        var id = g.Identifier.ValueText;
        bool In(string ns) => qualifier is null || qualifier == ns || qualifier == "global::" + ns;
        if (args.Count == 1)
        {
            var arg = args[0].ToString();
            switch (id)
            {
                case "SignalList" when In("NetWasm.UI.Reactive"):
                case "IList" or "ICollection" or "IReadOnlyList" or "IReadOnlyCollection" when In("System.Collections.Generic"):
                    return new CollectionInfo(CollectionKind.List, "global::NetWasm.UI.Reactive.SignalList<" + arg + ">", string.Empty);
                case "List" when In("System.Collections.Generic"):
                case "Collection" or "ObservableCollection" when In("System.Collections.ObjectModel"):
                    return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IList<" + arg + ">");
                case "HashSet" or "Queue" or "Stack" or "LinkedList" when In("System.Collections.Generic"):
                    return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IList<" + arg + "> (or replace it whole)");
            }
        }
        else if (args.Count == 2)
        {
            var pair = args[0] + ", " + args[1];
            switch (id)
            {
                case "SignalDictionary" when In("NetWasm.UI.Reactive"):
                case "IDictionary" or "IReadOnlyDictionary" when In("System.Collections.Generic"):
                    return new CollectionInfo(CollectionKind.Dictionary, "global::NetWasm.UI.Reactive.SignalDictionary<" + pair + ">", string.Empty);
                case "Dictionary" or "SortedDictionary" when In("System.Collections.Generic"):
                    return new CollectionInfo(CollectionKind.Mutable, string.Empty, "IDictionary<" + pair + ">");
            }
        }

        return default;
    }

    private static int Offset(Directive block, SyntaxToken token) => block.Start + token.SpanStart - Prefix.Length;

    private static TemplateException Error(Directive block, SyntaxToken token, string message) =>
        new("NWUI002", message, Offset(block, token), token.Span.Length);
}
