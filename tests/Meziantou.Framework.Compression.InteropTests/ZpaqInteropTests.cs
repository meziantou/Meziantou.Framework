using System.Globalization;


namespace Meziantou.Framework.Compression.InteropTests;

/// <summary>The ZPAQ archives of the library are extracted by zpaq, the archives of zpaq are read by the library, and each one updates the archives of the other.</summary>
public sealed class ZpaqInteropTests
{
    public static TheoryData<int, string?> WriterCases()
    {
        var data = new TheoryData<int, string?>();
        for (var level = 0; level <= 5; level++)
        {
            data.Add(level, null);
            data.Add(level, "secret");
        }

        return data;
    }

    // The levels of zpaq a, then methods with explicit parameters: transforms, models, and the streaming format
    public static TheoryData<string, string?> ReaderCases() => new()
    {
        { "-m0", null },
        { "-m1", null },
        { "-m2", null },
        { "-m3", null },
        { "-m4", null },
        { "-m5", null },
        { "-m1", "secret" },
        { "-m3", "secret" },
        { "-mx4,1,4,0,3,20", null },
        { "-mx4,2,12,0,7,24c0,0,511", null },
        { "-mx4,3ci1", null },
        { "-mx4,7ci1", null },
        { "-mx4,0ci1,1,1,1,2awm", null },
        { "-ms4,1,4,0,3,20", null },
        { "-ms4,0ci1,1,1,1,2am", null },
    };

    [Theory]
    [MemberData(nameof(WriterCases))]
    public async Task Writer_ArchiveIsExtractedByZpaq(int level, string? password)
    {
        using var folder = TestFiles.CreateTemporaryFolder();
        var source = CreateSourceTree(folder, small: level is 5);
        var archive = folder.GetPath("library.zpaq");
        ZpaqFile.CreateFromDirectory(source, archive, new ZpaqCompressionOptions { Level = level, Password = password }, includeBaseDirectory: true);

        await AssertExtractedByZpaqAsync(folder, archive, version: 1, password, TestFiles.GetTree(source));
    }

