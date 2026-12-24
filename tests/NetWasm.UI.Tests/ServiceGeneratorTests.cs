using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetWasm.UI.Generator;

namespace NetWasm.UI.Tests;

public class ServiceGeneratorTests
{
    private static readonly CSharpParseOptions Parse = CSharpParseOptions.Default
        .WithFeatures(new[] { new KeyValuePair<string, string>("InterceptorsNamespaces", "NetWasm.UI.Generated") });

    [Fact]
    public void Constructor_parameters_become_Inject_calls()
    {
        var (generated, diagnostics, errors) = Run("""
            namespace App;
            public interface IClock { }
            public interface IApi { }
            internal sealed class Api(IClock clock, System.Net.Http.HttpClient http) : IApi { }
            internal sealed class Clock : IClock { }
            public static class Setup
            {
                public static NetWasm.UI.Services Create() =>
                    new NetWasm.UI.Services().AddLazy<IApi, Api>().AddLazy<IClock, Clock>().AddLazy<Clock>();
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Contains(
            "services.AddLazy<global::App.IApi>(static () => new global::App.Api(global::NetWasm.UI.Html.Inject<global::App.IClock>(), global::NetWasm.UI.Html.Inject<global::System.Net.Http.HttpClient>()));",
            generated);
        Assert.Contains("services.AddLazy<global::App.IClock>(static () => new global::App.Clock());", generated);
        Assert.Contains("services.AddLazy<global::App.Clock>(static () => new global::App.Clock());", generated);
    }

    [Theory]
    [InlineData("public abstract class Svc { }", "non-abstract class")]
    [InlineData("public sealed class Svc { public Svc() { } public Svc(int x) { } }", "more than one accessible constructor")]
    [InlineData("public sealed class Svc { private Svc() { } }", "no public or internal constructor")]
    [InlineData("public sealed class Svc { public Svc(ref int x) { } }", "ref, out, in or params")]
    [InlineData("public sealed class Svc { public Svc(params int[] x) { } }", "ref, out, in or params")]
    public void Unconstructable_services_report_NWUI010(string type, string message)
    {
        var (_, diagnostics, _) = Run($$"""
            {{type}}
            public static class Setup
            {
                public static NetWasm.UI.Services Create() => new NetWasm.UI.Services().AddLazy<Svc>();
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal("NWUI010", d.Id);
        Assert.Contains(message, d.GetMessage());
    }

    [Fact]
    public void Private_nested_services_report_NWUI010()
    {
        var (_, diagnostics, _) = Run("""
            public static class Setup
            {
                private sealed class Hidden { }
                public static NetWasm.UI.Services Create() => new NetWasm.UI.Services().AddLazy<Hidden>();
            }
            """);

        Assert.Contains("public or internal", Assert.Single(diagnostics).GetMessage());
    }

    [Fact]
    public void AddSingleton_on_the_app_builder_services_is_rewritten()
    {
        var (generated, diagnostics, errors) = Run("""
            namespace App;
            public interface IClock { }
            internal sealed class Clock : IClock { }
            internal sealed class CartStore(IClock clock) { }
            public static class Setup
            {
                public static void Configure(NetWasm.UI.NetWasmAppBuilder builder) =>
                    builder.Services.AddSingleton<IClock, Clock>().AddSingleton<CartStore>();
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Contains("public static global::NetWasm.UI.NetWasmAppServices AddSingleton", generated);
        Assert.Contains("services.AddSingleton<global::App.IClock>(static () => new global::App.Clock());", generated);
        Assert.Contains(
            "services.AddSingleton<global::App.CartStore>(static () => new global::App.CartStore(global::NetWasm.UI.Html.Inject<global::App.IClock>()));",
            generated);
    }

    [Fact]
    public void Unconstructable_singletons_report_NWUI010_with_the_method_name()
    {
        var (_, diagnostics, _) = Run("""
            public abstract class Svc { }
            public static class Setup
            {
                public static void Configure(NetWasm.UI.NetWasmAppBuilder builder) => builder.Services.AddSingleton<Svc>();
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal("NWUI010", d.Id);
        Assert.Contains("created by AddSingleton<…>()", d.GetMessage());
    }

    [Fact]
    public void Factory_overloads_and_other_AddLazy_methods_are_ignored()
    {
        var (generated, diagnostics, errors) = Run("""
            public sealed class Svc { }
            public sealed class Other { public Other AddLazy<T>() => this; }
            public static class Setup
            {
                public static NetWasm.UI.Services Create()
                {
                    new Other().AddLazy<Svc>();
                    new NetWasm.UI.NetWasmAppBuilder("http://localhost/").Services.AddSingleton(() => new Svc());
                    return new NetWasm.UI.Services().AddLazy(() => new Svc());
                }
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Null(generated);
    }

    [Fact]
    public void Mount_of_a_root_type_is_rewritten_to_a_constructor_call()
    {
        var (generated, diagnostics, errors) = Run("""
            namespace App;
            public sealed class Root : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => null!; }
            public static class Setup
            {
                public static void Start(NetWasm.UI.NetWasmApplication app) => app.Mount<Root>("#a").Mount<Root>();
                public static void Generic<T>(NetWasm.UI.NetWasmApplication app) where T : NetWasm.UI.Component, new() => app.Mount<T>();
            }
            """, new MountGenerator());

        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(generated!, "public static "));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(generated!, "InterceptsLocation(Attribute)?\\(1,").Count);
        Assert.Contains("app.Mount(new global::App.Root(), selector);", generated);
    }

    [Theory]
    [InlineData("public sealed class Page<T> : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => null!; }\npublic static class S { public static void Start<T>(NetWasm.UI.NetWasmApplication app) => app.Mount<Page<T>>(\"#a\"); }")]
    [InlineData("public class Outer<T> { public void M(NetWasm.UI.NetWasmApplication a) => a.Mount<Inner>(\"#a\"); public sealed class Inner : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => null!; } }")]
    public void Mount_of_an_open_root_type_is_not_intercepted(string source)
    {
        var (generated, diagnostics, errors) = Run(source, new MountGenerator());

        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Null(generated);
    }

    [Fact]
    public void Mount_of_a_root_another_generator_emits_resolves_it_like_the_call_site()
    {
        // App and Pages.Home don't exist yet when the generator runs, as for roots written in .nwui files.
        var (generated, diagnostics, errors) = Run("""
            using Shop.Pages;
            namespace Shop.Client;
            public static class Setup
            {
                public static void Start(NetWasm.UI.NetWasmApplication app) => app.Mount<App>("#a").Mount<Home>("#b");
            }
            """, new MountGenerator(), """
            namespace Shop.Client { public sealed class App : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => null!; } }
            namespace Shop.Pages { public sealed class Home : NetWasm.UI.Component { protected override NetWasm.UI.Node Build() => null!; } }
            """);

        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Contains("app.Mount(new App(), selector);", generated);
    }

    private static (string? Generated, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> Errors) Run(string source, IIncrementalGenerator? generator = null, string? generatedLater = null)
    {
        var refs = new List<MetadataReference>();
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            refs.Add(MetadataReference.CreateFromFile(path));
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(Component).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "T",
            new[] { CSharpSyntaxTree.ParseText(source, Parse, path: "C:\\p\\Setup.cs") },
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { (generator ?? new ServiceGenerator()).AsSourceGenerator() },
            parseOptions: Parse);

        var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var generated = run.GetRunResult().GeneratedTrees.Length == 0
            ? null
            : string.Join("\n", run.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
        if (generatedLater is not null)
        {
            output = output.AddSyntaxTrees(CSharpSyntaxTree.ParseText(generatedLater, Parse, path: "C:\\p\\Later.cs"));
        }

        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        return (generated, diagnostics, errors);
    }
}