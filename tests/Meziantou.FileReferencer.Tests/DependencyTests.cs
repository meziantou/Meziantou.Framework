using Meziantou.Framework;

namespace Meziantou.FileReferencer.Tests;

public sealed class DependencyTests : IAsyncLifetime
{
    private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _directory.DisposeAsync();

    [Fact]
    public async Task ReferencedFileIsUpdatedFirst()
    {
        CreateFile("z.txt", "NEW");
        CreateFile("b.yml", "# ref:z.txt\nOLD\n# endref\n");
        for (var i = 0; i < 100; i++)
        {
            CreateFile($"a{i}.yml", "# ref:b.yml;lines=2\nOLD\n# endref\n");
        }

        Assert.Equal(1, Run(_directory.FullPath, "--check"));
        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:z.txt\nNEW\n# endref\n", await ReadFileAsync("b.yml"));
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal("# ref:b.yml;lines=2\nNEW\n# endref\n", await ReadFileAsync($"a{i}.yml"));
        }

        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task SeveralLevels()
    {
        const int Count = 50;
        CreateFile($"f{Count}.txt", "a\nNEW\n");
        for (var i = 0; i < Count; i++)
        {
            CreateFile($"f{i}.txt", $"# ref:f{i + 1}.txt;lines=2\nOLD\n# endref\n");
        }

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:f1.txt;lines=2\nNEW\n# endref\n", await ReadFileAsync("f0.txt"));
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task XmlDocReferencesAndCopies()
    {
        CreateFile("z.txt", "NEW");
        CreateFile("b.yml", "# ref:z.txt\nOLD\n# endref\n");
        CreateFile("FileReferences.json", """{ "references": { "copy.yml": { "ref": "b.yml" } } }""");
        CreateFile("a.cs", "/// <code xmlns:ref=\"urn:meziantou:file-referencer\" ref:source=\"copy.yml\" ref:lines=\"2\"></code>\nclass A;\n");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:z.txt\nNEW\n# endref\n", await ReadFileAsync("copy.yml"));
        Assert.Contains("/// NEW\n", await ReadFileAsync("a.cs"), StringComparison.Ordinal);
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task CopiedFile_ItsReferencesAreNotUpdated()
    {
        CreateFile("sub/z.txt", "sub");
        CreateFile("sub/b.yml", "# ref:z.txt\n# endref\n");
        CreateFile("z.txt", "root");
        CreateFile("copy.yml", "# ref:z.txt\nold\n# endref\n");
        CreateFile("FileReferences.json", """{ "references": { "copy.yml": { "ref": "sub/b.yml" } } }""");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:z.txt\nsub\n# endref\n", await ReadFileAsync("copy.yml"));
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task SameTargetWithDifferentReferences_ReportsError()
    {
        CreateFile("a.txt", "a");
        CreateFile("b.txt", "b");
        CreateFile("FileReferences.json", """{ "references": { "copy.txt": { "ref": "a.txt" }, "./copy.txt": { "ref": "b.txt" } } }""");

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal("a", await ReadFileAsync("copy.txt"));
    }

    [Fact]
    public async Task CircularReference_ReportsErrorAndUpdatesOtherReferences()
    {
        CreateFile("x.txt", "x");
        CreateFile("a.md", "<!-- ref:b.yml -->\nold a\n<!-- endref -->\n<!-- ref:x.txt -->\n<!-- endref -->\n");
        CreateFile("b.yml", "# ref:a.md\nold b\n# endref\n# ref:x.txt\n# endref\n");
        CreateFile("c.yml", "# ref:x.txt\n# endref\n");

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(1, Run(_directory.FullPath));
            Assert.Equal("<!-- ref:b.yml -->\nold a\n<!-- endref -->\n<!-- ref:x.txt -->\nx\n<!-- endref -->\n", await ReadFileAsync("a.md"));
            Assert.Equal("# ref:a.md\nold b\n# endref\n# ref:x.txt\nx\n# endref\n", await ReadFileAsync("b.yml"));
            Assert.Equal("# ref:x.txt\nx\n# endref\n", await ReadFileAsync("c.yml"));
        }
    }

    [Fact]
    public async Task FilesThatReferenceLinesOutsideTheirReferences_AreNotCircular()
    {
        CreateFile("a.cs", """
            /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="a.cs" ref:region="A"></code>
            /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="b.cs" ref:region="B"></code>
            #region A
            class A;
            #endregion
            """.ReplaceLineEndings("\n"));
        CreateFile("b.cs", """
            /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="a.cs" ref:region="A"></code>
            #region B
            class B;
            #endregion
            """.ReplaceLineEndings("\n"));

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Contains("/// class A;\n", await ReadFileAsync("a.cs"), StringComparison.Ordinal);
        Assert.Contains("/// class B;\n", await ReadFileAsync("a.cs"), StringComparison.Ordinal);
        Assert.Contains("/// class A;\n", await ReadFileAsync("b.cs"), StringComparison.Ordinal);
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public void FileReferencesThatIsACopy_MustBeProcessedAgain()
    {
        CreateFile("a.txt", "a");
        CreateFile("source.json", """{ "references": { "copy.txt": { "ref": "../a.txt" } } }""");
        CreateFile("sub/FileReferences.json", "{}");
        CreateFile("FileReferences.json", """{ "references": { "sub/FileReferences.json": { "ref": "source.json" } } }""");

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
        Assert.True(File.Exists(_directory.GetFullPath("sub/copy.txt")));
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