    [Theory]
    [MemberData(nameof(ReaderCases))]
    public async Task Reader_ExtractsArchivesOfZpaq(string method, string? password)
    {
        using var folder = TestFiles.CreateTemporaryFolder();
        var source = CreateSourceTree(folder, small: method is "-m5");
        var archive = folder.GetPath("zpaq.zpaq");
        await AddWithZpaqAsync(archive, source, method, password);

        var destination = folder.GetPath("extracted");
        ZpaqFile.ExtractToDirectory(archive, destination, options: new ArchiveReaderOptions { Password = password });

        var expected = TestFiles.GetTree(source);
        var actual = TestFiles.GetTree(Path.Combine(destination, "source"));
        if (method.StartsWith("-ms", StringComparison.Ordinal))
        {
            // The streaming format has no entry for the directories
            expected.Remove("empty-directory");
        }

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "secret")]
    [InlineData(false, null)]
    [InlineData(false, "secret")]
    public async Task Update_EveryVersionIsExtractedByBoth(bool startWithLibrary, string? password)
    {
        using var folder = TestFiles.CreateTemporaryFolder();
        var source = TestFiles.CreateSourceTree(folder.FullPath);
        var archive = folder.GetPath("update.zpaq");
        var versions = new List<SortedDictionary<string, string>>();
        for (var version = 1; version <= 4; version++)
        {
            ChangeSourceTree(source, version);
            versions.Add(TestFiles.GetTree(source));
            if (version % 2 is 1 == startWithLibrary)
            {
                ZpaqFile.UpdateFromDirectory(source, archive, new ZpaqCompressionOptions { Level = version, Password = password }, includeBaseDirectory: true);
            }
            else
            {
                await AddWithZpaqAsync(archive, source, $"-m{version}", password);
            }
        }

        using (var reader = ZpaqFile.OpenRead(archive, new ArchiveReaderOptions { Password = password }))
        {
            Assert.Equal(versions.Count, reader.Versions.Count);
        }

        for (var version = 1; version <= versions.Count; version++)
        {
            await AssertExtractedByZpaqAsync(folder, archive, version, password, versions[version - 1]);

            var destination = folder.GetPath($"library-{version}");
            ZpaqFile.ExtractToDirectory(archive, destination, options: new ArchiveReaderOptions { Password = password }, zpaqOptions: new ZpaqReaderOptions { Version = version });
            Assert.Equal(versions[version - 1], TestFiles.GetTree(Path.Combine(destination, "source")));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_ContentOfTheOtherToolIsDeduplicated(bool startWithLibrary)
    {
        using var folder = TestFiles.CreateTemporaryFolder();
        var source = Directory.CreateDirectory(folder.GetPath("source")).FullName;
        var content = TestFiles.CreatePseudoRandom(2_000_000, seed: 3);
        File.WriteAllBytes(Path.Combine(source, "a.bin"), content);
        var archive = folder.GetPath("deduplication.zpaq");
        await AddAsync(useLibrary: startWithLibrary);
        var length = new FileInfo(archive).Length;
        Assert.True(length > content.Length);

        // The content moves in the file, so only its first fragment is new
        File.WriteAllBytes(Path.Combine(source, "b.bin"), [1, 2, 3, .. content]);
        await AddAsync(useLibrary: !startWithLibrary);
        Assert.True(new FileInfo(archive).Length - length < 600_000);

        await AssertExtractedByZpaqAsync(folder, archive, version: 2, password: null, TestFiles.GetTree(source));

        async Task AddAsync(bool useLibrary)
        {
            if (useLibrary)
            {
                ZpaqFile.UpdateFromDirectory(source, archive, includeBaseDirectory: true);
            }
            else
            {
                await AddWithZpaqAsync(archive, source, "-m1", password: null);
            }
        }
    }

    /// <param name="folder">The folder that contains the source tree.</param>
    /// <param name="small">Truncates the files: the level 5 takes about 0.1 ms per byte in a Debug build.</param>
    private static string CreateSourceTree(TemporaryFolder folder, bool small)
    {
        var source = TestFiles.CreateSourceTree(folder.FullPath);
        if (small)
        {
            foreach (var name in new[] { "readme.txt", "random.bin", "app.exe" })
            {
                using var file = File.OpenWrite(Path.Combine(source, name));
                file.SetLength(10_000);
            }
        }

        return source;
    }

    private static void ChangeSourceTree(string source, int version)
    {
        if (version is 1)
            return;

        File.WriteAllText(Path.Combine(source, "docs", $"added-{version}.txt"), $"Added by the version {version}\n");
        File.Delete(Path.Combine(source, "docs", $"added-{version - 1}.txt"));
        File.AppendAllText(Path.Combine(source, "readme.txt"), $"Changed by the version {version}\n");
        if (version is 3)
        {
            File.Delete(Path.Combine(source, "random.bin"));
        }
    }

    /// <summary>Adds a version with the directory, whose entries are named <c>source/...</c>.</summary>
    private static async Task AddWithZpaqAsync(string archive, string source, string method, string? password)
    {
        var tools = await CompressionTools.GetAsync();
        await tools.RunZpaqAsync(["a", archive, source, "-to", "source", method, .. GetKey(password)]);
    }

    private static async Task AssertExtractedByZpaqAsync(TemporaryFolder folder, string archive, int version, string? password, SortedDictionary<string, string> expected)
    {
        var tools = await CompressionTools.GetAsync();
        var destination = folder.GetPath($"zpaq-{version}");
        await tools.RunZpaqAsync(["x", archive, "-to", destination, "-until", version.ToString(CultureInfo.InvariantCulture), .. GetKey(password)]);
        Assert.Equal(expected, TestFiles.GetTree(Path.Combine(destination, "source")));
    }

    private static string[] GetKey(string? password) => password is null ? [] : ["-key", password];
}
