using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NetWasm.UI.Tests;

/// <summary>
/// The served path of a library asset (<c>NwUiAsset</c>, src/NetWasm.UI/build/NetWasm.UI.targets): the path below the
/// project, or the item's <c>AssetPath</c> when it sets one. Runs the library's pack target on a small project and
/// compares the <c>build/&lt;PackageId&gt;.targets</c> it generates with <c>AssetSnapshots/MyLib.targets</c>. Assets
/// can also come from a target that runs before <c>NwUiPrepareAssets</c>. A rooted path, a <c>..</c> segment or two
/// assets at one path are build errors.
/// </summary>
public class AssetPathTests
{
    private const string Snapshot = "tests/NetWasm.UI.Tests/AssetSnapshots/MyLib.targets";

    [Fact]
    public void Assets_are_served_below_the_project_unless_they_set_an_AssetPath()
    {
        var (packed, generated) = Pack("""
              <ItemGroup>
                <NwUiAsset Include="styles\button.css" />
                <NwUiAsset Include="js\focus.mjs" Module="mylib.focus" />
                <NwUiAsset Include="obj\Debug\styles\bundle.css" AssetPath="MyLib.styles.css" />
                <NwUiAsset Include="obj\Debug\themes.css" AssetPath="themes\dark.css" />
              </ItemGroup>
            """);

        Assert.Equal(
            new[]
            {
                "build/MyLib.targets",
                "buildTransitive/MyLib.targets",
                "nwui-assets/MyLib.styles.css",
                "nwui-assets/js/focus.mjs",
                "nwui-assets/styles/button.css",
                "nwui-assets/themes/dark.css",
            },
            packed);
        // MSBuild on Linux and macOS writes the '\' of the include path as '/', so separators aren't compared.
        Assert.Equal(File.ReadAllText(Path.Combine(RepoRoot(), Snapshot)).Replace("\r\n", "\n").Replace('\\', '/'), generated!.Replace('\\', '/'));
    }

    /// <summary>
    /// A target listed in <c>NwUiPrepareAssetsDependsOn</c>, or run before <c>NwUiPrepareAssets</c>, runs before the
    /// assets are computed, also when an app calls <c>GetNwUiAssets</c> on the library alone, so an asset it adds is
    /// served and packed like a declared one.
    /// </summary>
    [Theory]
    [InlineData("""<PropertyGroup><NwUiPrepareAssetsDependsOn>$(NwUiPrepareAssetsDependsOn);AddGenerated</NwUiPrepareAssetsDependsOn></PropertyGroup><Target Name="AddGenerated">""")]
    [InlineData("""<Target Name="AddGenerated" BeforeTargets="NwUiPrepareAssets">""")]
    public void Assets_added_by_a_NwUiPrepareAssets_target_are_packed(string hook)
    {
        var (packed, generated) = Pack($$"""
              {{hook}}
                <ItemGroup>
                  <NwUiAsset Include="obj\gen\bundle.css" AssetPath="MyLib.styles.css" />
                </ItemGroup>
              </Target>
            """);

        Assert.Equal(new[] { "build/MyLib.targets", "buildTransitive/MyLib.targets", "nwui-assets/MyLib.styles.css" }, packed);
        Assert.Contains("AssetPath=\"MyLib.styles.css\"", generated);
    }

    /// <summary>
    /// The served path stays below <c>_content/&lt;PackageId&gt;/</c>: a rooted path or a <c>..</c> segment is a build
    /// error naming the item, also for a file outside the project without an <c>AssetPath</c>.
    /// </summary>
    [Theory]
    [InlineData("AssetPath=\"C:\\x.css\"", "'C:/x.css', which is rooted")]
    [InlineData("AssetPath=\"c:x.css\"", "'c:x.css', which is rooted")]
    [InlineData("AssetPath=\"/x.css\"", "'/x.css', which is rooted")]
    [InlineData("AssetPath=\"\\x.css\"", "'/x.css', which is rooted")]
    [InlineData("AssetPath=\"\\\\server\\share\\x.css\"", "'//server/share/x.css', which is rooted")]
    [InlineData("AssetPath=\"../x.css\"", "'../x.css', which leaves _content/MyLib/ through '..'")]
    [InlineData("AssetPath=\"css\\..\\..\\x.css\"", "'css/../../x.css', which leaves _content/MyLib/ through '..'")]
    [InlineData("AssetPath=\"css/..\"", "'css/..', which leaves _content/MyLib/ through '..'")]
    [InlineData("", "'../shared/x.css', which leaves _content/MyLib/ through '..'")]
    public void An_AssetPath_outside_the_package_folder_is_an_error(string assetPath, string error)
    {
        var output = PackFails($$"""
              <ItemGroup>
                <NwUiAsset Include="..\shared\x.css" {{assetPath}} />
              </ItemGroup>
            """);

        Assert.Contains("has the AssetPath " + error, output, StringComparison.Ordinal);
    }

