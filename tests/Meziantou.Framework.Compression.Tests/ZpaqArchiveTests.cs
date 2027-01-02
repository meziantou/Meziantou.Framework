using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression.Tests;

public sealed class ZpaqArchiveTests
{
    private const string Password = "password";

    private static readonly string[] FileNames = ["code.bin", "empty.bin", "random.bin", "table.bin", "text.txt"];

    public static TheoryData<string> Archives =>
    [
        "level0", "level1", "level2", "level3", "level4", "level5", "encrypted", "streaming",
        "method00", "method01", "method02", "method03", "method04", "method05", "method06", "method07", "method08", "method09", "method10", "method11",
    ];

    private static CancellationToken XunitCancellationToken => TestContext.Current.CancellationToken;

    private static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Zpaq", name);

    private static byte[] ReadArchive(string name) => File.ReadAllBytes(GetPath(name + ".zpaq"));

    private static ArchiveReaderOptions? GetOptions(string name) => name.StartsWith("enc", StringComparison.Ordinal) ? new ArchiveReaderOptions { Password = Password } : null;

    private static byte[] ReadContent(ArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static string ReadText(ZpaqArchive archive, string name) => Encoding.UTF8.GetString(ReadContent(archive.GetEntry(name)!));

    private static string CreateTemporaryDirectory() => Directory.CreateTempSubdirectory("mfc-zpaq-").FullName;

    /// <summary>Creates a block that is not compressed, with a segment of a journaling archive.</summary>
    private static byte[] CreateJournalBlock(char type, long number, byte[] content, string date = "20240102030405")
    {
        return CreateBlock($"jDC{date}{type}{number:D10}", $"{content.Length} jDC\u0001", content);
    }

    private static byte[] CreateBlock(string name, string comment, byte[] content)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, content.Length + 1);
        return
        [
            .. ZpaqBlockReader.LocatorTag, .. "zPQ"u8, 2, 1, 7, 0, 0, 0, 0, 0, 0, 0, 0,
            1, .. Encoding.UTF8.GetBytes(name), 0, .. Encoding.UTF8.GetBytes(comment), 0, 0,
            .. length, 0, .. content, 0, 0, 0, 0, 254, 255,
        ];
    }

    private static byte[] ToBytes(long value)
    {
        var result = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(result, value);
        return result;
    }

    private static byte[] ToBytes(uint value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(result, value);
        return result;
    }

    private static byte[] CreateFileItem(string name, params uint[] fragments)
    {
        return [.. ToBytes(20240102030405), .. Encoding.UTF8.GetBytes(name), 0, .. ToBytes(0u), .. ToBytes((uint)fragments.Length), .. fragments.SelectMany(ToBytes)];
    }

    /// <summary>Creates an archive with a version that has one data block.</summary>
    private static byte[] CreateArchive(byte[] content, byte[]? files = null, uint? fragmentLength = null, byte[]? hash = null)
    {
        fragmentLength ??= (uint)content.Length;
        hash ??= Convert.FromHexString("AAF4C61DDCC5E8A2DABEDE0F3B482CD9AEA9434D"); // hello
        var data = CreateJournalBlock('d', 1, [.. content, .. ToBytes((uint)content.Length), .. ToBytes(1u), .. ToBytes(1u)]);
        return
        [
            .. CreateJournalBlock('c', 1, ToBytes((long)data.Length)),
            .. data,
            .. CreateJournalBlock('h', 1, [.. ToBytes((uint)data.Length), .. hash, .. ToBytes(fragmentLength.Value)]),
            .. CreateJournalBlock('i', 1, files ?? CreateFileItem("a.txt", 1)),
        ];
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Read_AllEntries(string name)
    {
        var bytes = ReadArchive(name);
        using (var archive = new ZpaqArchive(new MemoryStream(bytes), GetOptions(name)))
        {
            Assert.Equal(ArchiveFormat.Zpaq, archive.Format);
            Assert.Equal(name is "encrypted", archive.IsEncrypted);
            Assert.False(archive.IsIndex);
            Assert.Equal(FileNames, archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
            foreach (var entry in archive.Entries)
            {
                var expected = File.ReadAllBytes(GetPath("Files/" + entry.FullName));
                Assert.Equal(expected, ReadContent(entry));
                Assert.Equal(expected.Length, entry.Length);
                Assert.Equal(-1, entry.CompressedLength);
                Assert.False(entry.IsDirectory);
                if (name is not "streaming")
                {
                    Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), entry.LastWriteTime);
                }
            }
        }

        // The archive is read asynchronously only, and in another order
        await using (var archive = await ZpaqArchive.CreateAsync(new ScriptedReadStream(bytes) { AsyncOnly = true, Seekable = true, ChunkSize = 1000 }, GetOptions(name), cancellationToken: XunitCancellationToken))
        {
            foreach (var entry in archive.Entries.Reverse())
            {
                await using var stream = await entry.OpenAsync(XunitCancellationToken);
                using var content = new MemoryStream();
                await stream.CopyToAsync(content, XunitCancellationToken);
                Assert.Equal(await File.ReadAllBytesAsync(GetPath("Files/" + entry.FullName), XunitCancellationToken), content.ToArray());
            }
        }
    }

    [Theory]
    [InlineData("level5")]
    [InlineData("streaming")]
    public void Read_SeveralEntriesAtTheSameTime(string name)
    {
        using var archive = new ZpaqArchive(new MemoryStream(ReadArchive(name)));
        var streams = archive.Entries.Select(entry => (Stream: entry.Open(), Content: new MemoryStream(), entry.FullName)).ToList();
        var buffer = new byte[5000];
        var isCompleted = false;
        while (!isCompleted)
        {
            isCompleted = true;
            foreach (var (stream, content, _) in streams)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                content.Write(buffer, 0, read);
                isCompleted &= read is 0;
            }
        }

        foreach (var (stream, content, fullName) in streams)
        {
            Assert.Equal(File.ReadAllBytes(GetPath("Files/" + fullName)), content.ToArray());
            stream.Dispose();
            Assert.Throws<ObjectDisposedException>(() => stream.Read(buffer, 0, 1));
        }
    }

    [Fact]
    public void Versions()
    {
        var archivePath = GetPath("versions.zpaq");

        #region ZpaqArchive_Versions
        // The entries are the ones of the latest version
        using (var archive = ZpaqFile.OpenRead(archivePath))
        {
            Assert.HasCount(3, archive.Versions);
            Assert.Null(archive.GetEntry("b.txt"));
        }

        // Read the archive as it was at its first version
        using (var archive = ZpaqFile.OpenRead(archivePath, zpaqOptions: new ZpaqReaderOptions { Version = 1 }))
        {
            using var reader = new StreamReader(archive.GetEntry("b.txt")!.Open());
            Assert.Equal("deleted later", reader.ReadToEnd());
        }
        #endregion
    }

    [Theory]
    [InlineData("versions.zpaq")]
    [InlineData("part???.zpaq")]
    [InlineData("encpart???.zpaq")]
    public void Versions_Entries(string name)
    {
        string[] files1 = ["a.txt", "b.txt", "dir/", "dir/empty/", "dir/text.txt"];
        string[] files2 = ["a.txt", "c.txt", "dir/", "dir/empty/", "dir/text.txt"];
        string[] files3 = ["a.txt", "dir/", "dir/empty/", "dir/text.txt"];
        string[][] expected = [files1, files2, files3];
        for (var version = 1; version <= 3; version++)
        {
            using var archive = ZpaqFile.OpenRead(GetPath(name), GetOptions(name), new ZpaqReaderOptions { Version = version });
            Assert.Equal(expected[version - 1], archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
            Assert.Equal(version, archive.Version!.Number);
            Assert.Equal([1, 2, 3], archive.Versions.Select(item => item.Number));
            Assert.Equal(version is 1 ? "first version" : "second version", ReadText(archive, "a.txt"));
            var text = File.ReadAllText(GetPath("Files/text.txt"));
            Assert.Equal(version is 1 ? text : text + "appended\n", ReadText(archive, "dir/text.txt"));
            Assert.Equal(version is 3 ? UnixFileMode.UserRead | UnixFileMode.UserWrite : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, archive.GetEntry("a.txt")!.UnixFileMode);
            Assert.Null(archive.GetEntry("a.txt")!.Attributes);
            Assert.True(archive.GetEntry("dir/empty/")!.IsDirectory);
            Assert.Equal(0, archive.GetEntry("dir/")!.Length);

            // The versions fill the archive
            Assert.Equal(15520, archive.Versions.Sum(item => item.CompressedSize));

            using var sameArchive = ZpaqFile.OpenRead(GetPath(name), GetOptions(name), new ZpaqReaderOptions { UntilDate = archive.Version.Date });
            Assert.Equal(version, sameArchive.Version!.Number);
        }

        using var empty = ZpaqFile.OpenRead(GetPath(name), GetOptions(name), new ZpaqReaderOptions { UntilDate = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero) });
        Assert.Empty(empty.Entries);
        Assert.Null(empty.Version);
        Assert.HasCount(3, empty.Versions);
    }

    [Fact]
    public void Versions_Invalid()
    {
        Assert.Throws<ArgumentException>(() => ZpaqFile.OpenRead(GetPath("versions.zpaq"), zpaqOptions: new ZpaqReaderOptions { Version = 4 }));
        Assert.Throws<ArgumentException>(() => ZpaqFile.OpenRead(GetPath("versions.zpaq"), zpaqOptions: new ZpaqReaderOptions { Version = 0 }));
    }

    [Fact]
    public void Versions_OlderVersionOfATruncatedArchive()
    {
        var bytes = ReadArchive("versions")[..^300];
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream(bytes)));
        using var archive = new ZpaqArchive(new MemoryStream(bytes), zpaqOptions: new ZpaqReaderOptions { Version = 2 });
        Assert.Equal("second version", ReadText(archive, "a.txt"));
    }

    [Fact]
    public void Index_HasNoContent()
    {
        using var archive = ZpaqFile.OpenRead(GetPath("index.zpaq"));
        Assert.True(archive.IsIndex);
        Assert.Equal(13, archive.GetEntry("a.txt")!.Length);
        Assert.Throws<InvalidDataException>(() => archive.GetEntry("a.txt")!.Open());
        Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(Path.Combine(Path.GetTempPath(), "mfc-zpaq-not-created")));
    }

    [Fact]
    public void Volumes_Resolver()
    {
        var options = new ArchiveReaderOptions { VolumeResolver = index => index < 3 ? new MemoryStream(ReadArchive("part00" + (index + 1))) : null };
        using var archive = new ZpaqArchive(new MemoryStream(ReadArchive("part001")), options);
        Assert.HasCount(3, archive.Versions);
        Assert.Equal("second version", ReadText(archive, "a.txt"));
    }

    [Fact]
    public void Password_MissingOrWrong()
    {
        var bytes = ReadArchive("encrypted");
        Assert.Throws<ArchivePasswordException>(() => new ZpaqArchive(new MemoryStream(bytes)));
        Assert.Throws<ArchivePasswordException>(() => new ZpaqArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = "wrong" }));

        // The password is not used when the archive is not encrypted
        using var archive = new ZpaqArchive(new MemoryStream(ReadArchive("level1")), new ArchiveReaderOptions { Password = Password });
        Assert.False(archive.IsEncrypted);
    }

    [Theory]
    [InlineData("", "", 16, 1, "77D6576238657B203B19CA42C18A0497F16B4844E3074AE8DFDFFA3FEDE21442FCD0069DED0948F8326A753A0FC81F17E8D3E0FB2E0D3628CF35E20C38D18906")]
    [InlineData("pleaseletmein", "SodiumChloride", 16384, 8, "7023BDCB3AFD7348461C06CD81FD38EBFDA8FBBA904F8E3EA9B543F6545DA1F2D5432955613F0FCF62D49705242A9AF9E61E85DC0D651E40DFCF017B45575887")]
    public void Scrypt_Rfc7914(string password, string salt, int cost, int blockSize, string expected)
    {
        Assert.Equal(expected, Convert.ToHexString(ZpaqCipher.DeriveKey(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), cost, blockSize, 64)));
    }

    [Fact]
    public void Detection()
    {
        var bytes = ReadArchive("level1");
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Zpaq, CompressionFormat.None), ArchiveFile.DetectFormat(new MemoryStream(bytes)));
        Assert.Equal(ArchiveFormat.Zpaq, ArchiveFile.DetectFormat(new MemoryStream(bytes[ZpaqBlockReader.LocatorTag.Length..])).Format);
        Assert.Equal(ArchiveFormat.Unknown, ArchiveFile.DetectFormat(new MemoryStream(ReadArchive("encrypted"))).Format);
        Assert.False(ArchiveFile.DetectFormat(new MemoryStream(bytes)).SupportsForwardOnlyReading);
        Assert.Throws<NotSupportedException>(() => ArchiveReader.Create(new MemoryStream(bytes)));
        using (var archive = ArchiveFile.Open(new MemoryStream(bytes)))
        {
            Assert.IsType<ZpaqArchive>(archive);
        }

        using (var archive = ArchiveFile.Open(GetPath("versions.zpaq")))
        {
            Assert.HasCount(4, archive.Entries);
        }
    }

    [Fact]
    public void Open_NotAnArchive()
    {
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream()));
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream("PK\u0003\u0004 is the signature of another format"u8.ToArray())));
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream("short"u8.ToArray())));
        Assert.Throws<ArgumentException>(() => new ZpaqArchive(new ScriptedReadStream([])));
    }

    [Fact]
    public void Open_DataBeforeTheArchive()
    {
        byte[] bytes = [.. "A program that extracts the archive"u8, .. ReadArchive("level1")];
        using var archive = new ZpaqArchive(new MemoryStream(bytes));
        Assert.Equal(File.ReadAllBytes(GetPath("Files/text.txt")), ReadContent(archive.GetEntry("text.txt")!));

        // The archive can start at the position of the stream
        using var stream = new MemoryStream([0, .. ReadArchive("encrypted")]) { Position = 1 };
        using var encrypted = new ZpaqArchive(stream, new ArchiveReaderOptions { Password = Password }, leaveOpen: true);
        Assert.Equal(File.ReadAllBytes(GetPath("Files/text.txt")), ReadContent(encrypted.GetEntry("text.txt")!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractToDirectory(bool async)
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            if (async)
            {
                await ZpaqFile.ExtractToDirectoryAsync(GetPath("versions.zpaq"), directory, cancellationToken: XunitCancellationToken);
            }
            else
            {
                ZpaqFile.ExtractToDirectory(GetPath("versions.zpaq"), directory);
            }

            Assert.Equal("second version", await File.ReadAllTextAsync(Path.Combine(directory, "a.txt"), XunitCancellationToken));
            Assert.True(Directory.Exists(Path.Combine(directory, "dir", "empty")));
            Assert.False(File.Exists(Path.Combine(directory, "c.txt")));
            Assert.Equal(new DateTime(2024, 2, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(directory, "a.txt")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("versions", 2, 20_000_000)]
    [InlineData("versions", 4, 50_000_000)]
    [InlineData("versions", 2, null)]
    [InlineData("versions", 8, null)]
    [InlineData("encpart", 4, null)]
    public void ExtractInParallel(string name, int maxDegreeOfParallelism, int? maxMemoryUsage)
    {
        var options = GetOptions(name) ?? new ArchiveReaderOptions();
        options.MaxMemoryUsage = maxMemoryUsage ?? options.MaxMemoryUsage;
        var directory = CreateTemporaryDirectory();
        try
        {
            byte[] bytes = name is "encpart" ? [.. ReadArchive("encpart001"), .. ReadArchive("encpart002"), .. ReadArchive("encpart003")] : ReadArchive(name);
            using var archive = new ZpaqArchive(new MemoryStream(bytes), options);
            Assert.True(archive.TryExtractInParallel(new ArchiveExtractor(directory, new ArchiveExtractionOptions(), archive.Format), maxDegreeOfParallelism, XunitCancellationToken));
            foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
            {
                Assert.Equal(ReadContent(entry), File.ReadAllBytes(Path.Combine(directory, entry.FullName)));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExtractInParallel_ReportsTheErrorsInOrder()
    {
        // The content of the last data block of the first version changes
        var bytes = ReadArchive("versions");
        using (var archive = new ZpaqArchive(new MemoryStream(bytes)))
        {
            bytes[(int)archive.Versions[0].CompressedSize / 2] ^= 0xFF;
        }

        var results = new List<string>();
        foreach (var maxDegreeOfParallelism in new[] { 1, 4 })
        {
            var directory = CreateTemporaryDirectory();
            try
            {
                using var archive = new ZpaqArchive(new MemoryStream(bytes));
                var exception = Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(directory, new ArchiveExtractionOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism }));
                results.Add(exception.Message + string.Join(',', Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(directory, path)).Order(StringComparer.Ordinal)));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        Assert.Equal(results[0], results[1]);
    }

    [Fact]
    public void ExtractToDirectory_AbsolutePaths()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using var archive = new ZpaqArchive(new MemoryStream(CreateArchive("hello"u8.ToArray(), CreateFileItem("/home/user/a.txt", 1))));
            Assert.Throws<IOException>(() => archive.ExtractToDirectory(directory));

            #region ZpaqArchive_AbsolutePaths
            // The zpaq tool stores the paths as they are on its command line
            archive.ExtractToDirectory(directory, new ArchiveExtractionOptions
            {
                EntryPathSelector = entry => entry.FullName.TrimStart('/'),
            });
            #endregion

            Assert.Equal("hello", File.ReadAllText(Path.Combine(directory, "home", "user", "a.txt")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Read_CraftedArchive()
    {
        using var archive = new ZpaqArchive(new MemoryStream(CreateArchive("hello"u8.ToArray(), [.. CreateFileItem("a.txt", 1), .. CreateFileItem("b.txt", 1, 1), .. CreateFileItem("missing.txt", 1, 2), .. CreateFileItem("zero.txt", 0)])));
        Assert.Equal("hello", ReadText(archive, "a.txt"));
        Assert.Equal("hellohello", ReadText(archive, "b.txt"));
        foreach (var name in new[] { "missing.txt", "zero.txt" })
        {
            Assert.Equal(-1, archive.GetEntry(name)!.Length);
            Assert.Throws<InvalidDataException>(() => ReadText(archive, name));
        }
    }

    [Fact]
    public void Read_InvalidHash()
    {
        using var archive = new ZpaqArchive(new MemoryStream(CreateArchive("hello"u8.ToArray(), hash: new byte[20])));
        Assert.Throws<InvalidDataException>(() => ReadText(archive, "a.txt"));
    }

    [Fact]
    public void Read_FragmentLongerThanItsBlock()
    {
        // The length is not allocated before the data are read
        using var archive = new ZpaqArchive(new MemoryStream(CreateArchive("hello"u8.ToArray(), fragmentLength: 1_000_000_000)));
        Assert.Throws<InvalidDataException>(() => ReadText(archive, "a.txt"));
    }

    [Fact]
    public void Read_IncompleteVersionIsIgnored()
    {
        byte[] bytes = [.. CreateArchive("hello"u8.ToArray()), .. CreateJournalBlock('c', 2, ToBytes(-1L)), .. "data of the new version"u8];
        using var archive = new ZpaqArchive(new MemoryStream(bytes));
        Assert.Single(archive.Versions);
        Assert.Equal("hello", ReadText(archive, "a.txt"));
    }

    [Fact]
    public void Read_TruncatedVersion()
    {
        byte[] bytes = [.. CreateJournalBlock('c', 1, ToBytes(1000L)), .. "the data are missing"u8];
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream(bytes)));
    }

    [Fact]
    public void Read_DamagedFragmentTableIsRebuilt()
    {
        // The name of the first block h of the archive has the date and the number of the fragment: the block is stored
        foreach (var name in new[] { "level1", "level5" })
        {
            var bytes = ReadArchive(name);
            var index = bytes.AsSpan().LastIndexOf("h0000000001"u8);
            bytes[index + 30] ^= 1;
            using var archive = new ZpaqArchive(new MemoryStream(bytes));
            foreach (var entry in archive.Entries)
            {
                Assert.Equal(File.ReadAllBytes(GetPath("Files/" + entry.FullName)), ReadContent(entry));
            }
        }
    }

    [Theory]
    [InlineData("jDC20241302030405i0000000001", "0 jDC\u0001", true)] // the date of a block i is not used
    [InlineData("jDC20240102030405x0000000001", "0 jDC\u0001", false)]
    [InlineData("jDC2024010203040i0000000001", "0 jDC\u0001", false)]
    [InlineData("jDC20240102030405i0000000001", "jDC\u0001", false)]
    [InlineData("jDC20240102030405i0000000001", "1 jDC\u0001", false)]
    [InlineData("jDC20240102030405h0000000001", "0 jDC\u0001", false)]
    [InlineData("jDC20241302030405c0000000001", "0 jDC\u0001", false)]
    public void Read_JournalHeader(string name, string comment, bool isValid)
    {
        byte[] bytes = [.. CreateJournalBlock('c', 1, ToBytes(0L)), .. CreateBlock(name, comment, [])];
        if (isValid)
        {
            using var archive = new ZpaqArchive(new MemoryStream(bytes));
            Assert.Empty(archive.Entries);
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream(bytes)));
        }
    }

    [Fact]
    public void Read_StreamingNamesAndLengths()
    {
        byte[] bytes =
        [
            .. CreateBlock("", "5", "first"u8.ToArray()),
            .. CreateBlock("dir\\b.txt", "", "sec"u8.ToArray()),
            .. CreateBlock("", "3 comment", "ond"u8.ToArray()),
        ];
        using var archive = new ZpaqArchive(new MemoryStream(bytes));
        Assert.Equal(["data", "dir/b.txt"], archive.Entries.Select(entry => entry.FullName));
        Assert.Equal([5, -1], archive.Entries.Select(entry => entry.Length));
        Assert.Equal("first", ReadText(archive, "data"));
        Assert.Equal("second", ReadText(archive, "dir/b.txt"));
        Assert.Empty(archive.Versions);
        Assert.Null(archive.Version);
        Assert.Null(archive.Entries[0].LastWriteTime);
    }

    [Fact]
    public void Limits()
    {
        var bytes = ReadArchive("level5");
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream(bytes), new ArchiveReaderOptions { MaxEntryCount = 4 }));
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(new MemoryStream(bytes), new ArchiveReaderOptions { MaxMemoryUsage = 100 }));

        using var archive = new ZpaqArchive(new MemoryStream(bytes), new ArchiveReaderOptions { MaxMemoryUsage = 64 * 1024 * 1024 });
        Assert.HasCount(5, archive.Entries);
        Assert.Throws<InvalidDataException>(() => ReadText(archive, "text.txt"));
    }

    [Fact]
    public void Open_FailureDisposesTheStream()
    {
        var stream = new MemoryStream(ReadArchive("versions")[..^300]);
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(stream));
        Assert.False(stream.CanRead);
        stream = new MemoryStream(ReadArchive("versions")[..^300]);
        Assert.Throws<InvalidDataException>(() => new ZpaqArchive(stream, leaveOpen: true));
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData(20240229235960, true)]
    [InlineData(20230229000000, false)]
    [InlineData(20240101240000, false)]
    [InlineData(20240100000000, false)]
    [InlineData(-1, false)]
    [InlineData(long.MaxValue, false)]
    public void TryGetDate(long value, bool expected)
    {
        Assert.Equal(expected, ZpaqIndexReader.TryGetDate(value, out _));
    }
}
