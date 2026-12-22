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

    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("a.txt", "./a.txt")]
    [InlineData("a.txt", "same.txt")]
    public async Task SameTargetWithTheSameContent_IsUpdated(string reference, string otherReference)
    {
        CreateFile("a.txt", "a");
        CreateFile("same.txt", "a");
        CreateFile("FileReferences.json", $$"""{ "references": { "copy.txt": { "ref": "{{reference}}" }, "./copy.txt": { "ref": "{{otherReference}}" } } }""");
        CreateFile("sub/FileReferences.json", """{ "references": { "../copy.txt": { "ref": "../a.txt" } } }""");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("a", await ReadFileAsync("copy.txt"));
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task DuplicateCopies_AreUpdatedAfterAllTheirSources()
    {
        CreateFile("z.txt", "NEW");
        CreateFile("a.yml", "# ref:z.txt\nNEW\n# endref\n");
        CreateFile("b.yml", "# ref:z.txt\nOLD\n# endref\n");
        CreateFile("FileReferences.json", """{ "references": { "copy.yml": { "ref": "a.yml" }, "./copy.yml": { "ref": "b.yml" } } }""");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.Equal("# ref:z.txt\nNEW\n# endref\n", await ReadFileAsync("copy.yml"));
    }

    [Fact]
    public async Task FilesThatReferenceEachOther_LongChain()
    {
        const int Count = 20;
        for (var i = 0; i < Count; i++)
        {
            CreateFile($"a{i}.yml", $"# ref:a{i + 1}.yml;lines=2\nOLD\n# endref\nfixed\n");
        }

        CreateFile($"a{Count}.yml", "first\nNEW\n# ref:a0.yml;lines=4\n# endref\n");

        Assert.Equal(0, Run(_directory.FullPath));
        for (var i = 0; i < Count; i++)
        {
            Assert.Equal($"# ref:a{i + 1}.yml;lines=2\nNEW\n# endref\nfixed\n", await ReadFileAsync($"a{i}.yml"));
        }

        Assert.Equal("first\nNEW\n# ref:a0.yml;lines=4\nfixed\n# endref\n", await ReadFileAsync($"a{Count}.yml"));
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task TwoFilesThatReferenceEachOther_LongChain()
    {
        // The chain goes from one file to the other: the line 2 of a.yml, the line 2 of b.yml, the line 5 of a.yml...
        const int Count = 10;
        string Create(string otherFile, int offset) => string.Concat(Enumerable.Range(0, Count).Select(i => $"# ref:{otherFile};lines={(i * 3) + 2 + offset}\nOLD\n# endref\n"));
        CreateFile("b.yml", Create("a.yml", offset: 3));
        CreateFile("a.yml", Create("b.yml", offset: 0) + "# end\nNEW\n");

        Assert.Equal(0, Run(_directory.FullPath));
        Assert.DoesNotContain("OLD", await ReadFileAsync("a.yml"), StringComparison.Ordinal);
        Assert.DoesNotContain("OLD", await ReadFileAsync("b.yml"), StringComparison.Ordinal);
        Assert.Equal(0, Run(_directory.FullPath, "--check"));
    }

    [Fact]
    public async Task CircularReferencesThatDoubleTheContent_ReportsError()
    {
        const string Reference = "/// <code xmlns:ref=\"urn:meziantou:file-referencer\" ref:source=\"a.cs\" ref:region=\"A\"></code>\n";
        var content = "#region A\n" + string.Concat(Enumerable.Repeat(Reference + "class A;\n", 40)) + "#endregion\n";
        CreateFile("a.cs", content);

        Assert.Equal(1, Run(_directory.FullPath));
        Assert.Equal(content, await ReadFileAsync("a.cs"));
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