    /// <summary>Two assets at one served path, ignoring case, declared or computed from the file's place: an error naming both.</summary>
    [Theory]
    [InlineData("obj\\a.css", "AssetPath=\"site.css\"", "site.css")]
    [InlineData("obj\\a.css", "AssetPath=\"SITE.css\"", "site.css")]
    [InlineData("css\\site.css", "", "css/site.css")]
    public void Two_assets_at_one_AssetPath_are_an_error(string include, string assetPath, string other)
    {
        var output = PackFails($$"""
              <ItemGroup>
                <NwUiAsset Include="{{include}}" {{assetPath}} />
                <NwUiAsset Include="obj\b.css" AssetPath="{{other}}" />
              </ItemGroup>
            """);

        Assert.Contains("have the same AssetPath", output, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(include.Replace('\\', '/')) + "'", output, StringComparison.Ordinal);
        Assert.Contains("b.css'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Paths_that_only_look_like_parents_are_fine()
    {
        var (packed, _) = Pack("""
              <ItemGroup>
                <NwUiAsset Include="obj\a.css" AssetPath="..a/b..c/x..css" />
              </ItemGroup>
            """);

        Assert.Contains("nwui-assets/..a/b..c/x..css", packed);
    }

    [Fact]
    public void A_library_without_assets_packs_nothing_extra()
    {
        var (packed, generated) = Pack(string.Empty);

        Assert.Empty(packed);
        Assert.Null(generated);
    }

    /// <summary>
    /// A library that packs assets and its own <c>build/MyLib.targets</c> (template hooks, say): the generated asset file
    /// takes the name NuGet imports, the library's file is packed as <c>MyLib.package.targets</c> and imported from it, so
    /// both work for an app that only references the package. Its own props are left as they are.
    /// </summary>
    [Theory]
    [InlineData("None", "build/", "build/MyLib.package.targets")]
    [InlineData("None", "build\\MyLib.targets;buildTransitive\\MyLib.targets", "build/MyLib.package.targets;buildTransitive/MyLib.package.targets")]
    [InlineData("Content", "build/", "build/MyLib.package.targets")]
    [InlineData("Content", "build/MyLib.targets", "build/MyLib.package.targets")]
    public void A_library_with_assets_keeps_its_own_build_targets(string itemType, string packagePath, string movedTo)
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-pack-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "build"));
            File.WriteAllText(Path.Combine(dir, "build", "MyLib.props"), "<Project><PropertyGroup><MyLibProps>$(MyLibProps)1</MyLibProps><NetWasmUITemplateBlocks>$(NetWasmUITemplateBlocks);docs</NetWasmUITemplateBlocks></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "build", "MyLib.targets"), "<Project><PropertyGroup><MyLibTargets>1</MyLibTargets></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "theme.css"), ".a { }");
            var targets = Path.Combine(root, "src", "NetWasm.UI", "build", "NetWasm.UI.targets");
            File.WriteAllText(Path.Combine(dir, "MyLib.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <Version>1.0.0</Version>
                    <NoWarn>$(NoWarn);NU5128</NoWarn>
                  </PropertyGroup>
                  <ItemGroup>
                    <NwUiAsset Include="theme.css" />
                    <{{itemType}} Include="build/MyLib.props" Pack="true" PackagePath="build/" />
                    <{{itemType}} Include="build/MyLib.targets" Pack="true" PackagePath="{{packagePath}}" />
                  </ItemGroup>
                  <Import Project="{{targets}}" />
                </Project>
                """);

            var output = Run(dir, "pack", "-o", "out");
            Assert.DoesNotContain("NU5118", output, StringComparison.Ordinal);

            using var package = System.IO.Compression.ZipFile.OpenRead(Path.Combine(dir, "out", "MyLib.1.0.0.nupkg"));
            string Read(string name) => new StreamReader(package.GetEntry(name)!.Open()).ReadToEnd();
            var files = package.Entries.Select(e => e.FullName).Where(n => n.StartsWith("build", StringComparison.Ordinal) || n.StartsWith("nwui-assets", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

            var expected = new[] { "build/MyLib.props", "build/MyLib.targets", "buildTransitive/MyLib.props", "buildTransitive/MyLib.targets", "nwui-assets/theme.css" }
                .Concat(movedTo.Split(';'))
                .Order(StringComparer.Ordinal);
            Assert.Equal(expected, files);
            Assert.Contains("<MyLibProps>$(MyLibProps)1</MyLibProps>", Read("build/MyLib.props"), StringComparison.Ordinal);
            Assert.Contains("<Import Project=\"$(MSBuildThisFileDirectory)../build/MyLib.props\"", Read("buildTransitive/MyLib.props").Replace('\\', '/'), StringComparison.Ordinal);
            foreach (var moved in movedTo.Split(';'))
            {
                Assert.Contains("<MyLibTargets>1</MyLibTargets>", Read(moved), StringComparison.Ordinal);
            }

            var generated = Read("build/MyLib.targets").Replace('\\', '/');
            Assert.Contains("AssetPath=\"theme.css\"", generated, StringComparison.Ordinal);
            Assert.Contains("<Import Project=\"$(MSBuildThisFileDirectory)MyLib.package.targets\" Condition=\"Exists('$(MSBuildThisFileDirectory)MyLib.package.targets')\" />", generated, StringComparison.Ordinal);

            // NuGet imports buildTransitive/MyLib.targets: the library's targets are found from there too.
            var consumer = Path.Combine(dir, "consumer");
            Directory.CreateDirectory(consumer);
            File.WriteAllText(Path.Combine(consumer, "App.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <RestoreSources>{{Path.Combine(dir, "out")}}</RestoreSources>
                    <RestorePackagesPath>{{Path.Combine(dir, "packages")}}</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup><PackageReference Include="MyLib" Version="1.0.0" /></ItemGroup>
                </Project>
                """);
            Run(consumer, "restore");
            var values = Run(consumer, "msbuild", "-getProperty:MyLibProps", "-getProperty:MyLibTargets", "-getProperty:NetWasmUITemplateBlocks");
            Assert.Contains("\"MyLibProps\": \"1\"", values, StringComparison.Ordinal); // imported once
            Assert.Contains("\"MyLibTargets\": \"1\"", values, StringComparison.Ordinal);
            Assert.Contains("\"NetWasmUITemplateBlocks\": \";docs\"", values, StringComparison.Ordinal);

            // An app that gets MyLib through another package gets its props (the block tag) as well as its targets.
            var mid = Path.Combine(dir, "mid");
            Directory.CreateDirectory(mid);
            File.WriteAllText(Path.Combine(mid, "Mid.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <Version>1.0.0</Version>
                    <RestoreSources>{{Path.Combine(dir, "out")}}</RestoreSources>
                    <RestorePackagesPath>{{Path.Combine(dir, "packages")}}</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup><PackageReference Include="MyLib" Version="1.0.0" /></ItemGroup>
                </Project>
                """);
            Run(mid, "pack", "-o", Path.Combine(dir, "out"));
            var indirect = Path.Combine(dir, "indirect");
            Directory.CreateDirectory(indirect);
            File.WriteAllText(Path.Combine(indirect, "App.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <RestoreSources>{{Path.Combine(dir, "out")}}</RestoreSources>
                    <RestorePackagesPath>{{Path.Combine(dir, "packages")}}</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup><PackageReference Include="Mid" Version="1.0.0" /></ItemGroup>
                </Project>
                """);
            Run(indirect, "restore");
            values = Run(indirect, "msbuild", "-getProperty:MyLibProps", "-getProperty:MyLibTargets", "-getProperty:NetWasmUITemplateBlocks");
            Assert.Contains("\"MyLibProps\": \"1\"", values, StringComparison.Ordinal);
            Assert.Contains("\"MyLibTargets\": \"1\"", values, StringComparison.Ordinal);
            Assert.Contains("\"NetWasmUITemplateBlocks\": \";docs\"", values, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// The library's own <c>build/MyLib.props</c>, as a None or Content item, by file or folder, gets a generated
    /// <c>buildTransitive/MyLib.props</c> that imports it; one of its own in <c>buildTransitive/</c>, a props file of another
    /// name, or a library without assets gets none.
    /// </summary>
    [Theory]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"build\\MyLib.props\" Pack=\"true\" PackagePath=\"build/\" />", true)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"p\\x.props\" Pack=\"true\" PackagePath=\"build\\MyLib.props\" />", true)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><Content Include=\"build\\MyLib.props\" PackagePath=\"build\" />", true)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><Content Include=\"p\\x.props\" PackagePath=\"lib;build/MyLib.props\" />", true)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"build\\MyLib.props\" Pack=\"true\" PackagePath=\"build/;buildTransitive/\" />", false)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"build\\MyLib.props\" Pack=\"true\" PackagePath=\"build/\" /><Content Include=\"t\\MyLib.props\" PackagePath=\"buildTransitive/\" />", false)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"build\\MyLib.props\" PackagePath=\"build/\" />", false)] // not packed
    [InlineData("<NwUiAsset Include=\"a.css\" /><Content Include=\"build\\MyLib.props\" Pack=\"false\" PackagePath=\"build/\" />", false)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"build\\Other.props\" Pack=\"true\" PackagePath=\"build/\" />", false)]
    [InlineData("<NwUiAsset Include=\"a.css\" /><None Include=\"x\\MyLib.props\" Pack=\"true\" PackagePath=\"buildx/\" />", false)]
    [InlineData("<None Include=\"build\\MyLib.props\" Pack=\"true\" PackagePath=\"build/\" />", false)] // no assets
    public void A_library_with_assets_gets_its_build_props_imported_transitively(string items, bool imported)
    {
        var (packed, _) = Pack($"<ItemGroup>{items}</ItemGroup>");

        Assert.Equal(imported, packed.Contains("buildTransitive/MyLib.props"));
    }

    [Fact]
    public void A_library_without_its_own_build_targets_gets_no_import()
    {
        var (_, generated) = Pack("""
              <ItemGroup>
                <NwUiAsset Include="styles\button.css" />
                <None Include="build\Other.targets" Pack="true" PackagePath="build/" />
              </ItemGroup>
            """);

        Assert.DoesNotContain("<Import", generated!, StringComparison.Ordinal);
    }

    /// <summary>The library's pack target on <paramref name="content"/> fails: its output.</summary>
    private static string PackFails(string content)
    {
        var dir = Directory.CreateTempSubdirectory("nwui-assets-").FullName;
        try
        {
            WriteProject(dir, content);
            return Run(dir, ["msbuild", "MyLib.proj", "-t:_NwUiTestPack"], expectFailure: true);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void WriteProject(string dir, string content)
    {
        var targets = Path.Combine(RepoRoot(), "src", "NetWasm.UI", "build", "NetWasm.UI.targets");
        File.WriteAllText(Path.Combine(dir, "MyLib.proj"), $$"""
            <Project>
              <PropertyGroup>
                <AssemblyName>MyLib</AssemblyName>
                <TargetFramework>netstandard2.1</TargetFramework>
                <IntermediateOutputPath>obj\</IntermediateOutputPath>
              </PropertyGroup>
            {{content}}
              <Target Name="_NwUiTestPack" DependsOnTargets="_NwUiPackAssets" Returns="@(TfmSpecificPackageFile)" />
              <Import Project="{{targets}}" />
            </Project>
            """);
    }

    /// <summary>
    /// Runs the library's pack target on a project named MyLib with <paramref name="content"/>: the package paths it adds,
    /// and the generated <c>build/MyLib.targets</c> (null when none).
    /// </summary>
    private static (string[] Packed, string? Generated) Pack(string content)
    {
        var dir = Directory.CreateTempSubdirectory("nwui-assets-").FullName;
        try
        {
            WriteProject(dir, content);

            var result = MSBuild(dir, "MyLib.proj", "-t:_NwUiTestPack", "-getTargetResult:_NwUiTestPack");
            var packed = JsonDocument.Parse(result).RootElement
                .GetProperty("TargetResults").GetProperty("_NwUiTestPack").GetProperty("Items")
                .EnumerateArray()
                .Select(i => i.GetProperty("PackagePath").GetString()!.Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();
            var file = Path.Combine(dir, "obj", "nwui", "MyLib.targets");
            return (packed, File.Exists(file) ? File.ReadAllText(file).Replace("\r\n", "\n") : null);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string MSBuild(string dir, params string[] args) => Run(dir, ["msbuild", .. args]);

    private static string Run(string dir, params string[] args) => Run(dir, args, expectFailure: false);

    /// <summary>Runs <c>dotnet</c> with <paramref name="args"/> in <paramref name="dir"/>; fails the test on a non-zero exit (or, with <paramref name="expectFailure"/>, on success). Returns the output.</summary>
    private static string Run(string dir, string[] args, bool expectFailure)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(args[0]);
        start.ArgumentList.Add("-nologo");
        start.ArgumentList.Add("-nodeReuse:false");
        foreach (var a in args.Skip(1))
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
        process.BeginOutputReadLine();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (expectFailure)
        {
            Assert.True(process.ExitCode != 0, $"dotnet {args[0]} succeeded:\n{output}");
            return output + error;
        }

        Assert.True(process.ExitCode == 0, $"dotnet {args[0]} failed ({process.ExitCode}):\n{output}\n{error}");
        return output.ToString();
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetWasm.UI.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NetWasm.UI.slnx not found above " + AppContext.BaseDirectory);
    }
}
