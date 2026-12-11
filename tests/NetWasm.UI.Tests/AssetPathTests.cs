using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NetWasm.UI.Tests;

/// <summary>
/// The served path of a library asset (<c>NwUiAsset</c>, src/NetWasm.UI/build/NetWasm.UI.targets): the path below the
/// project, or the item's <c>AssetPath</c> when it sets one. Runs the library's pack target on a small project and
/// compares the <c>build/&lt;PackageId&gt;.targets</c> it generates with <c>AssetSnapshots/MyLib.targets</c>. Assets
/// can also come from a target listed in <c>NwUiComputeOwnAssetsDependsOn</c>.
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
                <NwUiAsset Include="obj\Debug\themes.css" AssetPath="\themes\dark.css" />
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
    /// A target in <c>NwUiComputeOwnAssetsDependsOn</c> runs before the assets are computed, also when an app calls
    /// <c>GetNwUiAssets</c> on the library alone, so an asset it adds is served and packed like a declared one.
    /// </summary>
    [Fact]
    public void Assets_added_by_a_NwUiComputeOwnAssetsDependsOn_target_are_packed()
    {
        var (packed, generated) = Pack("""
              <PropertyGroup>
                <NwUiComputeOwnAssetsDependsOn>$(NwUiComputeOwnAssetsDependsOn);AddGenerated</NwUiComputeOwnAssetsDependsOn>
              </PropertyGroup>
              <Target Name="AddGenerated">
                <ItemGroup>
                  <NwUiAsset Include="obj\gen\bundle.css" AssetPath="MyLib.styles.css" />
                </ItemGroup>
              </Target>
            """);

        Assert.Equal(new[] { "build/MyLib.targets", "buildTransitive/MyLib.targets", "nwui-assets/MyLib.styles.css" }, packed);
        Assert.Contains("AssetPath=\"MyLib.styles.css\"", generated);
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
    [InlineData("build/", "build/MyLib.package.targets")]
    [InlineData("build\\MyLib.targets;buildTransitive\\MyLib.targets", "build/MyLib.package.targets;buildTransitive/MyLib.package.targets")]
    public void A_library_with_assets_keeps_its_own_build_targets(string packagePath, string movedTo)
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-pack-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "build"));
            File.WriteAllText(Path.Combine(dir, "build", "MyLib.props"), "<Project><PropertyGroup><MyLibProps>1</MyLibProps></PropertyGroup></Project>");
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
                    <None Include="build/MyLib.props" Pack="true" PackagePath="build/" />
                    <None Include="build/MyLib.targets" Pack="true" PackagePath="{{packagePath}}" />
                  </ItemGroup>
                  <Import Project="{{targets}}" />
                </Project>
                """);

            var output = Run(dir, "pack", "-o", "out");
            Assert.DoesNotContain("NU5118", output, StringComparison.Ordinal);

            using var package = System.IO.Compression.ZipFile.OpenRead(Path.Combine(dir, "out", "MyLib.1.0.0.nupkg"));
            string Read(string name) => new StreamReader(package.GetEntry(name)!.Open()).ReadToEnd();
            var files = package.Entries.Select(e => e.FullName).Where(n => n.StartsWith("build", StringComparison.Ordinal) || n.StartsWith("nwui-assets", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

            var expected = new[] { "build/MyLib.props", "build/MyLib.targets", "buildTransitive/MyLib.targets", "nwui-assets/theme.css" }
                .Concat(movedTo.Split(';'))
                .Order(StringComparer.Ordinal);
            Assert.Equal(expected, files);
            Assert.Contains("<MyLibProps>1</MyLibProps>", Read("build/MyLib.props"), StringComparison.Ordinal);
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
            var values = Run(consumer, "msbuild", "-getProperty:MyLibProps", "-getProperty:MyLibTargets");
            Assert.Contains("\"MyLibProps\": \"1\"", values, StringComparison.Ordinal);
            Assert.Contains("\"MyLibTargets\": \"1\"", values, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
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

    /// <summary>
    /// Runs the library's pack target on a project named MyLib with <paramref name="content"/>: the package paths it adds,
    /// and the generated <c>build/MyLib.targets</c> (null when none).
    /// </summary>
    private static (string[] Packed, string? Generated) Pack(string content)
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("nwui-assets-").FullName;
        try
        {
            var targets = Path.Combine(root, "src", "NetWasm.UI", "build", "NetWasm.UI.targets");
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

    /// <summary>Runs <c>dotnet</c> with <paramref name="args"/> in <paramref name="dir"/>; fails the test on a non-zero exit. Returns the output.</summary>
    private static string Run(string dir, params string[] args)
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
