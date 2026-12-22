using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression.Tests;

public sealed class RarArchiveTests
{
    internal const string Password = "password";

    private static readonly Lazy<Dictionary<string, ExpectedArchive>> ExpectedArchives = new(LoadExpectations);

    public static TheoryData<string> Archives => [.. ExpectedArchives.Value.Keys.Order(StringComparer.Ordinal)];

    internal static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Rar", fileName);

    internal static ExpectedArchive GetExpected(string fileName) => ExpectedArchives.Value[fileName];

    /// <summary>Gets the password of an entry: the test files of libarchive encrypt some entries with another password.</summary>
    internal static string GetPassword(string fileName, string entryName)
    {
        return fileName is "libarchive-rar4-encrypted.rar" or "libarchive-rar5-encrypted.rar" && entryName is "d.txt" ? "password2" : Password;
    }

    /// <summary>Gets whether the content of an entry cannot be read: a compression that is not supported.</summary>
    internal static bool IsUnsupported(ExpectedEntry entry)
    {
        return entry.Compression?.Contains("(v15) -m", StringComparison.Ordinal) is true && !entry.Compression.Contains("-m0", StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public void Entries_MatchUnrar(string fileName)
    {
        var expected = GetExpected(fileName);
        using var archive = RarFile.OpenRead(GetPath(fileName), new ArchiveReaderOptions { Password = Password });
        Assert.Equal(expected.Entries.Select(entry => entry.Name), archive.Entries.Select(entry => entry.FullName));
        for (var i = 0; i < expected.Entries.Length; i++)
        {
            AssertEntry(archive.FormatVersion, expected.Entries[i], archive.Entries[i]);
        }

        if (expected.Comment is not null)
        {
            Assert.Equal(expected.Comment.TrimEnd(), archive.Comment?.TrimEnd());
        }
        else
        {
            Assert.Null(archive.Comment);
        }
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public void Content_MatchesUnrar(string fileName)
    {
        var expected = GetExpected(fileName);
        var archives = new Dictionary<string, RarArchive>(StringComparer.Ordinal);
        try
        {
            foreach (var expectedEntry in expected.Entries)
            {
                if (expectedEntry.Sha256 is null)
                    continue;

                var password = GetPassword(fileName, expectedEntry.Name);
                if (!archives.TryGetValue(password, out var archive))
                {
                    archive = RarFile.OpenRead(GetPath(fileName), new ArchiveReaderOptions { Password = password });
                    archives.Add(password, archive);
                }

                var entry = archive.GetEntry(expectedEntry.Name);
                Assert.NotNull(entry);
                if (IsUnsupported(expectedEntry))
                {
                    Assert.Throws<NotSupportedException>(() => ComputeSha256(entry));
                    continue;
                }

                Assert.Equal(expectedEntry.Sha256, ComputeSha256(entry), $"Content of {expectedEntry.Name}");
            }
        }
        finally
        {
            foreach (var archive in archives.Values)
            {
                archive.Dispose();
            }
        }
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public void Content_ReverseOrder_MatchesUnrar(string fileName)
    {
        // In a solid archive, reading an entry decodes the entries before it
        var expected = GetExpected(fileName);
        using var archive = RarFile.OpenRead(GetPath(fileName), new ArchiveReaderOptions { Password = Password });
        foreach (var expectedEntry in expected.Entries.Reverse())
        {
            if (expectedEntry.Sha256 is null || IsUnsupported(expectedEntry) || GetPassword(fileName, expectedEntry.Name) is not Password)
                continue;

            var entry = archive.GetEntry(expectedEntry.Name);
            Assert.NotNull(entry);
            Assert.Equal(expectedEntry.Sha256, ComputeSha256(entry), $"Content of {expectedEntry.Name}");
        }
    }

    [Fact]
    public void Constructor_NonSeekableStream_Throws()
    {
        using var stream = ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath("libarchive-rar.rar")), 1000);
        Assert.Throws<ArgumentException>("stream", () => new RarArchive(stream));
    }

    [Fact]
    public void Constructor_NotRar_Throws()
    {
        using var stream = new MemoryStream(new byte[100]);
        Assert.Throws<InvalidDataException>(() => new RarArchive(stream));
    }

    [Fact]
    public void Constructor_Rar14_Throws()
    {
        using var stream = new MemoryStream("RE~^\u0000\u0000\u0000\u0000"u8.ToArray());
        Assert.Throws<NotSupportedException>(() => new RarArchive(stream));
    }

    [Theory]
    [InlineData("libarchive-rar.rar")]
    [InlineData("libarchive-rar5-stored.rar")]
    [InlineData("rarfile-rar5-blake.rar")]
    public void Constructor_Sfx(string fileName)
    {
        // An SFX archive is an executable followed by the archive
        var archiveBytes = File.ReadAllBytes(GetPath(fileName));
        var stub = new byte[50_000];
        "MZ"u8.CopyTo(stub);
        for (var i = 2; i < stub.Length; i++)
        {
            stub[i] = (byte)(i * 31);
        }

        using var stream = new MemoryStream([.. stub, .. archiveBytes]);
        using var archive = new RarArchive(stream);
        var expected = GetExpected(fileName);
        Assert.Equal(expected.Entries.Select(entry => entry.Name), archive.Entries.Select(entry => entry.FullName));
        foreach (var expectedEntry in expected.Entries.Where(entry => entry.Sha256 is not null))
        {
            Assert.Equal(expectedEntry.Sha256, ComputeSha256(archive.GetEntry(expectedEntry.Name)!));
        }
    }

    [Fact]
    public void Properties_Rar5()
    {
        using var archive = RarFile.OpenRead(GetPath("rarfile-rar5-blake.rar"));
        Assert.Equal(ArchiveFormat.Rar, archive.Format);
        Assert.Equal(RarFormatVersion.Rar5, archive.FormatVersion);
        Assert.False(archive.IsSolid);
        Assert.False(archive.IsMultiVolume);
        var entry = archive.GetEntry("stest1.txt");
        Assert.NotNull(entry);
        Assert.Same(archive, entry.Archive);
        Assert.Equal(2048, entry.Length);
        Assert.Equal(55, entry.CompressedLength);
        Assert.Null(entry.Crc32);
        Assert.Equal("7cd5c1ac31f0cf58844a57fb9072c44768dbea1456e37c21e491f4853982ede0", Convert.ToHexStringLower(entry.Blake2spHash.Span));
        Assert.Equal(RarHostOperatingSystem.Unix, entry.HostOperatingSystem);
        Assert.Equal(50, entry.CompressionVersion);
        Assert.Equal(3, entry.CompressionMethod);
        Assert.Equal(128 * 1024, entry.DictionarySize);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, entry.UnixFileMode);
        Assert.Null(entry.Attributes);
        Assert.False(entry.IsEncrypted);
        Assert.False(entry.IsSolid);
        Assert.Equal("stest1.txt", entry.Name);
    }

    [Fact]
    public void Properties_Rar4()
    {
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar-windows.rar"));
        Assert.Equal(RarFormatVersion.Rar4, archive.FormatVersion);
        var entry = archive.GetEntry("testdir/test.txt");
        Assert.NotNull(entry);
        Assert.Equal(RarHostOperatingSystem.Windows, entry.HostOperatingSystem);
        Assert.Equal(FileAttributes.Archive, entry.Attributes);
        Assert.Null(entry.UnixFileMode);
        Assert.Equal(20, entry.CompressionVersion);
        Assert.Equal(0, entry.CompressionMethod);
        Assert.True(entry.Blake2spHash.IsEmpty);
        Assert.NotNull(entry.Crc32);
        Assert.True(archive.GetEntry("testdir")!.IsDirectory);
    }

    [Fact]
    public void Solid()
    {
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar5-multiple-files-solid.rar"));
        Assert.True(archive.IsSolid);
        Assert.False(archive.Entries[0].IsSolid);
        Assert.True(archive.Entries[1].IsSolid);
    }

    [Fact]
    public void Links()
    {
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar5-symlink.rar"));
        Assert.Equal("file.txt", archive.GetEntry("symlink.txt")?.LinkTarget);

        using var hardLinks = RarFile.OpenRead(GetPath("libarchive-rar5-hardlink.rar"));
        var link = hardLinks.Entries.Single(entry => entry.HardLinkTarget is not null);
        Assert.Equal("file.txt", link.HardLinkTarget);
        Assert.Null(link.LinkTarget);

        using var rar4 = RarFile.OpenRead(GetPath("libarchive-rar.rar"));
        Assert.Equal("test.txt", rar4.GetEntry("testlink")?.LinkTarget);
    }

    [Fact]
    public void Password_RarFiveHeaders_Wrong()
    {
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("rarfile-rar5-hpsw.rar"), new ArchiveReaderOptions { Password = "wrong" }));
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("rarfile-rar5-hpsw.rar")));
    }

    [Fact]
    public void Password_RarFourHeaders_Wrong()
    {
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("rarfile-rar3-comment-hpsw.rar"), new ArchiveReaderOptions { Password = "wrong" }));
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("libarchive-rar4-encrypted-filenames.rar")));
    }

    [Fact]
    public void Password_RarFive_Wrong()
    {
        using var archive = RarFile.OpenRead(GetPath("rarfile-rar5-psw-blake.rar"), new ArchiveReaderOptions { Password = "wrong" });
        var entry = archive.Entries.First(entry => entry.IsEncrypted);
        Assert.Throws<ArchivePasswordException>(() => entry.Open());
    }

    [Fact]
    public void Password_RarFour_Wrong()
    {
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar4-encrypted.rar"), new ArchiveReaderOptions { Password = "wrong" });
        var entry = archive.GetEntry("b.txt");
        Assert.NotNull(entry);
        Assert.True(entry.IsEncrypted);
        Assert.Throws<ArchivePasswordException>(() => ComputeSha256(entry));

        // The entries that are not encrypted do not need the password
        Assert.False(archive.GetEntry("a.txt")!.IsEncrypted);
        Assert.Equal(GetExpected("libarchive-rar4-encrypted.rar").Entries.Single(e => e.Name is "a.txt").Sha256, ComputeSha256(archive.GetEntry("a.txt")!));
    }

    [Fact]
    public void Password_Missing()
    {
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar4-encrypted.rar"));
        Assert.Throws<ArchivePasswordException>(() => archive.GetEntry("b.txt")!.Open());
    }

    [Fact]
    public void Password_Example()
    {
        var path = GetPath("rarfile-rar5-hpsw.rar");

        #region RarArchive_Password
        using var archive = RarFile.OpenRead(path, new ArchiveReaderOptions { Password = "password" });
        foreach (var entry in archive.Entries)
        {
            Assert.True(entry.IsEncrypted);
            using var reader = new StreamReader(entry.Open());
            var content = reader.ReadToEnd();
            Assert.HasCount((int)entry.Length, content);
        }
        #endregion
    }

    [Fact]
    public void Read_Example()
    {
        var path = GetPath("libarchive-rar5-multiple-files-solid.rar");

        #region RarArchive_Read
        using var stream = File.OpenRead(path);
        using var archive = new RarArchive(stream);
        Assert.Equal(RarFormatVersion.Rar5, archive.FormatVersion);
        Assert.True(archive.IsSolid);
        foreach (var entry in archive.Entries)
        {
            using var content = entry.Open();
            using var buffer = new MemoryStream();
            content.CopyTo(buffer);
            Assert.Equal(entry.Length, buffer.Length);
        }
        #endregion
    }

    [Fact]
    public void Corrupted_CompressedData()
    {
        var bytes = File.ReadAllBytes(GetPath("libarchive-rar5-compressed.rar"));
        using (var archive = new RarArchive(new MemoryStream(bytes)))
        {
            var entry = archive.Entries[0];
            var offset = FindDataOffset(bytes, archive.Entries[0]);
            bytes[offset + 20] ^= 0x55;
        }

        using var corrupted = new RarArchive(new MemoryStream(bytes));
        Assert.Throws<InvalidDataException>(() => ComputeSha256(corrupted.Entries[0]));
    }

    [Fact]
    public void Corrupted_StoredData()
    {
        var bytes = File.ReadAllBytes(GetPath("libarchive-rar5-stored.rar"));
        bytes[^20] ^= 0x55;
        using var archive = new RarArchive(new MemoryStream(bytes));
        Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
    }

    [Fact]
    public void Corrupted_RepeatedDistanceNotSet()
    {
        // A RAR5 entry whose compressed data repeat an old distance before any match set one (found by fuzzing): the
        // distance is 0, which used to loop forever
        var bytes = Convert.FromBase64String(
            "UmFyIRoHAQDz4YLrCwEFBwAGAQGAgIAAicZf2iYCAwvpAgSwCaSDAs1wynyABQEIdGVzdC5iaW4KAxOLV6xb+BitHsr0ZQEnZWBU" +
            "H1V2Xb+UknHJz2WWWQxw2WWTGMWSE4ZCSSThkJCSSSQk45JJIQhJJCEJJJCSSEISEs21b3t9Mw6AfR0Drj+eup/3Qf732vfdea86" +
            "X+gAQAEAyCCfn49vX08vHv7uzr6uno5+Xk4+Lh4N/d3NrZ19bV1NPS0M/NzMrJyMfGxcTDwb+9vLu5uLe2tbSzsrGvrq2rqqmnpa" +
            "SjoqGgn52cm5mXlpSTSyUjIR6FAfjoyKiYc6cNmoaEgoB+fHt6eHZ0c3Jxb21rSWdlY2FfXVtZV1VTITf1/I/QJT6JTn+ESXRYow" +
            "Z5YXajgppimUF+ZC0XadRjLDOMCoR/+glMZpCl9lUKxWVguLAZFoNy4HdeEGwA8xBIyCeZhWNAumoZbYN5uHg4Bgcg+uYROgpnYY" +
            "DwNt6Hu9h1fQjfxYQI0YMecKHk0Jg2L44OY6HCIEqeGFFjtjQ/nxUIBsIQ0IhNIxnJAvJQAdd1ZRAwUEAA==");
        using var archive = new RarArchive(new MemoryStream(bytes));
        Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
    }

    [Fact]
    public void Rar5_FilterOfTheSameBlockTwice_Throws()
    {
        // RAR5 has no chained filters: 7-Zip rejects the archive. Each filter would run over the block for 5 bytes of archive
        var data = new Rar5CraftedData();
        data.Filter(0, 1000, type: 1);
        data.Filter(0, 1000, type: 2);
        data.Literals(new byte[1000]);
        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), 1000, 1 << 20))));
        Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
    }

    [Fact]
    public void Rar29_ChainedFilters()
    {
        // DELTA then E8E9 on the same block. The hash is the one of the content that 7zz and unrar extract
        var bytes = new byte[1000];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i % 7 is 0 ? 0x18 : i % 5);
        }

        var data = new Rar29CraftedData();
        data.StartLzBlock();
        data.DeltaFilter(0, 1000, channels: 3);
        data.E8E9Filter(0, 1000);
        data.Literals(bytes);
        data.Match(500, 200);
        data.Match(1000, 200);
        data.EndFile();
        var header = new RarFileHeader { Format = RarFormatVersion.Rar4, UnpackVersion = 29, UnpackedSize = 1400, DictionarySize = 1 << 20, Method = 3 };
        using var content = RarDecoding.OpenDecoded(new MemoryStream(data.ToArray()), header, RarDecoding.CreateUnpacker(header, 1 << 30), solid: false);
        Assert.Equal("9b6226e87475db72cbdf775ffa84029b3610c367b454cccfdde8f70fe8756a0e", Convert.ToHexStringLower(SHA256.HashData(content)));
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void Rar29_ChainedFilters_Limit(int count, bool isValid)
    {
        var data = new Rar29CraftedData();
        data.StartLzBlock();
        for (var i = 0; i < count; i++)
        {
            data.DeltaFilter(0, 1000, channels: 1);
        }

        data.Literals(new byte[1000]);
        data.EndFile();
        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar29(new RarCraftedEntry("data", data.ToArray(), 1000, 1 << 20) { Content = new byte[1000] })));
        if (isValid)
        {
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(new byte[1000])), ComputeSha256(archive.Entries[0]));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
        }
    }

    [Theory]
    [InlineData(9_000, 1_000, 16 << 20)]
    [InlineData(20_000, 10, 1 << 20)]
    public void Rar5_ManyFilters(int count, int length, long dictionarySize)
    {
        // The second archive has more filters than the queue, for less data than the decoder decodes ahead
        var data = new Rar5CraftedData();
        var expected = new byte[count * length];
        for (var i = 0; i < count; i++)
        {
            data.Filter(0, (uint)length, type: 0, channels: 1);
            data.Literal(0xFF);
            data.Match(1, length - 1);
            for (var j = 0; j < length; j++)
            {
                expected[(i * length) + j] = (byte)(j + 1);
            }
        }

        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), expected.Length, dictionarySize) { Content = expected })));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(expected)), ComputeSha256(archive.Entries[0]));
    }

    [Fact]
    public void Rar5_ManyFiltersAheadOfTheData_Throws()
    {
        var data = new Rar5CraftedData();
        for (var i = 0; i < 10_000; i++)
        {
            data.Filter((uint)(10_000 + (i * 10)), 10, type: 1);
        }

        data.Literals(new byte[110_000]);
        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), 110_000, 1 << 20))));
        Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
    }

    [Fact]
    public void Rar5_FirstRead_DecodesAPartOfTheContent()
    {
        var bytes = Ppmd7Tests.CreateRandomData(8 << 20, seed: 1);
        var data = new Rar5CraftedData();
        data.Literals(bytes);
        var stream = new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), bytes.Length, 128 << 20) { Content = bytes }));
        using var archive = new RarArchive(stream);
        using var content = archive.Entries[0].Open();
        var buffer = new byte[4096];
        content.ReadExactly(buffer);
        Assert.Equal(bytes[..4096], buffer);
        Assert.True(stream.Position < 2 << 20);
    }

    [Fact]
    public void Rar5_LargeDeclaredSize_AllocatesLittle()
    {
        // The archive says that the content and its dictionary have 1 GiB, and has 100 bytes
        var data = new Rar5CraftedData();
        data.Literals(new byte[100]);
        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), 1 << 30, 1 << 30))));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 6 << 20);
    }

    [Theory]
    [InlineData(4L << 30, 5L << 30, 2L << 30, 4L << 30)]
    [InlineData(4L << 30, 3_000_000_000, 2L << 30, 3_000_004_352)]
    [InlineData(1L << 30, 5L << 30, 1L << 20, 1L << 30)]
    [InlineData(1L << 30, 3L << 20, 1L << 20, 4L << 20)]
    public void Rar5_DictionaryLargerThanMaxMemoryUsage_ThrowsWhenTheEntryIsOpened(long dictionarySize, long size, long maxMemoryUsage, long needed)
    {
        var data = new Rar5CraftedData();
        data.Literals(new byte[100]);
        using var archive = new RarArchive(
            new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), size, dictionarySize))),
            new ArchiveReaderOptions { MaxMemoryUsage = maxMemoryUsage });
        var exception = Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
        Assert.Contains(needed.ToString(CultureInfo.InvariantCulture), exception.Message);
        Assert.Contains(maxMemoryUsage.ToString(CultureInfo.InvariantCulture), exception.Message);
    }

    [Fact]
    public void Rar5_SmallFileWithADictionaryOf4GiB()
    {
        var bytes = Ppmd7Tests.CreateRandomData(100_000, seed: 1);
        var data = new Rar5CraftedData();
        data.Literals(bytes);
        data.Match(100_000, 4000);
        byte[] expected = [.. bytes, .. bytes[..4000]];
        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), expected.Length, 4L << 30) { Content = expected })));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(expected)), ComputeSha256(archive.Entries[0]));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 1 << 20);
    }

    [Theory]
    [InlineData(1 << 18, 1 << 18)]
    [InlineData(1 << 20, 1 << 20)]
    [InlineData(5 << 20, 5 << 20)]
    [InlineData(1 << 18, 1 << 21)]
    [InlineData(1 << 21, 1 << 18)]
    public void Unpacker_DictionaryLargerThanTheWindow(long firstDictionarySize, long secondDictionarySize)
    {
        // Two files of a solid stream, decoded with a window of 256 KiB: the older bytes of the dictionary are in the history
        var seed = 42u;
        var expected = new List<byte>();
        var files = new List<(byte[] Packed, int Size, long DictionarySize)>();
        var largestDictionary = 0L;
        foreach (var dictionarySize in (long[])[firstDictionarySize, secondDictionarySize])
        {
            largestDictionary = Math.Max(largestDictionary, dictionarySize);

            // What the previous window did not keep cannot be used
            var maxDistance = files.Count is 0 || firstDictionarySize >= secondDictionarySize ? largestDictionary : 1 << 18;
            var data = new Rar5CraftedData();
            var start = expected.Count;
            while (expected.Count - start < 6 << 20)
            {
                var literals = Ppmd7Tests.CreateRandomData(Next(1, 200), expected.Count);
                data.Literals(literals);
                expected.AddRange(literals);
                for (var i = 0; i < 10; i++)
                {
                    var distance = Next(0, 4) is 0 ? (int)Math.Min(maxDistance, expected.Count) : Next(1, (int)Math.Min(maxDistance, expected.Count) + 1);
                    var length = Next(6, 4000);
                    data.Match(distance, length);
                    for (var j = 0; j < length; j++)
                    {
                        expected.Add(expected[^distance]);
                    }
                }
            }

            files.Add((data.ToArray(), expected.Count - start, dictionarySize));
        }

        var unpacker = new Rar5Unpacker(1 << 30) { MaxContiguousDictionarySize = 1 << 18 };
        var actual = new MemoryStream();
        foreach (var file in files)
        {
            unpacker.StartFile(new MemoryStream(file.Packed), file.Size, file.DictionarySize, solid: actual.Length > 0);
            var buffer = new byte[10_000];
            int read;
            while ((read = unpacker.Read(buffer)) > 0)
            {
                actual.Write(buffer, 0, read);
            }

            unpacker.FinishFile();
            Assert.True(unpacker.IsFileFinished);
        }

        Assert.True(expected.ToArray().AsSpan().SequenceEqual(actual.ToArray()));

        int Next(int minimum, int maximum)
        {
            seed = (seed * 1664525) + 1013904223;
            return minimum + (int)((seed >> 4) % (uint)(maximum - minimum));
        }
    }

    [Theory]
    [InlineData(1 << 30)]
    [InlineData(1 << 18)]
    public void Unpacker_DistanceLargerThanTheDictionary_Throws(long maxContiguousDictionarySize)
    {
        var data = new Rar5CraftedData();
        data.Literal(1);
        for (var i = 0; i < 1000; i++)
        {
            data.Match(1, 4000);
        }

        data.Match((1 << 20) + 1, 100);
        var unpacker = new Rar5Unpacker(1 << 30) { MaxContiguousDictionarySize = maxContiguousDictionarySize };
        unpacker.StartFile(new MemoryStream(data.ToArray()), 4_000_101, 1 << 20, solid: false);
        Assert.Throws<InvalidDataException>(() =>
        {
            var buffer = new byte[10_000];
            while (unpacker.Read(buffer) > 0)
            {
            }
        });
        Assert.True(unpacker.IsBroken);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(65536 - 0x1100)]
    public void Unpacker_CompressedDataLongerThanTheFile(int size)
    {
        // The rest of the data is decoded for the next file of a solid stream: it needs a larger window than the file
        var bytes = Ppmd7Tests.CreateRandomData(300_000, seed: 1);
        var data = new Rar5CraftedData();
        data.Literals(bytes);
        var unpacker = new Rar5Unpacker(1 << 30);
        unpacker.StartFile(new MemoryStream(data.ToArray()), size, 1 << 22, solid: false);
        var buffer = new byte[size + 1];
        var length = 0;
        int read;
        while ((read = unpacker.Read(buffer.AsSpan(length))) > 0)
        {
            length += read;
        }

        Assert.Equal(size, length);
        unpacker.FinishFile();
        Assert.True(unpacker.IsFileFinished);

        var next = new Rar5CraftedData();
        next.Match(300_000, 1000);
        unpacker.StartFile(new MemoryStream(next.ToArray()), 1000, 1 << 22, solid: true);
        Assert.Equal(1000, unpacker.Read(buffer.AsSpan(0, 1000)));
        Assert.Equal(bytes[..1000], buffer[..1000]);
    }

    [Fact]
    public void Unpacker_Reuse_DecodesAsANewOne()
    {
        // Every compressed entry of the test files (the encrypted ones are random data), complete or not, with one decoder for each format
        var unpackers = new Dictionary<Type, RarUnpacker>();
        var index = 0;
        foreach (var (header, packed) in GetCompressedEntries())
        {
            var expected = Decode(RarDecoding.CreateUnpacker(header, 1 << 30), int.MaxValue);
            var unpacker = RarDecoding.CreateUnpacker(header, 1 << 30);
            if (!unpackers.TryAdd(unpacker.GetType(), unpacker))
            {
                unpacker = unpackers[unpacker.GetType()];
            }

            // An entry that is not read to its end, and invalid data
            Decode(unpacker, index % 5000);
            var original = packed[packed.Length / 2];
            packed[packed.Length / 2] ^= 0x55;
            Decode(unpacker, int.MaxValue);
            packed[packed.Length / 2] = original;

            Assert.Equal(expected, Decode(unpacker, int.MaxValue));
            index += 777;

            string Decode(RarUnpacker unpacker, int maxLength)
            {
                try
                {
                    using var stream = (RarUnpackStream)RarDecoding.OpenDecoded(new MemoryStream(packed), header, unpacker, solid: false);
                    var output = new MemoryStream();
                    var buffer = new byte[5000];
                    int read;
                    while (output.Length < maxLength && (read = stream.Read(buffer)) > 0)
                    {
                        output.Write(buffer, 0, read);
                    }

                    return Convert.ToHexString(SHA256.HashData(output.ToArray()));
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                {
                    return ex.Message;
                }
            }
        }

        Assert.HasCount(3, unpackers);
    }

    [Fact]
    public void Unpacker_Reuse_KeepsTheBuffers()
    {
        var data = new Rar5CraftedData();
        data.Literals(new byte[1000]);
        var packed = data.ToArray();
        var unpacker = new Rar5Unpacker(1 << 30);
        var buffer = new byte[2000];
        long allocated = 0;
        for (var i = 0; i < 100; i++)
        {
            if (i is 1)
            {
                allocated = GC.GetAllocatedBytesForCurrentThread();
            }

            unpacker.StartFile(new MemoryStream(packed), 1000, 1 << 22, solid: false);
            Assert.Equal(1000, unpacker.Read(buffer));
            unpacker.FinishFile();
        }

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 50_000);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(700)]
    [InlineData(int.MaxValue)]
    public async Task UnpackStream_ReadAsync_ReadsTheInputAsynchronously(int maxRead)
    {
        foreach (var (header, packed) in GetCompressedEntries())
        {
            if (packed.Length > 20_000 && maxRead is 1)
                continue;

            string? error = null;
            using var expected = new MemoryStream();
            using (var stream = RarDecoding.OpenDecoded(new MemoryStream(packed), header, RarDecoding.CreateUnpacker(header, 1 << 30), solid: false))
            {
                try
                {
                    stream.CopyTo(expected);
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                {
                    error = ex.Message;
                }
            }

            using var actual = new MemoryStream();
            var source = new AsyncOnlyStream(packed, maxRead);
            await using var asyncStream = (RarUnpackStream)RarDecoding.OpenDecoded(source, header, RarDecoding.CreateUnpacker(header, 1 << 30), solid: false);
            try
            {
                await asyncStream.CopyToAsync(actual, TestContext.Current.CancellationToken);
                Assert.True(asyncStream.IsCompleted);
                Assert.Null(error);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                Assert.Equal(error, ex.Message);
            }

            Assert.True(expected.ToArray().AsSpan().SequenceEqual(actual.ToArray()));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5000)]
    public async Task UnpackStream_ReadAsync_CodeOfAFilterLongerThanTheBufferedInput(int maxRead)
    {
        var data = new Rar29CraftedData();
        data.StartLzBlock();
        data.Literals([1, 2, 3]);
        data.DeltaFilterWithPadding(0, 100, channels: 1, codeLength: 60_000);
        data.Literals(Enumerable.Repeat((byte)0xFF, 100).ToArray());
        data.EndFile();
        var header = new RarFileHeader { Format = RarFormatVersion.Rar4, UnpackVersion = 29, UnpackedSize = 103, DictionarySize = 1 << 20, Method = 3 };
        await using var stream = RarDecoding.OpenDecoded(new AsyncOnlyStream(data.ToArray(), maxRead), header, RarDecoding.CreateUnpacker(header, 1 << 30), solid: false);
        using var actual = new MemoryStream();
        await stream.CopyToAsync(actual, TestContext.Current.CancellationToken);
        Assert.Equal([1, 2, 3, .. Enumerable.Range(1, 100).Select(value => (byte)value)], actual.ToArray());
    }

    [Fact]
    public async Task UnpackStream_ReadAsync_CanBeCanceledThenContinued()
    {
        var bytes = Ppmd7Tests.CreateRandomData(200_000, seed: 1);
        var data = new Rar5CraftedData();
        data.Literals(bytes);
        var header = new RarFileHeader { Format = RarFormatVersion.Rar5, UnpackVersion = 50, UnpackedSize = bytes.Length, DictionarySize = 1 << 20, Method = 3 };
        var source = new AsyncOnlyStream(data.ToArray(), maxRead: 10_000);
        await using var stream = (RarUnpackStream)RarDecoding.OpenDecoded(source, header, RarDecoding.CreateUnpacker(header, 1 << 30), solid: false);
        using var actual = new MemoryStream();
        var buffer = new byte[50_000];
        var canceledReads = 0;
        while (true)
        {
            source.IsPaused = !source.IsPaused;
            using var cancellation = new CancellationTokenSource();
            var read = stream.ReadAsync(buffer, cancellation.Token).AsTask();
            if (!read.IsCompleted)
            {
                canceledReads++;
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
                continue;
            }

            var count = await read;
            if (count is 0)
                break;

            actual.Write(buffer, 0, count);
        }

        Assert.True(canceledReads > 5);
        Assert.Equal(bytes, actual.ToArray());
    }

    [Fact]
    public async Task UnpackStream_DisposedDuringARead_CannotReuseTheDecoder()
    {
        var data = new Rar5CraftedData();
        data.Literals(new byte[1000]);
        var header = new RarFileHeader { Format = RarFormatVersion.Rar5, UnpackVersion = 50, UnpackedSize = 1000, DictionarySize = 1 << 20, Method = 3 };
        var source = new AsyncOnlyStream(data.ToArray(), maxRead: 100) { IsPaused = true };
        var stream = (RarUnpackStream)RarDecoding.OpenDecoded(source, header, RarDecoding.CreateUnpacker(header, 1 << 30), solid: false);
        using var cancellation = new CancellationTokenSource();
        var read = stream.ReadAsync(new byte[10], cancellation.Token).AsTask();
        Assert.False(read.IsCompleted);
        Assert.False(stream.CanReuseUnpacker);
        await stream.DisposeAsync();
        Assert.False(stream.CanReuseUnpacker);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.True(stream.CanReuseUnpacker);
    }

    [Theory]
    [InlineData("libarchive-rar.rar")]
    [InlineData("rarfile-rar5-times.rar")]
    public void Corrupted_Header(string fileName)
    {
        var bytes = File.ReadAllBytes(GetPath(fileName));

        // A byte of the header of the first entry
        bytes[40] ^= 0x01;
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes)));
    }

    [Fact]
    public void Truncated()
    {
        var bytes = File.ReadAllBytes(GetPath("libarchive-rar-compress-normal.rar"));
        using var archive = new RarArchive(new MemoryStream(bytes[..^5000]));
        Assert.Throws<InvalidDataException>(() =>
        {
            foreach (var entry in archive.Entries)
            {
                ComputeSha256(entry);
            }
        });
    }

    [Fact]
    public void MaxMemoryUsage_TooSmall()
    {
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar5-compressed.rar"), new ArchiveReaderOptions { MaxMemoryUsage = 1024 });
        Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
    }

    [Fact]
    public void ExtractToDirectory()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using (var archive = RarFile.OpenRead(GetPath("libarchive-rar5-multiple-files-solid.rar")))
            {
                archive.ExtractToDirectory(directory.FullName);
            }

            var expected = GetExpected("libarchive-rar5-multiple-files-solid.rar");
            foreach (var entry in expected.Entries)
            {
                Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory.FullName, entry.Name)))));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtractToDirectory_HardLinksAndFileCopies(bool isCopy)
    {
        var data = File.ReadAllBytes(GetPath("libarchive-rar5-hardlink.rar"));
        if (isCopy)
        {
            // The redirection record of the second header, from the size of the record to the length of the name
            var record = data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x0C, 0x05, 0x04, 0x00, 0x08]);
            data[record + 2] = 0x05;
            const int HeaderStart = 0x3F;
            const int HeaderEnd = 0x72;
            System.IO.Hashing.Crc32.Hash(data.AsSpan(HeaderStart + 4, HeaderEnd - HeaderStart - 4), data.AsSpan(HeaderStart, 4));
        }

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using (var archive = new RarArchive(new MemoryStream(data)))
            {
                archive.ExtractToDirectory(directory.FullName, new ArchiveExtractionOptions { MaxTotalSize = isCopy ? 10 : 5 });
                if (isCopy)
                {
                    Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(directory.FullName, new ArchiveExtractionOptions { MaxTotalSize = 9, OverwriteFiles = true }));
                }
            }

            var link = Path.Combine(directory.FullName, "hardlink.txt");
            Assert.Equal("1234\n", File.ReadAllText(link));
            File.WriteAllText(Path.Combine(directory.FullName, "file.txt"), "changed");
            Assert.Equal(isCopy ? "1234\n" : "changed", File.ReadAllText(link));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static string ComputeSha256(ArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[7919];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static void AssertEntry(RarFormatVersion format, ExpectedEntry expected, RarArchiveEntry actual)
    {
        var message = expected.Name;
        Assert.Equal(expected.Name, actual.FullName);
        Assert.Equal(expected.Type is "Directory", actual.IsDirectory, message);
        switch (expected.Type)
        {
            case "Unix symbolic link" or "Windows symbolic link" or "NTFS junction point":
                Assert.Equal(expected.Target, actual.LinkTarget, message);
                break;

            case "Hard link" or "File reference":
                Assert.Equal(expected.Target, actual.HardLinkTarget, message);
                break;

            default:
                if (!actual.IsDirectory)
                {
                    Assert.Null(actual.HardLinkTarget, message);
                }

                break;
        }

        if (!actual.IsDirectory)
        {
            Assert.Equal(expected.Size, actual.Length, message);
        }

        AssertTime(format, expected.MTime, actual.LastWriteTime, message);
        AssertTime(format, expected.CTime, actual.CreationTime, message);
        AssertTime(format, expected.ATime, actual.LastAccessTime, message);
        Assert.Equal(expected.HostOS, actual.HostOperatingSystem is RarHostOperatingSystem.MSDos ? "DOS" : actual.HostOperatingSystem.ToString(), message);
        Assert.Equal(expected.Attributes, FormatAttributes(actual), message);
        if (expected.Blake2 is not null && !actual.Blake2spHash.IsEmpty)
        {
            Assert.Equal(expected.Blake2, Convert.ToHexStringLower(actual.Blake2spHash.Span), message);
        }

        if (expected.Crc32 is not null && actual.Crc32 is { } crc && expected.Type is "File")
        {
            Assert.Equal(expected.Crc32, crc.ToString("X8", CultureInfo.InvariantCulture), message);
        }

        if (expected.Compression is not null)
        {
            // RAR 1.5(v29) -m3 -md=128k
            var version = expected.Compression[(expected.Compression.IndexOf("(v", StringComparison.Ordinal) + 2)..];
            Assert.Equal(int.Parse(version[..version.IndexOf(')', StringComparison.Ordinal)], CultureInfo.InvariantCulture), actual.CompressionVersion, message);
            var method = expected.Compression[(expected.Compression.IndexOf(" -m", StringComparison.Ordinal) + 3)..];
            Assert.Equal(method[0] - '0', actual.CompressionMethod, message);
            var dictionaryIndex = expected.Compression.IndexOf("-md=", StringComparison.Ordinal);
            if (dictionaryIndex >= 0 && !actual.IsDirectory)
            {
                var value = expected.Compression[(dictionaryIndex + 4)..];
                var size = long.Parse(value[..^1], CultureInfo.InvariantCulture) * (value[^1] switch { 'k' => 1024L, 'm' => 1024L * 1024, 'g' => 1024L * 1024 * 1024, _ => 1 });
                Assert.Equal(size, actual.DictionarySize, message);
            }
        }
    }

    private static void AssertTime(RarFormatVersion format, string? expected, DateTimeOffset? actual, string message)
    {
        // unrar shows the DOS time 0 (an invalid date) as 1979-11-30
        if (expected is null || (format is RarFormatVersion.Rar4 && expected.StartsWith("1979-11-30 00:00:00", StringComparison.Ordinal)))
        {
            Assert.Null(actual, message);
            return;
        }

        Assert.NotNull(actual, message);

        // unrar shows the times of RAR 1.5-4.x as they are stored (local times), and the times of RAR5 in UTC (TZ=UTC)
        var time = format is RarFormatVersion.Rar4 ? actual.Value.DateTime : actual.Value.UtcDateTime;
        Assert.Equal(expected[..27], time.ToString("yyyy-MM-dd HH:mm:ss,fffffff", CultureInfo.InvariantCulture), message);
    }

    private static string? FormatAttributes(RarArchiveEntry entry)
    {
        var value = entry.HostAttributes;
        if (entry.HostOperatingSystem is RarHostOperatingSystem.Unix)
        {
            var type = (value & 0xF000) switch
            {
                0x4000 => 'd',
                0xA000 => 'l',
                _ => '-',
            };

            Span<char> chars = stackalloc char[10];
            chars[0] = type;
            const string Rwx = "rwxrwxrwx";
            for (var i = 0; i < 9; i++)
            {
                chars[i + 1] = (value & (1u << (8 - i))) != 0 ? Rwx[i] : '-';
            }

            return chars.ToString();
        }

        return string.Create(7, value, static (span, value) =>
        {
            span[0] = (value & 0x2000) != 0 ? 'I' : '.';
            span[1] = (value & 0x0800) != 0 ? 'C' : '.';
            span[2] = (value & 0x0020) != 0 ? 'A' : '.';
            span[3] = (value & 0x0010) != 0 ? 'D' : '.';
            span[4] = (value & 0x0004) != 0 ? 'S' : '.';
            span[5] = (value & 0x0002) != 0 ? 'H' : '.';
            span[6] = (value & 0x0001) != 0 ? 'R' : '.';
        });
    }

    /// <summary>Gets the headers and the packed data of the compressed entries of the test files that are in one part. The encrypted ones are random data for the decoder.</summary>
    private static List<(RarFileHeader Header, byte[] Packed)> GetCompressedEntries()
    {
        var result = new List<(RarFileHeader Header, byte[] Packed)>();
        foreach (var path in Directory.GetFiles(Path.GetDirectoryName(GetPath("expected.json"))!, "*.rar").Order(StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(path);
            try
            {
                using var archive = new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = "password" });
                foreach (var entry in archive.Entries)
                {
                    if (entry.Data is { IsCompressed: true, Parts: [var part] } && entry.Data.Header.UnpackVersion is not 15 && part.Length > 0)
                    {
                        result.Add((entry.Data.Header, bytes.AsSpan((int)part.Offset, (int)part.Length).ToArray()));
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArchivePasswordException)
            {
            }
        }

        Assert.HasCountGreaterThan(20, result);
        return result;
    }

    private static int FindDataOffset(byte[] archive, RarArchiveEntry entry)
    {
        // The compressed data are at the end of the archive, before the end header
        return archive.Length - (int)entry.CompressedLength - 8;
    }

    private static Dictionary<string, ExpectedArchive> LoadExpectations()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(GetPath("expected.json")));
        var result = new Dictionary<string, ExpectedArchive>(StringComparer.Ordinal);
        foreach (var archive in document.RootElement.EnumerateObject())
        {
            var entries = archive.Value.GetProperty("entries").EnumerateArray().Select(entry => new ExpectedEntry(
                entry.GetProperty("name").GetString()!,
                entry.GetProperty("type").GetString()!,
                entry.GetProperty("size").GetInt64(),
                entry.GetProperty("mtime").GetString(),
                entry.GetProperty("ctime").GetString(),
                entry.GetProperty("atime").GetString(),
                entry.GetProperty("attributes").GetString(),
                entry.GetProperty("crc32").GetString(),
                entry.GetProperty("blake2").GetString(),
                entry.GetProperty("hostOS").GetString(),
                entry.GetProperty("compression").GetString(),
                entry.GetProperty("target").GetString(),
                entry.TryGetProperty("sha256", out var sha) ? sha.GetString() : null)).ToArray();
            result.Add(archive.Name, new ExpectedArchive(archive.Value.GetProperty("comment").GetString(), entries));
        }

        return result;
    }

    /// <summary>A stream that refuses the synchronous reads. While it is paused, the reads wait until they are canceled.</summary>
    private sealed class AsyncOnlyStream(byte[] data, int maxRead) : Stream
    {
        private int _position;

        public bool IsPaused { get; set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous reads are not allowed.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (IsPaused)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var count = Math.Min(Math.Min(buffer.Length, maxRead), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    internal sealed record ExpectedArchive(string? Comment, ExpectedEntry[] Entries);

    internal sealed record ExpectedEntry(string Name, string Type, long Size, string? MTime, string? CTime, string? ATime, string? Attributes, string? Crc32, string? Blake2, string? HostOS, string? Compression, string? Target, string? Sha256);
}
