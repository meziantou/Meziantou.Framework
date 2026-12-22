using Meziantou.Framework;

namespace Meziantou.FileReferencer.Tests;

public sealed class RootFolderTests : IAsyncLifetime
{
    private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _directory.DisposeAsync();

    [Theory]
    [InlineData("../victim.txt")]
    [InlineData("sub/../../victim.txt")]
    [InlineData("../repo2/victim.txt")]
    [InlineData("<absolute>")]
    public async Task FileReferences_TargetOutsideTheFolder_ReportsError(string target)
    {
        CreateFile("repo/s.txt", "new");
        CreateFile("victim.txt", "old");
        CreateFile("repo2/victim.txt", "old");
        target = target.Replace("<absolute>", _directory.GetFullPath("victim.txt").Value.Replace('\\', '/'), StringComparison.Ordinal);
        CreateFile("repo/FileReferences.json", $$"""{ "references": { "{{target}}": { "ref": "s.txt" }, "copy.txt": { "ref": "s.txt" } } }""");

        Assert.Equal(1, Run(_directory.GetFullPath("repo")));
        Assert.Equal(1, Run(_directory.GetFullPath("repo"), "--check"));
        Assert.Equal("old", await ReadFileAsync("victim.txt"));
        Assert.Equal("old", await ReadFileAsync("repo2/victim.txt"));
        Assert.Equal("new", await ReadFileAsync("repo/copy.txt"));
    }

    [Fact]
    public async Task FileReferences_RootOption()
    {
        CreateFile("repo/s.txt", "new");
        CreateFile("victim.txt", "old");
        CreateFile("repo/FileReferences.json", """{ "references": { "../victim.txt": { "ref": "s.txt" } } }""");

        Assert.Equal(1, Run(_directory.GetFullPath("repo"), "--root", _directory.GetFullPath("missing")));
        Assert.Equal("old", await ReadFileAsync("victim.txt"));
        Assert.Equal(0, Run(_directory.GetFullPath("repo"), "--root", _directory.FullPath));
        Assert.Equal("new", await ReadFileAsync("victim.txt"));
    }

    [Fact]
    public async Task GitRepository_IsTheRoot()
    {
        Directory.CreateDirectory(_directory.GetFullPath("repo/.git"));
        CreateFile("secret.txt", "secret");
        CreateFile("repo/s.txt", "new");
        CreateFile("repo/a/FileReferences.json", """{ "references": { "../b.txt": { "ref": "../s.txt" }, "../../victim.txt": { "ref": "../s.txt" } } }""");
        CreateFile("repo/a/a.yml", "# ref:../s.txt\n# endref\n# ref:../../secret.txt\nold\n# endref\n");

        Assert.Equal(1, Run(_directory.GetFullPath("repo/a")));
        Assert.Equal("new", await ReadFileAsync("repo/b.txt"));
        Assert.False(File.Exists(_directory.GetFullPath("victim.txt")));
        Assert.Equal("# ref:../s.txt\nnew\n# endref\n# ref:../../secret.txt\nold\n# endref\n", await ReadFileAsync("repo/a/a.yml"));
    }

    [Fact]
    public async Task OutsideAGitRepository_ReadsAreNotLimited()
    {
        CreateFile("s.txt", "new");
        CreateFile("docs/a.yml", "# ref:../s.txt\n# endref\n");

        Assert.Equal(1, Run(_directory.GetFullPath("docs"), "--root", _directory.GetFullPath("docs")));
        Assert.Equal(0, Run(_directory.GetFullPath("docs")));
        Assert.Equal("# ref:../s.txt\nnew\n# endref\n", await ReadFileAsync("docs/a.yml"));
    }

