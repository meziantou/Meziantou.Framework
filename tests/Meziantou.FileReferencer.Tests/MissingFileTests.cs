using System.Net;
using System.Net.Sockets;
using Meziantou.Framework;

namespace Meziantou.FileReferencer.Tests;

public sealed class MissingFileTests : IAsyncLifetime
{
    private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _directory.DisposeAsync();

    [Theory]
    [InlineData("missing.txt")]
    [InlineData("missing-folder/missing.txt")]
    public async Task CommentMarker_ReportsErrorAndProcessesOtherFiles(string reference)
    {
        CreateFile("ref.txt", "ref");
        var invalidContent = $"""
            // ref:{reference}
            old
            // endref
            """;
        var invalidPath = CreateFile("invalid.cs", invalidContent);
        var validPath = CreateFile("valid.cs", """
            // ref:ref.txt
            // endref
            """);

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal(Normalize(invalidContent), await File.ReadAllTextAsync(invalidPath, TestContext.Current.CancellationToken));
        Assert.Equal(Normalize("""
            // ref:ref.txt
            ref
            // endref
            """), await File.ReadAllTextAsync(validPath, TestContext.Current.CancellationToken));

        Assert.Equal(1, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task CommentMarker_OtherReferencesOfTheFileAreUpdated()
    {
        CreateFile("ref.txt", "ref");
        var path = CreateFile("test.cs", """
            // ref:missing-folder/missing.txt
            old
            // endref
            // ref:ref.txt
            // endref
            """);

        Assert.Equal(1, Run(path));
        Assert.Equal(Normalize("""
            // ref:missing-folder/missing.txt
            old
            // endref
            // ref:ref.txt
            ref
            // endref
            """), await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task XmlDoc_ReportsError()
    {
        var content = """
            /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="missing-folder/missing.cs">old</code>
            class A;
            """;
        var path = CreateFile("test.cs", content);

        Assert.Equal(1, Run(path));
        Assert.Equal(Normalize(content), await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FileReferences_ReportsErrorAndProcessesOtherReferences()
    {
        CreateFile("refs/LICENSE.txt", "dummy");
        CreateFile("README.txt", "old");
        CreateFile("FileReferences.json", """
            {
                "references": {
                    "README.txt": {
                        "ref": "./missing-folder/README.txt"
                    },
                    "LICENSE.txt": {
                        "ref": "./refs/LICENSE.txt"
                    }
                }
            }
            """);

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal("old", await File.ReadAllTextAsync(_directory.GetFullPath("README.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("dummy", await File.ReadAllTextAsync(_directory.GetFullPath("LICENSE.txt"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{ invalid")]
    [InlineData("")]
    [InlineData("""{ "references": [] }""")]
    public void FileReferences_InvalidJson_ReportsError(string content)
    {
        var path = CreateFile("FileReferences.json", content);

        Assert.Equal(1, Run(path));
        Assert.Equal(1, Run(path, "--check"));
    }

    [Fact]
    public async Task FileReferences_CannotWriteFile_ReportsErrorAndProcessesOtherReferences()
    {
        CreateFile("source.txt", "dummy");
        Directory.CreateDirectory(_directory.GetFullPath("folder"));
        var path = CreateFile("FileReferences.json", """
            {
                "references": {
                    "folder": { "ref": "source.txt" },
                    "missing-folder/a.txt": { "ref": "source.txt" },
                    "b.txt": { "ref": "source.txt" }
                }
            }
            """);

        Assert.Equal(1, Run(path));
        Assert.Equal("dummy", await File.ReadAllTextAsync(_directory.GetFullPath("b.txt"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData]
    [InlineData("--check")]
    [InlineData("--git-tracked-only")]
    public async Task PathThatDoesNotExist_ReportsErrorAndProcessesOtherPaths(params string[] options)
    {
        CreateFile("ref.txt", "ref");
        var path = CreateFile("test.yml", "# ref:ref.txt\n# endref\n");

        Assert.Equal(1, Run([_directory.GetFullPath("missing"), .. options]));
        Assert.Equal(1, Run(_directory.GetFullPath("missing"), path));
        Assert.Equal("# ref:ref.txt\nref\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadOnlyFile_ReportsErrorAndProcessesOtherFiles()
    {
        global::Xunit.Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "The permissions do not apply to root");

        CreateFile("ref.txt", "ref");
        var readOnlyPath = CreateFile("a.yml", "# ref:ref.txt\n# endref\n");
        var path = CreateFile("b.yml", "# ref:ref.txt\n# endref\n");
        File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(1, Run(_directory.FullPath));
            Assert.Equal("# ref:ref.txt\n# endref\n", await File.ReadAllTextAsync(readOnlyPath, TestContext.Current.CancellationToken));
            Assert.Equal("# ref:ref.txt\nref\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.SetAttributes(readOnlyPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task LinkToMissingFile_ReportsErrorAndProcessesOtherFiles()
    {
        CreateSymbolicLink(() => File.CreateSymbolicLink(_directory.GetFullPath("aa"), "nowhere"));
        CreateFile("ref.txt", "ref");
        var path = CreateFile("b.yml", "# ref:ref.txt\n# endref\n");

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal("# ref:ref.txt\nref\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LinkToParentFolder_IsNotFollowed()
    {
        var path = CreateFile("folder/b.yml", "# ref:ref.txt\n# endref\n");
        CreateSymbolicLink(() => Directory.CreateSymbolicLink(_directory.GetFullPath("folder/link"), _directory.FullPath));
        CreateFile("folder/ref.txt", "ref");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:ref.txt\nref\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SameFileWithSeveralPaths_IsUpdatedOnce()
    {
        CreateFile("ref.txt", "ref");
        var path = CreateFile("a.yml", "# ref:ref.txt\n# endref\n");
        CreateSymbolicLink(() => File.CreateSymbolicLink(_directory.GetFullPath("b.yml"), "a.yml"));

        Assert.Equal(0, Run(_directory.FullPath, path, _directory.GetFullPath("./a.yml")));
        Assert.Equal("# ref:ref.txt\nref\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.NotNull(new FileInfo(_directory.GetFullPath("b.yml")).LinkTarget);
    }

    [Fact]
    public async Task UnknownCharset_ReportsErrorAndProcessesOtherReferences()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var response = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) is { Length: > 0 })
            {
            }

            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=foo-bar\r\nContent-Length: 1\r\nConnection: close\r\n\r\na"u8.ToArray(), TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        CreateFile("ref.txt", "ref");
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/file.txt";
        var path = CreateFile("test.yml", $"# ref:{url}\nold\n# endref\n# ref:ref.txt\n# endref\n");

        Assert.Equal(1, Run(path));
        await response;
        Assert.Equal($"# ref:{url}\nold\n# endref\n# ref:ref.txt\nref\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DownloadTimeout_IsReportedAsAReferenceError()
    {
        var exception = await Assert.ThrowsAsync<ReferenceException>(() => FileDownloader.DownloadAsync<string>([], new Uri("https://example.com/a.txt"), (_, _) => throw new TaskCanceledException(), TestContext.Current.CancellationToken));
        Assert.Contains("https://example.com/a.txt", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidPath_ReportsError()
    {
        var content = "# ref:a\0b\nold\n# endref\n";
        var path = CreateFile("test.yml", content);

        Assert.Equal(1, Run(path));
        Assert.Equal(content, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    private static void CreateSymbolicLink(Action create)
    {
        try
        {
            create();
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("Creating symbolic links requires a privilege");
        }
    }

    private string CreateFile(string fileName, string content)
    {
        var path = _directory.GetFullPath(fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Normalize(content));
        return path;
    }

    private static string Normalize(string content) => content.ReplaceLineEndings("\n");

    private static int Run(params string[] arguments) => (int)typeof(Program).Assembly.EntryPoint!.Invoke(null, [arguments])!;
}
