using System.Diagnostics;
using System.IO.Compression;

namespace NetWasm.UI.Tests;

/// <summary>
/// The Brotli files NwUi.AspNetCore.targets adds to a publish, with the real web SDK: they come from its own compression
/// task, which isn't a documented part of it. The client is a stand-in whose <c>Publish</c> writes a few files.
/// </summary>
public sealed class CompressClientBuildTests : IDisposable
{
    private static readonly string Script = string.Concat(Enumerable.Repeat("export const value = 1;", 100));
    private readonly string root = Directory.CreateTempSubdirectory("nwui compress client-").FullName;

    public CompressClientBuildTests()
    {
        Write("Client/Client.csproj", $"""
            <Project>
              <Target Name="Restore" />
              <Target Name="Publish">
                <ItemGroup>
                  <Out Include="index.html;app.mjs;logo.png;browser/Client.wasm;browser/Client.wasm.type-symbols" />
                  <Out Include="vendor.mjs;vendor.mjs.br" Condition="'$(WithItsOwn)' == 'true'" />
                </ItemGroup>
                <Copy SourceFiles="$(MSBuildProjectDirectory)/start.mjs" DestinationFolder="$(PublishDir)" />
                <!-- As versioned files do: the script names the version, and the folder has it. -->
                <WriteLinesToFile Condition="'$(Versioned)' == 'true'" File="$(PublishDir)start.mjs" Lines="import './v/0123456789abcdef/app.mjs'" Overwrite="true" />
                <WriteLinesToFile Condition="'$(Versioned)' == 'true'" File="$(PublishDir)nwui.version.txt" Lines="0123456789abcdef" Overwrite="true" />
                <WriteLinesToFile Condition="'$(Versioned)' == 'true'" File="$(PublishDir)v/0123456789abcdef/app.mjs" Lines="0123456789abcdef" Overwrite="true" />
                <WriteLinesToFile File="$(PublishDir)%(Out.Identity)" Lines="{Script.Replace(";", "%3B", StringComparison.Ordinal)}" Overwrite="true" />
              </Target>
            </Project>
            """);
        Write("Client/start.mjs", "import './app.mjs';" + Script);
        File.SetLastWriteTimeUtc(Full("Client/start.mjs"), DateTime.UtcNow.AddDays(-1));
        Write("Server/Program.cs", "System.Console.WriteLine();");
        Write("Server/Server.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <UseAppHost>false</UseAppHost>
                <NetWasmUIClientProject>../Client/Client.csproj</NetWasmUIClientProject>
              </PropertyGroup>
              <Import Project="{Path.Combine(AppContext.BaseDirectory[..AppContext.BaseDirectory.IndexOf(Path.Combine("tests", "NetWasm.UI.Tests"), StringComparison.Ordinal)], "src", "NetWasm.UI.AspNetCore", "build", "NwUi.AspNetCore.targets")}" />
            </Project>
            """);
    }

    [Fact]
    public void Publishing_adds_a_Brotli_file_next_to_each_file_that_compresses_and_a_build_adds_none()
    {
        Publish();

        Assert.Equal(["app.mjs.br", "browser/Client.wasm.br", "browser/Client.wasm.type-symbols.br", "start.mjs.br"], Compressed("out/client"));
        Assert.Empty(Compressed("Server/bin/Release/net10.0/client"));
        using var brotli = new BrotliStream(File.OpenRead(Full("out/client/browser/Client.wasm.br")), CompressionMode.Decompress);
        Assert.Equal(File.ReadAllText(Full("out/client/browser/Client.wasm")), new StreamReader(brotli).ReadToEnd());
    }

    [Fact]
    public void A_file_the_client_already_compressed_keeps_that_one()
    {
        Publish("-p:WithItsOwn=true");

        Assert.Contains("app.mjs.br", Compressed("out/client"));
        // The stand-in writes the same text to both: the publish neither failed nor replaced it with Brotli.
        Assert.Equal(File.ReadAllText(Full("out/client/vendor.mjs")), File.ReadAllText(Full("out/client/vendor.mjs.br")));
    }

    [Fact]
    public void NetWasmUICompressClient_false_publishes_the_client_as_it_is()
    {
        Publish("-p:NetWasmUICompressClient=false");

        Assert.True(File.Exists(Full("out/client/browser/Client.wasm")));
        Assert.Empty(Compressed("out/client"));
    }

    [Fact]
    public void Versioned_files_turned_off_again_leave_no_script_of_the_version_in_the_same_folder()
    {
        Publish("-p:Versioned=true");
        Assert.Contains("v/0123456789abcdef", File.ReadAllText(Full("out/client/start.mjs")));

        // The source is older than the script that was published.
        Publish();
        Assert.Equal(File.ReadAllText(Full("Client/start.mjs")), File.ReadAllText(Full("out/client/start.mjs")));
        using var brotli = new BrotliStream(File.OpenRead(Full("out/client/start.mjs.br")), CompressionMode.Decompress);
        Assert.Equal(File.ReadAllText(Full("Client/start.mjs")), new StreamReader(brotli).ReadToEnd());
        Assert.False(Directory.Exists(Full("out/client/v/0123456789abcdef")) && Directory.GetFiles(Full("out/client/v/0123456789abcdef")).Length > 0);
        Assert.False(File.Exists(Full("out/client/nwui.version.txt")));
    }

    private string[] Compressed(string folder) =>
        [.. Directory.GetFiles(Full(folder), "*.br", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Full(folder), f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private void Publish(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Full("Server"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in (string[])["publish", "Server.csproj", "-c", "Release", "-o", Full("out"), "-nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false", .. args])
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output + error.Result);
    }

    private string Full(string path) => Path.GetFullPath(Path.Combine(root, path));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), text);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
