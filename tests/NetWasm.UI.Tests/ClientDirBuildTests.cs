using System.Diagnostics;
using System.Text;

namespace NetWasm.UI.Tests;

/// <summary>
/// Where NwUi.AspNetCore.targets builds the client, through MSBuild. The client is a stand-in whose <c>Publish</c> writes
/// the files a real one has into <c>PublishDir</c>, and the server lists what it would publish, so nothing is compiled.
/// </summary>
public sealed class ClientDirBuildTests : IDisposable
{
    // With a space, as the dev server passes the folder on a command line.
    private readonly string root = Directory.CreateTempSubdirectory("nwui client dir-").FullName;

    public ClientDirBuildTests()
    {
        Write("Client/Client.csproj", """
            <Project>
              <Target Name="Restore" />
              <Target Name="Publish">
                <ItemGroup>
                  <Out Include="index.html;Client.dll;browser/Client.wasm;browser/deployment.json" />
                </ItemGroup>
                <WriteLinesToFile File="$(PublishDir)%(Out.Identity)" Lines="new" Overwrite="true" />
              </Target>
            </Project>
            """);
        Write("Server/Pages/Home.cshtml", "source");
        Write("Server/Server.csproj", $"""
            <Project DefaultTargets="Publish">
              <PropertyGroup>
                <Configuration Condition="'$(Configuration)' == ''">Debug</Configuration>
                <OutDir>bin/$(Configuration)/</OutDir>
                <NetWasmUIClientProject>../Client/Client.csproj</NetWasmUIClientProject>
              </PropertyGroup>
              <Target Name="Build" />
              <Target Name="ComputeResolvedFilesToPublishList" />
              <Target Name="Publish" DependsOnTargets="Build;ComputeResolvedFilesToPublishList">
                <WriteLinesToFile File="published.txt" Lines="@(ResolvedFileToPublish->'%(RelativePath)')" Overwrite="true" />
              </Target>
              <Import Project="{Path.Combine(RepoRoot(), "src", "NetWasm.UI.AspNetCore", "build", "NwUi.AspNetCore.targets")}" />
            </Project>
            """);
        Write("Server/bin/Debug/Server.dll", "server");
    }

    [Theory]
    [InlineData("", "Server/bin/Debug/client")]
    [InlineData("built", "Server/built")]
    [InlineData("built/", "Server/built")]
    [InlineData("../out/web", "out/web")]
    public void The_client_is_published_from_its_folder_with_or_without_a_slash_at_the_end(string value, string folder)
    {
        var (code, output) = Build(value);

        Assert.True(code == 0, output);
        AssertPublished();
        Assert.True(File.Exists(Full(folder + "/browser/Client.wasm")), output);
        Assert.False(File.Exists(Full(folder + "/Client.dll")), "The client's .dll is a build artifact.");
        Assert.Equal(Full(folder) + Path.DirectorySeparatorChar, DevSetting("ClientDir"));
    }

    [Fact]
    public void A_full_path_without_a_slash_works_too()
    {
        var (code, output) = Build(Full("elsewhere"));

        Assert.True(code == 0, output);
        AssertPublished();
    }

    [Fact]
    public void The_dev_server_builds_into_the_same_folder_again_and_nothing_old_stays()
    {
        Assert.Equal(0, Build("built").Code);
        Write("Server/built/browser/old.mjs", "old");

        // As ClientDevServer does: the folder is the one the build before wrote down.
        var (code, output) = MSBuild("-t:NetWasmUIPublishClient", "-p:NetWasmUIClientDir=" + DevSetting("ClientDir"));

        Assert.True(code == 0, output);
        Assert.True(File.Exists(Full("Server/built/index.html")));
        Assert.False(File.Exists(Full("Server/built/browser/old.mjs")));
    }

    [Fact]
    public void An_empty_folder_can_be_used()
    {
        Directory.CreateDirectory(Full("Server/built"));

        var (code, output) = Build("built");

        Assert.True(code == 0, output);
        AssertPublished();
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("bin")]
    [InlineData("bin/Debug")]
    [InlineData("../Client")]
    [InlineData("Pages")]
    public void A_folder_that_is_not_the_clients_own_stops_the_build_and_keeps_its_files(string value)
    {
        var (code, output) = Build(value);

        Assert.NotEqual(0, code);
        Assert.Contains("every build empties that folder", output, StringComparison.Ordinal);
        AssertNothingDeleted();
    }

    [Fact]
    public void A_folder_name_that_means_the_whole_output_stops_the_build_too()
    {
        var (code, output) = MSBuild("-p:NetWasmUIClientFolder=.");

        Assert.NotEqual(0, code);
        Assert.Contains("every build empties that folder", output, StringComparison.Ordinal);
        AssertNothingDeleted();
    }

    private void AssertNothingDeleted()
    {
        Assert.True(File.Exists(Full("Server/Server.csproj")));
        Assert.True(File.Exists(Full("Server/Pages/Home.cshtml")));
        Assert.True(File.Exists(Full("Server/bin/Debug/Server.dll")));
        Assert.True(File.Exists(Full("Client/Client.csproj")));
    }

    // Always under NetWasmUIClientFolder, wherever the client was built.
    private void AssertPublished() => Assert.Equal(
        ["client/browser/Client.wasm", "client/browser/deployment.json", "client/index.html"],
        File.ReadAllLines(Full("Server/published.txt")).Select(l => l.Replace('\\', '/')).Order(StringComparer.Ordinal));

    private string DevSetting(string name) => File.ReadAllLines(Full("Server/bin/Debug/netwasmui.dev.txt"))
        .Single(l => l.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..];

    private (int Code, string Output) Build(string clientDir) =>
        clientDir.Length == 0 ? MSBuild() : MSBuild("-p:NetWasmUIClientDir=" + clientDir);

    private (int Code, string Output) MSBuild(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Full("Server"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in (string[])["msbuild", "Server.csproj", "-nologo", "-nodeReuse:false", .. args])
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
        process.BeginOutputReadLine();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error);
    }

    private string Full(string path) => Path.GetFullPath(Path.Combine(root, path));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), text);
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

    public void Dispose() => Directory.Delete(root, recursive: true);
}
