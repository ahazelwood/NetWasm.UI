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

    private static string MSBuild(string dir, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add("-nologo");
        start.ArgumentList.Add("-nodeReuse:false");
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
        process.BeginOutputReadLine();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"dotnet msbuild failed ({process.ExitCode}):\n{output}\n{error}");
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
