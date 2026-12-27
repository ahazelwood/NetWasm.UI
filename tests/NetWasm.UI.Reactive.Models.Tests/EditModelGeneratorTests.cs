using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Reactive.Models.Generator;

namespace NetWasm.UI.Reactive.Models.Tests;

/// <summary>EditModelGenerator: what it accepts, what it reports, and that an unrelated edit generates nothing again.</summary>
public sealed class EditModelGeneratorTests
{
    [Fact]
    public void A_source_that_cannot_be_rebuilt_gets_a_warning_and_no_to_dto()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Dto { public Dto(int a) { A = a; } public int A { get; } public int B { get; } }
            public sealed class Holder { public Dto? Inner { get; set; } }
            public sealed class NoCtor { private NoCtor() { } public int A { get; set; } }
            [EditModel(typeof(Dto))] public partial class DtoEdit;
            [EditModel(typeof(Holder))] public partial class HolderEdit;
            [EditModel(typeof(NoCtor))] public partial class NoCtorEdit;
            public static class Use { public static void M(Dto d) { _ = DtoEdit.From(d).A; } }
            """);
        var warnings = d.Where(x => x.Id == "NWUI023").Select(x => x.GetMessage()).ToList();
        Assert.Contains(warnings, m => m.Contains("'Dto.B' is neither a constructor parameter nor publicly settable"));
        Assert.Contains(warnings, m => m.Contains("'HolderEdit' can't rebuild 'Holder': an edit model it holds can't rebuild its own source"));
        Assert.Contains(warnings, m => m.Contains("'NoCtor' has no public constructor whose parameters are its properties"));
        Assert.DoesNotContain(d, x => x.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Without_to_dto_there_is_no_change_tracking_either()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Dto { public Dto(int a) { A = a; } public int A { get; } public int B { get; } }
            [EditModel(typeof(Dto))] public partial class DtoEdit;
            public static class Use { public static bool M(DtoEdit e) => e.IsDirty; }
            """);
        Assert.Contains(d, x => x.Id == "CS1061" && x.GetMessage().Contains("IsDirty"));
    }

    [Fact]
    public void Invalid_edit_models_are_errors()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public struct S { public int A { get; set; } }
            public sealed class C { public int A { get; set; } }
            public interface I { int A { get; } }
            public enum E { A }
            public class Open<T> { public T? A { get; set; } }
            [EditModel(typeof(S))] public partial class SEdit;
            [EditModel(typeof(I))] public partial class IEdit;
            [EditModel(typeof(E))] public partial class EEdit;
            [EditModel(typeof(Open<>))] public partial class OpenEdit;
            [EditModel(typeof(C))] public partial class CEdit;
            [EditModel(typeof(C))] public partial class CEdit2;
            [EditModel(typeof(C))] public class NotPartial;
            public class Outer { [EditModel(typeof(C))] public partial class Inner; }
            [EditModel(typeof(C))] public partial class Generic<T>;
            [EditModel(typeof(C))] public partial record RecordEdit;
            """);
        var errors = d.Where(x => x.Id == "NWUI022").Select(x => x.GetMessage()).ToList();
        Assert.Equal(4, errors.Count(m => m.Contains("must be a class or record class, not a struct")));
        Assert.Contains(errors, m => m.Contains("already has an edit model, 'CEdit'"));
        Assert.Contains(errors, m => m.Contains("'NotPartial', which must be declared partial"));
        Assert.Contains(errors, m => m.Contains("'Outer', which must be declared partial"));
        Assert.Contains(errors, m => m.Contains("cannot be generic"));
        Assert.Contains(errors, m => m.Contains("'RecordEdit' must be a class, not a record"));
    }

    [Theory]
    [InlineData("From")]
    [InlineData("Apply")]
    [InlineData("ToDto")]
    [InlineData("IsDirty")]
    [InlineData("ChangedMembers")]
    [InlineData("AcceptChanges")]
    [InlineData("RevertChanges")]
    public void A_source_property_named_like_a_generated_member_is_one_error_that_names_it(string name)
    {
        // Inherited, so that every level of the source is looked at.
        var d = Run($$"""
            using NetWasm.UI.Reactive.Models;
            public class Base { public string {{name}} { get; set; } = ""; }
            public sealed class Mail : Base { public string Subject { get; set; } = ""; }
            [EditModel(typeof(Mail))] public partial class MailEdit;
            """);
        var error = Assert.Single(d);
        Assert.Equal("NWUI022", error.Id);
        Assert.Contains($"source 'Mail' has a property '{name}'", error.GetMessage());
    }

    [Fact]
    public void A_generated_name_in_another_case_or_on_a_static_property_is_fine()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Range { public int from { get; set; } public int FromDate { get; set; } public static int Apply { get; set; } }
            [EditModel(typeof(Range))] public partial class RangeEdit;
            public static class Use { public static int M(Range r) => RangeEdit.From(r).from + RangeEdit.From(r).ToDto().FromDate; }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void A_source_property_named_like_the_edit_model_is_an_error()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Dto { public int Draft { get; set; } }
            [EditModel(typeof(Dto))] public partial class Draft;
            """);
        var error = Assert.Single(d);
        Assert.Equal("NWUI022", error.Id);
        Assert.Contains("Give the edit model another name", error.GetMessage());
    }

    [Fact]
    public void Types_and_namespaces_named_like_a_keyword_compile()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models; using System.Collections.Generic;
            namespace @internal.@event;
            public sealed class @class { public int @int { get; set; } public List<@class> @base { get; set; } = []; }
            public partial class @new<@in> { [EditModel(typeof(@class))] public partial class @object; }
            public static class Use { public static int M(@class c) => @new<int>.@object.From(c).@base[0].@int + @new<int>.@object.From(c).ToDto().@int; }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Valid_edit_models_compile_without_diagnostics()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models; using System.Collections.Generic;
            namespace N;
            public record Base { public int A { get; init; } }
            public sealed record Derived(string B) : Base { public IEnumerable<int>? Nums { get; init; } public IReadOnlyCollection<Base> Bases { get; init; } = []; }
            [EditModel(typeof(Base))] public partial class BaseEdit;
            [EditModel(typeof(Derived))] public partial class DerivedEdit;
            public sealed class Third { public int X { get; set; } }
            public partial class Outer { [EditModel(typeof(Third))] public partial class NestedEdit; }
            public static class Use
            {
                public static string M(Derived d) { var v = DerivedEdit.From(d); return v.B + v.A + v.Nums.Count + v.Bases.Count + v.ToDto().B; }
                public static int N(Third t) => Outer.NestedEdit.From(t).ToDto().X;
            }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Every_member_shape_compiles_and_a_non_class_type_argument_is_an_error()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models; using System.Collections.Generic;
            public sealed record Leaf(string Name);
            public sealed record Tree(
                Leaf? One, Leaf[] Array, List<Leaf> List, IReadOnlyList<int> Numbers, int[] Raw,
                Dictionary<string, Leaf> Map, IDictionary<int, string> Plain, IReadOnlyDictionary<string, Leaf?> Read);
            [EditModel(typeof(Leaf))] public partial class LeafEdit;
            [EditModel(typeof(Tree))] public partial class TreeEdit;
            [EditModel(typeof(int[]))] public partial class ArrayEdit;
            public static class Use
            {
                public static object M(Tree t)
                {
                    var v = TreeEdit.From(t);
                    v.Apply(t);
                    return (v.ToDto(), v.IsDirty, v.ChangedMembers, v.Array.Count, v.Map.Count, v.Plain.Count, v.Read.Count);
                }
            }
            """);
        Assert.Contains(d, x => x.Id == "NWUI022" && x.GetMessage().Contains("needs a class or record type"));
        Assert.Single(d);
    }

    [Fact]
    public void A_source_member_named_like_a_signal_keeps_its_own_name()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Dto { public string Title { get; set; } = ""; public int TitleSignal { get; set; } }
            [EditModel(typeof(Dto))] public partial class DtoEdit;
            public static class Use { public static int M(DtoEdit e) => e.TitleSignal + e.Title.Length; }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void To_dto_takes_the_widest_constructor_whose_parameters_all_name_properties()
    {
        // (id, name) is taken: () and (id) are narrower, (id, unknown, name) has a parameter naming no property, and
        // (Dto other) names none either. Another constructor would leave Name unset and give NWUI023.
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Dto
            {
                public Dto() { }
                public Dto(int id, string name) { Id = id; Name = name; }
                public Dto(int id) { Id = id; }
                public Dto(int id, string unknown, string name) { Id = id; Name = name + unknown; }
                public Dto(Dto other) { Id = other.Id; Name = other.Name; }
                public int Id { get; }
                public string Name { get; } = "";
            }
            [EditModel(typeof(Dto))] public partial class DtoEdit;
            public static class Use { public static Dto M(DtoEdit e) => e.ToDto(); }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void A_constructor_parameter_named_like_a_property_that_is_not_public_does_not_count()
    {
        // The other edit model is there as well: an exception in the generator would leave the project with none.
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Login
            {
                public Login(string name, string password) { Name = name; Password = password; }
                public string Name { get; }
                internal string Password { get; }
            }
            public sealed class Other { public int A { get; set; } }
            [EditModel(typeof(Login))] public partial class LoginEdit;
            [EditModel(typeof(Other))] public partial class OtherEdit;
            public static class Use { public static string M(Login l, Other o) => LoginEdit.From(l).Name + OtherEdit.From(o).ToDto().A; }
            """);
        var warning = Assert.Single(d);
        Assert.Equal("NWUI023", warning.Id);
        Assert.Contains("'Login' has no public constructor whose parameters are its properties", warning.GetMessage());
    }

    [Fact]
    public void A_constructor_parameter_takes_the_property_of_exactly_its_name_first()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Dto { public Dto(string id) { this.id = id; } public int Id { get; set; } public string id { get; } }
            [EditModel(typeof(Dto))] public partial class DtoEdit;
            public static class Use { public static string M(DtoEdit e) => e.ToDto().id; }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void An_abstract_source_cannot_be_rebuilt()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public abstract class Shape { public Shape() { } public string Name { get; set; } = ""; }
            [EditModel(typeof(Shape))] public partial class ShapeEdit;
            public static class Use { public static string M(Shape s) => ShapeEdit.From(s).Name; }
            """);
        var warning = Assert.Single(d);
        Assert.Equal("NWUI023", warning.Id);
        Assert.Contains("'ShapeEdit' can't rebuild 'Shape': 'Shape' is abstract", warning.GetMessage());
    }

    [Fact]
    public void A_constructor_taking_the_type_itself_builds_a_property_of_that_type()
    {
        // A node's parent: a property of the source's own type, set through the constructor like any other.
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Node { public Node(Node? parent) { Parent = parent; } public Node? Parent { get; } }
            [EditModel(typeof(Node))] public partial class NodeEdit;
            public static class Use { public static Node M(NodeEdit e) => e.ToDto(); }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Other_property_types_are_values_and_list_interfaces_are_lists()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models; using System.Collections.Generic;
            public sealed class Odd
            {
                public int[,] Grid { get; set; } = new int[1, 1];
                public int? Count { get; set; }
                public KeyValuePair<string, int> Pair { get; set; }
                public IList<int> List { get; set; } = [];
                public ICollection<string> Names { get; set; } = [];
            }
            [EditModel(typeof(Odd))] public partial class OddEdit;
            public static class Use
            {
                public static object M(Odd o)
                {
                    var v = OddEdit.From(o);
                    return (v.Grid, v.Count, v.Pair, v.List.Count, v.Names.Count, v.ToDto());
                }
            }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void A_source_without_properties_has_an_edit_model_that_never_differs()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class Empty { }
            [EditModel(typeof(Empty))] public partial class EmptyEdit;
            public static class Use { public static object M(Empty e) { var v = EmptyEdit.From(e); v.Apply(e); return (v.IsDirty, v.ToDto()); } }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void An_edit_model_can_be_nested_in_any_partial_type()
    {
        var d = Run("""
            using NetWasm.UI.Reactive.Models;
            public sealed class A { public int X { get; set; } }
            public sealed class B { public int X { get; set; } }
            public sealed class C { public int X { get; set; } }
            public sealed class D { public int X { get; set; } }
            // One edit model per source type (NWUI022), so each container gets its own source.
            public partial struct S { [EditModel(typeof(A))] public partial class InStruct; }
            public partial interface I { [EditModel(typeof(B))] public partial class InInterface; }
            public partial record R { [EditModel(typeof(C))] public partial class InRecord; }
            public partial class G<TA, TB> { [EditModel(typeof(D))] public partial class InGeneric; }
            public static class Use
            {
                public static int M(A a, B b, C c, D d) =>
                    S.InStruct.From(a).X + I.InInterface.From(b).X + R.InRecord.From(c).X + G<int, string>.InGeneric.From(d).ToDto().X;
            }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void Generator_results_are_equal_only_when_every_part_is()
    {
        // The incremental pipeline compares results to skip unchanged ones: a result must equal only its like.
        var member = Member();
        Assert.True(member.Equals(Member()));
        Assert.True(member.Equals((object)Member()));
        Assert.Equal(Member(shape: EditModelGenerator.Shape.List, element: "x").GetHashCode(), member.GetHashCode());
        Assert.False(member.Equals(null));
        Assert.False(member.Equals((object)"A"));
        Assert.False(member.Equals(Member(name: "B")));
        Assert.False(member.Equals(Member(type: "long")));
        Assert.False(member.Equals(Member(shape: EditModelGenerator.Shape.List)));
        Assert.False(member.Equals(Member(element: "long")));
        Assert.False(member.Equals(Member(elementKey: "long")));
        Assert.False(member.Equals(Member(keyType: "string")));
        Assert.False(member.Equals(Member(build: EditModelGenerator.MemberBuild.Initializer)));

        var info = Info();
        Assert.True(info.Equals(Info()));
        Assert.True(info.Equals((object)Info()));
        Assert.Equal(Info(sourceType: "other").GetHashCode(), info.GetHashCode());
        Assert.False(info.Equals(null));
        Assert.False(info.Equals((object)"F"));
        Assert.False(info.Equals(Info(fullName: "G")));
        Assert.False(info.Equals(Info(sourceType: "other")));
        Assert.False(info.Equals(Info(header: "other")));
        Assert.False(info.Equals(Info(hint: "other")));
        Assert.False(info.Equals(Info(buildError: "other")));
        Assert.False(info.Equals(Info(error: "other")));
        Assert.False(info.Equals(Info(members: ImmutableArray<EditModelGenerator.MemberInfo>.Empty)));
        Assert.False(info.Equals(Info(ctorArgs: ImmutableArray<string>.Empty)));
        Assert.False(info.Equals(Info(location: Location.Create("b.cs", default, default))));
    }

    private static EditModelGenerator.MemberInfo Member(
        string name = "A", string type = "int", EditModelGenerator.Shape shape = EditModelGenerator.Shape.Value, string element = "int",
        string elementKey = "int", string keyType = "", EditModelGenerator.MemberBuild build = EditModelGenerator.MemberBuild.Constructor) =>
        new(name, type, shape, element, elementKey, keyType, build);

    private static EditModelGenerator.EditInfo Info(
        string fullName = "F", string sourceType = "S", string header = "H", string hint = "h", string? buildError = null, string? error = null,
        ImmutableArray<EditModelGenerator.MemberInfo>? members = null, ImmutableArray<string>? ctorArgs = null, Location? location = null) =>
        new(fullName, "N", sourceType, "SN", "ns", header, 0, hint, members ?? ImmutableArray.Create(Member()), ctorArgs ?? ImmutableArray.Create("A"), buildError, error,
            location ?? Location.Create("a.cs", default, default));

    [Fact]
    public void Running_twice_reuses_the_first_result()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using NetWasm.UI.Reactive.Models; using System.Collections.Generic;
            public sealed record Dto(int A, List<string> B);
            [EditModel(typeof(Dto))] public partial class DtoEdit;
            """, path: "C:\\p\\S.cs");
        var compilation = CSharpCompilation.Create("T", [tree], References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new EditModelGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        var first = driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).ToList();

        // An unrelated edit: the result compares equal to the last one, so nothing is generated again.
        var edited = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Other { }", path: "C:\\p\\O.cs"));
        driver = driver.RunGenerators(edited);
        var result = driver.GetRunResult();

        Assert.Equal(first, result.GeneratedTrees.Select(t => t.ToString()).ToList());
        Assert.Single(first);
        Assert.All(result.Results[0].TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs), o =>
            Assert.Contains(o.Reason, new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Unchanged }));
    }

    private static List<MetadataReference> References()
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(EditModelAttribute).Assembly.Location));
        return refs;
    }

    /// <summary>The generator's diagnostics and the errors of the code it leaves.</summary>
    private static IReadOnlyList<Diagnostic> Run(string source)
    {
        var compilation = CSharpCompilation.Create(
            "T",
            [CSharpSyntaxTree.ParseText(source, path: "C:\\p\\S.cs")],
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new EditModelGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var errors = output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error);
        return diagnostics.Concat(errors).ToList();
    }
}