    [Theory]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData(".GIT/hooks/pre-commit")]
    [InlineData("sub/.git/config")]
    public async Task GitFolder_IsNotReadOrWritten(string path)
    {
        CreateFile(".git/config", "secret");
        CreateFile(path, "old");
        CreateFile("s.txt", "new");
        CreateFile("FileReferences.json", $$"""{ "references": { "{{path}}": { "ref": "s.txt" }, "copy.txt": { "ref": "{{path}}" } } }""");
        CreateFile("a.yml", $"# ref:{path}\n# endref\n");

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal("old", await ReadFileAsync(path));
        Assert.Equal($"# ref:{path}\n# endref\n", await ReadFileAsync("a.yml"));
        Assert.False(File.Exists(_directory.GetFullPath("copy.txt")));
    }

    [Fact]
    public async Task GitFolder_IsNotEnumerated()
    {
        CreateFile("s.txt", "new");
        CreateFile(".git/a.yml", "# ref:../s.txt\n# endref\n");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:../s.txt\n# endref\n", await ReadFileAsync(".git/a.yml"));
    }

    [Theory]
    [InlineData(".git", true)]
    [InlineData(".GIT", true)]
    [InlineData(".git. .", true)]
    [InlineData(".github", false)]
    [InlineData(".gitignore", false)]
    [InlineData("git", false)]
    public void IsGitFolder(string name, bool expected)
    {
        Assert.Equal(expected, RootFolder.IsGitFolder(name));
        Assert.Equal(expected && OperatingSystem.IsWindows(), RootFolder.IsGitFolder(name + "::$INDEX_ALLOCATION"));
    }

    [Fact]
    public async Task LinksThatLeaveTheFolder_ReportError()
    {
        const string Outdated = "# ref:s.txt\n# endref\n";
        CreateFile("repo/s.txt", "new");
        CreateFile("outside/victim.txt", "old");
        CreateFile("outside/victim.yml", Outdated);
        CreateSymbolicLink(() => File.CreateSymbolicLink(_directory.GetFullPath("repo/file.txt"), "../outside/victim.txt"));
        CreateSymbolicLink(() => File.CreateSymbolicLink(_directory.GetFullPath("repo/missing.txt"), "../outside/missing.txt"));
        CreateSymbolicLink(() => Directory.CreateSymbolicLink(_directory.GetFullPath("repo/folder"), "../outside"));
        CreateSymbolicLink(() => File.CreateSymbolicLink(_directory.GetFullPath("repo/marker.yml"), "../outside/victim.yml"));
        CreateFile("repo/FileReferences.json", """
            {
              "references": {
                "file.txt": { "ref": "s.txt" },
                "missing.txt": { "ref": "s.txt" },
                "folder/victim.txt": { "ref": "s.txt" },
                "folder/new.txt": { "ref": "s.txt" },
                "copy.txt": { "ref": "s.txt" }
              }
            }
            """);

        Assert.Equal(1, Run(_directory.GetFullPath("repo")));
        Assert.Equal("old", await ReadFileAsync("outside/victim.txt"));
        Assert.Equal(Outdated, await ReadFileAsync("outside/victim.yml"));
        Assert.False(File.Exists(_directory.GetFullPath("outside/missing.txt")));
        Assert.False(File.Exists(_directory.GetFullPath("outside/new.txt")));
        Assert.Equal("new", await ReadFileAsync("repo/copy.txt"));
        Assert.Equal(1, Run(_directory.GetFullPath("repo/marker.yml")));
        Assert.Equal(1, Run(_directory.GetFullPath("repo/marker.yml"), "--check"));
    }

    [Fact]
    public async Task LinkThatStaysInTheFolder_IsUpdated()
    {
        CreateFile("s.txt", "new");
        CreateFile("target.txt", "old");
        CreateSymbolicLink(() => File.CreateSymbolicLink(_directory.GetFullPath("link.txt"), "target.txt"));
        CreateFile("FileReferences.json", """{ "references": { "link.txt": { "ref": "s.txt" } } }""");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("new", await ReadFileAsync("target.txt"));
        Assert.NotNull(new FileInfo(_directory.GetFullPath("link.txt")).LinkTarget);
    }

    [Fact]
    public void PathOnAnotherServer_IsRefusedWithoutAccessingIt()
    {
        global::Xunit.Assert.SkipUnless(OperatingSystem.IsWindows(), "Network paths only exist on Windows");
        CreateFile("a.txt", "");
        var root = RootFolder.Create(_directory.FullPath, _directory.FullPath, _directory.FullPath);

        var exception = Assert.Throws<ReferenceException>(() => root.GetReadablePath(@"\\server.invalid\share\a.txt"));
        Assert.Contains("--root", exception.Message, StringComparison.Ordinal);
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
        File.WriteAllText(path, content);
        return path;
    }

    private Task<string> ReadFileAsync(string fileName) => File.ReadAllTextAsync(_directory.GetFullPath(fileName), TestContext.Current.CancellationToken);

    private static int Run(params string[] arguments) => (int)typeof(Program).Assembly.EntryPoint!.Invoke(null, [arguments])!;
}
