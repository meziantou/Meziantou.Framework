using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>Gets the password of an entry: two test files encrypt an entry with another password.</summary>
    internal static string GetPassword(string fileName, string entryName)
    {
        return fileName is "generated-rar4-encrypted.rar" or "generated-rar5-encrypted.rar" && entryName is "d.txt" ? "password2" : Password;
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
        using var stream = ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath("generated-rar4-stored.rar")), 1000);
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
    [InlineData("generated-rar4-stored.rar")]
    [InlineData("generated-rar5-stored.rar")]
    [InlineData("generated-rar5-blake2.rar")]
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
        using var archive = RarFile.OpenRead(GetPath("generated-rar5-blake2.rar"));
        Assert.Equal(ArchiveFormat.Rar, archive.Format);
        Assert.Equal(RarFormatVersion.Rar5, archive.FormatVersion);
        Assert.False(archive.IsSolid);
        Assert.False(archive.IsMultiVolume);
        var entry = archive.GetEntry("stest1.txt");
        Assert.NotNull(entry);
        Assert.Same(archive, entry.Archive);
        Assert.Equal(2048, entry.Length);
        Assert.Equal(33, entry.CompressedLength);
        Assert.Null(entry.Crc32);
        Assert.Equal("2257a789bbd00096387cd463c9c078845fdf97acff4594c4cc5571d7f74ec531", Convert.ToHexStringLower(entry.Blake2spHash.Span));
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
        using var archive = RarFile.OpenRead(GetPath("generated-rar5-solid.rar"));
        Assert.True(archive.IsSolid);
        Assert.False(archive.Entries[0].IsSolid);
        Assert.True(archive.Entries[1].IsSolid);
    }

    [Theory]
    [InlineData(ReadMode.ToEnd)]
    [InlineData(ReadMode.ExactLength)]
    [InlineData(ReadMode.FirstByte)]
    public void Solid_InOrder_DecodesOnce(ReadMode mode)
    {
        const int Count = 50;
        var content = new byte[20_000];
        var bytes = RarBuilder.CreateRar5([RarBuilder.Rar5Main(solid: true), .. Enumerable.Range(0, Count).Select(i => RarBuilder.Rar5CompressedFile($"file{i}", CreateContent(i), solid: i > 0)), RarBuilder.Rar5End()]);
        using var stream = new CountingStream(bytes);
        using var archive = new RarArchive(stream);
        var headers = stream.BytesRead;
        for (var i = 0; i < Count; i++)
        {
            using var entry = archive.Entries[i].Open();
            switch (mode)
            {
                case ReadMode.ToEnd:
                    using (var copy = new MemoryStream())
                    {
                        entry.CopyTo(copy);
                        Assert.Equal(CreateContent(i), copy.ToArray());
                    }

                    break;

                case ReadMode.ExactLength:
                    entry.ReadExactly(content);
                    Assert.Equal(CreateContent(i), content);
                    break;

                default:
                    Assert.Equal(i, entry.ReadByte());
                    break;
            }
        }

        Assert.True(stream.BytesRead - headers <= bytes.Length, $"{stream.BytesRead - headers} bytes read for an archive of {bytes.Length} bytes");

        static byte[] CreateContent(int index)
        {
            var content = new byte[20_000];
            content.AsSpan().Fill((byte)index);
            return content;
        }
    }

    [Fact]
    public void Solid_TwoStreams()
    {
        // Two entries of a solid archive read at the same time do not share a decoder
        const string FileName = "generated-rar5-solid.rar";
        var expected = GetExpected(FileName);
        using var archive = RarFile.OpenRead(GetPath(FileName));
        using var first = archive.Entries[1].Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1000];
        hash.AppendData(buffer, 0, first.Read(buffer));
        Assert.Equal(expected.Entries[2].Sha256, ComputeSha256(archive.Entries[2]));
        int read;
        while ((read = first.Read(buffer)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        Assert.Equal(expected.Entries[1].Sha256, Convert.ToHexStringLower(hash.GetHashAndReset()));
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.ReadByte());
        Assert.Equal(expected.Entries[3].Sha256, ComputeSha256(archive.Entries[3]));
        Assert.Equal(expected.Entries[0].Sha256, ComputeSha256(archive.Entries[0]));
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Async(string fileName)
    {
        // Once the headers are read, the streams refuse the synchronous reads
        var expected = GetExpected(fileName);
        var streams = RarReaderTests.GetVolumePaths(fileName).Select(path => new CountingStream(File.ReadAllBytes(path))).ToArray();
        var options = new ArchiveReaderOptions { Password = Password, VolumeResolver = index => index < streams.Length ? streams[index] : null };
        await using var archive = new RarArchive(streams[0], options);
        foreach (var stream in streams)
        {
            stream.IsAsynchronous = true;
        }

        var count = 0;
        foreach (var index in Enumerable.Range(0, expected.Entries.Length).Concat(Enumerable.Range(0, Math.Min(3, expected.Entries.Length)).Reverse()))
        {
            var expectedEntry = expected.Entries[index];
            if (expectedEntry.Sha256 is null || IsUnsupported(expectedEntry) || GetPassword(fileName, expectedEntry.Name) is not Password)
                continue;

            await using var content = await archive.Entries[index].OpenAsync(XunitCancellationToken);
            Assert.Equal(expectedEntry.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(content, XunitCancellationToken)), $"Content of {expectedEntry.Name}");
            count++;
        }

        Assert.Equal(expected.Entries.Any(entry => entry.Sha256 is not null && !IsUnsupported(entry) && GetPassword(fileName, entry.Name) is Password), count > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Async_CanceledRead(bool dispose)
    {
        // The next entry of the solid stream continues after a read that was canceled, or that is still pending
        var content = new byte[300_000];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)((i * 7) ^ (i >> 8));
        }

        await using var stream = new CountingStream(RarBuilder.CreateRar5(RarBuilder.Rar5Main(solid: true), RarBuilder.Rar5CompressedFile("a", content, solid: false), RarBuilder.Rar5CompressedFile("b", content, solid: true), RarBuilder.Rar5End()));
        await using var archive = new RarArchive(stream);
        stream.IsAsynchronous = true;
        var first = await archive.Entries[0].OpenAsync(XunitCancellationToken);
        Assert.True(await first.ReadAsync(new byte[1000], XunitCancellationToken) > 0);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        stream.IsPaused = true;
        var read = first.CopyToAsync(Stream.Null, cancellation.Token);
        Assert.False(read.IsCompleted);
        if (dispose)
        {
            await first.DisposeAsync();
        }
        else
        {
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
            await first.DisposeAsync();
        }

        stream.IsPaused = false;
        await using (var second = await archive.Entries[1].OpenAsync(XunitCancellationToken))
        {
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), Convert.ToHexStringLower(await SHA256.HashDataAsync(second, XunitCancellationToken)));
        }

        if (dispose)
        {
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => read);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotSolid_ReusesTheDecoder(bool forwardOnly)
    {
        const int Count = 100;
        var content = new byte[2000];
        var bytes = RarBuilder.CreateRar5([RarBuilder.Rar5Main(), .. Enumerable.Range(0, Count).Select(i => RarBuilder.Rar5CompressedFile($"file{i}", content, solid: false)), RarBuilder.Rar5End()]);
        var buffer = new byte[4096];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (forwardOnly)
        {
            using var reader = RarArchive.CreateForwardReader(new MemoryStream(bytes), options: null, leaveOpen: false);
            while (reader.MoveToNextEntry())
            {
                Read(reader.Entry!);
            }
        }
        else
        {
            using var archive = new RarArchive(new MemoryStream(bytes));
            foreach (var entry in archive.Entries)
            {
                Read(entry);
            }
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(allocated < Count * 16 * 1024, $"{allocated} bytes allocated for {Count} entries");

        void Read(ArchiveEntry entry)
        {
            using var stream = entry.Open();
            Assert.Equal(content.Length, stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
        }
    }

    [Theory]
    [InlineData(1 << 20, true)]
    [InlineData(1 << 25, false)]
    public void Decoder_KeptWhenItIsSmall(int size, bool isKept)
    {
        var packed = new Rar5CraftedData();
        packed.Literal(1);
        for (var length = 1; length < size;)
        {
            var count = Math.Min(4096, size - length);
            packed.Match(1, count);
            length += count;
        }

        var data = packed.ToArray();
        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("a", data, size, 1 << 25), new RarCraftedEntry("b", data, size, 1 << 25))));
        for (var i = 0; i < 2; i++)
        {
            using (var stream = archive.Entries[i].Open())
            {
                Assert.Equal(0, archive.IdleDecoderMemory);
                stream.CopyTo(Stream.Null);
            }

            Assert.Equal(isKept, archive.IdleDecoderMemory > 0);
        }
    }

    [Fact]
    public void Solid_CorruptedEntry()
    {
        // The entries before the corrupted one can be read, and the entries of the next solid stream too
        var corrupted = RarBuilder.Rar5CompressedFile("b", [2], solid: true);
        corrupted[^2] ^= 0xFF;
        var bytes = RarBuilder.CreateRar5(
            RarBuilder.Rar5Main(solid: true),
            RarBuilder.Rar5CompressedFile("a", [1], solid: false),
            corrupted,
            RarBuilder.Rar5CompressedFile("c", [3], solid: true),
            RarBuilder.Rar5CompressedFile("d", [4], solid: false),
            RarBuilder.Rar5CompressedFile("e", [5], solid: true),
            RarBuilder.Rar5End());
        using var archive = new RarArchive(new MemoryStream(bytes));
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(1, ReadByte("a"));
            Assert.Throws<InvalidDataException>(() => ReadByte("b"));
            Assert.Throws<InvalidDataException>(() => ReadByte("c"));
            Assert.Equal(5, ReadByte("e"));
            Assert.Equal(4, ReadByte("d"));
        }

        int ReadByte(string name)
        {
            using var stream = archive.GetEntry(name)!.Open();
            return stream.ReadByte();
        }
    }

    [Fact]
    public void Links_LongTarget()
    {
        // A symbolic link whose size is unknown: its target is read up to the limit
        var bytes = RarBuilder.CreateRar4(
            RarBuilder.Rar4Main(),
            RarBuilder.Rar4File("link", new byte[4 * 1024 * 1024], flags: 0x0100, attributes: 0xA1FF, unpackedSize: uint.MaxValue),
            RarBuilder.Rar4File("small", "target"u8.ToArray(), flags: 0x0100, attributes: 0xA1FF, unpackedSize: uint.MaxValue),
            RarBuilder.Rar4End());
        using var stream = new CountingStream(bytes);
        using var archive = new RarArchive(stream);
        var headers = stream.BytesRead;
        Assert.Equal(-1, archive.Entries[0].Length);
        Assert.Throws<InvalidDataException>(() => archive.Entries[0].LinkTarget);
        Assert.Throws<InvalidDataException>(() => archive.Entries[0].LinkTarget);
        Assert.True(stream.BytesRead - headers <= 128 * 1024, $"{stream.BytesRead - headers} bytes read");
        Assert.Equal("target", archive.Entries[1].LinkTarget);
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_Links()
    {
        // The target of a symbolic link of RAR4 is the content of its entry, which is read asynchronously
        var bytes = RarBuilder.CreateRar4(
            RarBuilder.Rar4Main(),
            RarBuilder.Rar4File("file", [1, 2]),
            RarBuilder.Rar4File("link", "file"u8.ToArray(), attributes: 0xA1FF),
            RarBuilder.Rar4File("long", new byte[100_000], attributes: 0xA1FF, unpackedSize: uint.MaxValue),
            RarBuilder.Rar4End());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using var stream = new CountingStream(bytes);
            await using var archive = new RarArchive(stream);
            stream.IsAsynchronous = true;
            Assert.Equal("file", await archive.Entries[1].GetLinkTargetAsync(XunitCancellationToken));
            await Assert.ThrowsAsync<InvalidDataException>(async () => await archive.Entries[2].GetLinkTargetAsync(XunitCancellationToken));
            await Assert.ThrowsAsync<InvalidDataException>(() => archive.ExtractToDirectoryAsync(directory.FullName, cancellationToken: XunitCancellationToken));
            Assert.Equal([1, 2], await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "file"), XunitCancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Links()
    {
        using var archive = RarFile.OpenRead(GetPath("generated-rar5-symlinks.rar"));
        Assert.Equal("file.txt", archive.GetEntry("symlink.txt")?.LinkTarget);

        using var hardLinks = RarFile.OpenRead(GetPath("generated-rar5-hardlink.rar"));
        var link = hardLinks.Entries.Single(entry => entry.HardLinkTarget is not null);
        Assert.Equal("file.txt", link.HardLinkTarget);
        Assert.Null(link.LinkTarget);

        using var rar4 = RarFile.OpenRead(GetPath("generated-rar4-stored.rar"));
        Assert.Equal("test.txt", rar4.GetEntry("testlink")?.LinkTarget);
    }

    [Fact]
    public void Password_RarFiveHeaders_Wrong()
    {
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("generated-rar5-encrypted-headers.rar"), new ArchiveReaderOptions { Password = "wrong" }));
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("generated-rar5-encrypted-headers.rar")));
    }

    [Fact]
    public void Password_RarFourHeaders_Wrong()
    {
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("generated-rar4-encrypted-headers-comment.rar"), new ArchiveReaderOptions { Password = "wrong" }));
        Assert.Throws<ArchivePasswordException>(() => RarFile.OpenRead(GetPath("generated-rar4-encrypted-headers.rar")));
    }

    [Theory]
    [InlineData("generated-rar4-encrypted-headers.rar")]
    [InlineData("generated-rar4-encrypted-headers-comment.rar")]
    public void Password_RarFourHeaders_Wrong_LargeArchive(string fileName)
    {
        // The size of a header decrypted with a wrong password is random: the archive is larger than most of these sizes
        byte[] bytes = [.. File.ReadAllBytes(GetPath(fileName)), .. new byte[1024 * 1024]];
        for (var i = 0; i < 20; i++)
        {
            Assert.Throws<ArchivePasswordException>(() => new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = "wrong" + i.ToString(CultureInfo.InvariantCulture) }));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(23)]
    [InlineData(24)]
    public void Password_RarFourHeaders_Truncated(int length)
    {
        // The signature and the main header are not encrypted, and an encrypted header starts with its salt
        var bytes = File.ReadAllBytes(GetPath("generated-rar4-encrypted-headers.rar"));
        using (var archive = new RarArchive(new MemoryStream(bytes[..20]), new ArchiveReaderOptions { Password = Password }))
        {
            Assert.Empty(archive.Entries);
        }

        Assert.Throws<ArchivePasswordException>(() => new RarArchive(new MemoryStream(bytes[..(20 + length)]), new ArchiveReaderOptions { Password = Password }));
    }

    [Fact]
    public void Password_RarFiveHeaders_Corrupted()
    {
        // The archive checks the password: the error is not a wrong password
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-encrypted-headers.rar"));
        bytes[150] ^= 0x01;
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password }));
        Assert.Throws<ArchivePasswordException>(() => new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = "wrong" }));
    }

    [Fact]
    public void Password_RarFourHeaders_Corrupted()
    {
        // The first header verifies the password: the second one, after the salt of the first header, its 64 bytes and the 32
        // bytes of the content, is corrupted
        var bytes = File.ReadAllBytes(GetPath("generated-rar4-encrypted-headers.rar"));
        bytes[20 + 8 + 64 + 32 + 8 + 20] ^= 0x01;
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EncryptedHeaders_ManyEntries(bool rar5)
    {
        const int Count = 2000;
        var content = new byte[1000];
        byte[] bytes;
        if (rar5)
        {
            var salt = RarBuilder.CreateSalt(1, 16);
            var ivs = 0;
            bytes = RarBuilder.CreateRar5(
            [
                RarBuilder.Rar5Encryption(Password, salt, kdfCount: 4),
                Encrypt(RarBuilder.Rar5Main(), 0),
                .. Enumerable.Range(0, Count).Select(i => Encrypt(RarBuilder.Rar5File($"file{i}.bin", content), content.Length)),
                Encrypt(RarBuilder.Rar5End(), 0),
            ]);

            byte[] Encrypt(byte[] block, int dataLength) => RarBuilder.Rar5EncryptHeader(block, Password, salt, kdfCount: 4, RarBuilder.CreateSalt(ivs++, 16), dataLength);
        }
        else
        {
            // RAR uses the same salt for the headers it writes at once
            var salt = RarBuilder.CreateSalt(1, 8);
            var (key, iv) = Internals.Rar.RarKeyStore.DeriveRar3Key(Password, salt);
            bytes = RarBuilder.CreateRar4(
            [
                RarBuilder.Rar4Main(0x0080),
                .. Enumerable.Range(0, Count).Select(i => Encrypt(RarBuilder.Rar4File($"file{i}.bin", content), content.Length)),
                Encrypt(RarBuilder.Rar4End(), 0),
            ]);

            byte[] Encrypt(byte[] block, int dataLength) => RarBuilder.Rar4EncryptHeader(block, key, iv, salt, dataLength);
        }

        using var archive = new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password });
        Assert.Equal(Enumerable.Range(0, Count).Select(i => $"file{i}.bin"), archive.Entries.Select(entry => entry.FullName));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), ComputeSha256(archive.Entries[^1]));

        var exception = Assert.Throws<ArchivePasswordException>(() => new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = "wrong" }));
        Assert.Contains("password", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MaxKeyDerivationIterations_Entries()
    {
        // Each entry has its own salt, and needs 2^4 iterations
        var bytes = RarBuilder.CreateRar5([RarBuilder.Rar5Main(), .. Enumerable.Range(0, 4).Select(i => RarBuilder.Rar5EncryptedFile($"file{i}", "content"u8.ToArray(), Password, RarBuilder.CreateSalt(i % 3, 16), kdfCount: 4)), RarBuilder.Rar5End()]);
        using var archive = new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 32 });
        ComputeSha256(archive.Entries[0]);
        ComputeSha256(archive.Entries[1]);
        Assert.Throws<InvalidDataException>(() => archive.Entries[2].Open());

        // The keys that are derived already do not count again
        ComputeSha256(archive.Entries[3]);

        using var allowed = new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 48 });
        foreach (var entry in allowed.Entries)
        {
            ComputeSha256(entry);
        }
    }

    [Fact]
    public void MaxKeyDerivationIterations_RarFourHeaders()
    {
        var bytes = RarBuilder.CreateRar4(
            RarBuilder.Rar4Main(0x0080),
            RarBuilder.Rar4EncryptHeader(RarBuilder.Rar4File("a", [1]), Password, RarBuilder.CreateSalt(1, 8), dataLength: 1),
            RarBuilder.Rar4EncryptHeader(RarBuilder.Rar4File("b", [1]), Password, RarBuilder.CreateSalt(2, 8), dataLength: 1),
            RarBuilder.Rar4EncryptHeader(RarBuilder.Rar4End(), Password, RarBuilder.CreateSalt(1, 8)));

        // A key of RAR 2.9 counts for 2^15 iterations
        using var archive = new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 2 << 15 });
        Assert.HasCount(2, archive.Entries);
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = (2 << 15) - 1 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(10)]
    public void KeyDerivation_RarFive(int kdfCount)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Internals.Rar.RarKeyStore.DeriveRar5Key("pässword", salt, kdfCount);
        Assert.Equal(Derive(0), key.Key);
        Assert.Equal(Derive(16), key.HashKey);
        var check = Derive(32);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => (byte)(check[i] ^ check[i + 8] ^ check[i + 16] ^ check[i + 24])), key.PasswordCheck);

        byte[] Derive(int extraIterations) => Rfc2898DeriveBytes.Pbkdf2("pässword", salt, (1 << kdfCount) + extraIterations, HashAlgorithmName.SHA256, 32);
    }

    [Fact]
    public void Password_RarFive_Wrong()
    {
        using var archive = RarFile.OpenRead(GetPath("generated-rar5-encrypted-blake2.rar"), new ArchiveReaderOptions { Password = "wrong" });
        var entry = archive.Entries.First(entry => entry.IsEncrypted);
        Assert.Throws<ArchivePasswordException>(() => entry.Open());
    }

    [Fact]
    public void Password_RarFour_Wrong()
    {
        using var archive = RarFile.OpenRead(GetPath("generated-rar4-encrypted.rar"), new ArchiveReaderOptions { Password = "wrong" });
        var entry = archive.GetEntry("b.txt");
        Assert.NotNull(entry);
        Assert.True(entry.IsEncrypted);
        Assert.Throws<ArchivePasswordException>(() => ComputeSha256(entry));

        // The entries that are not encrypted do not need the password
        Assert.False(archive.GetEntry("a.txt")!.IsEncrypted);
        Assert.Equal(GetExpected("generated-rar4-encrypted.rar").Entries.Single(e => e.Name is "a.txt").Sha256, ComputeSha256(archive.GetEntry("a.txt")!));
    }

    [Fact]
    public void Password_RarFourSolid_Wrong()
    {
        // The next entries depend on the first one, which a wrong password corrupts
        for (var i = 0; i < 4; i++)
        {
            using var archive = RarFile.OpenRead(GetPath("generated-rar4-encrypted-solid.rar"), new ArchiveReaderOptions { Password = "wrong" + i.ToString(CultureInfo.InvariantCulture) });
            foreach (var entry in archive.Entries.Concat(archive.Entries.Reverse()))
            {
                Assert.Throws<ArchivePasswordException>(() => ComputeSha256(entry));
            }
        }
    }

    [Fact]
    public void Password_Missing()
    {
        using var archive = RarFile.OpenRead(GetPath("generated-rar4-encrypted.rar"));
        Assert.Throws<ArchivePasswordException>(() => archive.GetEntry("b.txt")!.Open());
    }

    [Fact]
    public void Password_Example()
    {
        var path = GetPath("generated-rar5-encrypted-headers.rar");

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
        var path = GetPath("generated-rar5-solid.rar");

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
    public async Task CreateAsync_Example()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var stream = new ScriptedReadStream(await File.ReadAllBytesAsync(GetPath("generated-rar5-solid.rar"), cancellationToken)) { Seekable = true, AsyncOnly = true };

        #region RarArchive_CreateAsync
        // The stream may refuse synchronous reads
        await using var archive = await RarArchive.CreateAsync(stream, cancellationToken: cancellationToken);
        foreach (var entry in archive.Entries)
        {
            await using var content = await entry.OpenAsync(cancellationToken);
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Assert.Equal(entry.Length, buffer.Length);
        }
        #endregion

        Assert.NotEmpty(archive.Entries);
    }

    [Fact]
    public void MaxEntryCount()
    {
        var path = GetPath("generated-rar5-subdirs.rar");
        var count = GetExpected("generated-rar5-subdirs.rar").Entries.Length;
        using var archive = RarFile.OpenRead(path, new ArchiveReaderOptions { MaxEntryCount = count });
        Assert.HasCount(count, archive.Entries);
        Assert.Throws<InvalidDataException>(() => RarFile.OpenRead(path, new ArchiveReaderOptions { MaxEntryCount = count - 1 }));
    }

    [Fact]
    public void Constructor_ReadsHeadersOnly()
    {
        const int Count = 200;
        var content = new byte[100_000];
        using var stream = new CountingStream(RarBuilder.CreateRar5([RarBuilder.Rar5Main(), .. Enumerable.Range(0, Count).Select(i => RarBuilder.Rar5File($"file{i}", content)), RarBuilder.Rar5End()]));
        using var archive = new RarArchive(stream);
        Assert.HasCount(Count, archive.Entries);
        Assert.True(stream.BytesRead <= (Count + 2) * 4096, $"{stream.BytesRead} bytes read");
    }

    [Fact]
    public void Constructor_SmallEntries_ReadsLargeBlocks()
    {
        const int Count = 5000;
        using var stream = new CountingStream(RarBuilder.CreateRar5([RarBuilder.Rar5Main(), .. Enumerable.Range(0, Count).Select(i => RarBuilder.Rar5File($"file{i}", new byte[200])), RarBuilder.Rar5End()]));
        using var archive = new RarArchive(stream);
        Assert.HasCount(Count, archive.Entries);
        Assert.True(stream.ReadCount <= 40, $"{stream.ReadCount} reads");
    }

    [Fact]
    public void Comment_EntryNameEncoding()
    {
        // The comment of RAR 2.x is a block in the main header: the sizes, the version, the method (stored) and the CRC of the comment
        var text = Encoding.Latin1.GetBytes("caf\u00E9");
        var crc = System.IO.Hashing.Crc32.HashToUInt32(text);
        var comment = RarBuilder.Rar4Block(0x75, 0, [(byte)text.Length, 0, 20, 0x30, (byte)crc, (byte)(crc >> 8), .. text]);
        var bytes = RarBuilder.CreateRar4(RarBuilder.Rar4Block(RarBuilder.Rar4MainType, 0x0002, [0, 0, 0, 0, 0, 0, .. comment]));
        using var archive = new RarArchive(new MemoryStream(bytes));
        Assert.Equal("caf\u00E9", archive.Comment);

        using var turkish = new RarArchive(new MemoryStream(bytes), new ArchiveReaderOptions { EntryNameEncoding = Encoding.BigEndianUnicode });
        Assert.Equal("\u6361\u66E9", turkish.Comment);
    }

    [Fact]
    public void Extra_UnexpectedRecords()
    {
        byte[] time = [1 | 2, 0, 0, 0, 0x50];
        var valid = RarBuilder.Rar5Record(3, time);
        byte[][] extras =
        [
            // One byte after the last record, a record longer than the area, an empty record, and truncated optional records
            [.. valid, 0],
            [.. valid, 1],
            [.. valid, 60, 2, 0],
            [.. valid, 0, 0, 0],
            [.. RarBuilder.Rar5Record(2, 0, 1, 2, 3), .. valid],
            [.. RarBuilder.Rar5Record(2), .. valid],
            [.. RarBuilder.Rar5Record(4, 0), .. valid],
            [.. RarBuilder.Rar5Record(5, 1, 0, 10, 65), .. valid],
            [.. RarBuilder.Rar5Record(6, 1), .. valid],
            [.. valid, .. RarBuilder.Rar5Record(3, 1 | 2 | 4, 0, 0)],
        ];
        for (var i = 0; i < extras.Length; i++)
        {
            var bytes = RarBuilder.CreateRar5(RarBuilder.Rar5Main(), RarBuilder.Rar5File("file", "content"u8.ToArray(), extra: extras[i]), RarBuilder.Rar5End());
            using var archive = new RarArchive(new MemoryStream(bytes));
            var entry = Assert.Single(archive.Entries);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(0x50000000), entry.LastWriteTime, $"Extra area {i}");
            Assert.Null(entry.LinkTarget);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("content"u8)), ComputeSha256(entry));
        }
    }

    [Fact]
    public void Extra_TruncatedEncryptionRecord_Throws()
    {
        var bytes = RarBuilder.CreateRar5(RarBuilder.Rar5Main(), RarBuilder.Rar5File("file", new byte[16], extra: RarBuilder.Rar5Record(1, 0, 0, 15, 1, 2)), RarBuilder.Rar5End());
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes)));
    }

    [Fact]
    public void Extra_ServiceHeader()
    {
        // RAR 5.21 and earlier write a size 1 byte too small for the data of the service headers (record 7)
        byte[] extra = [.. RarBuilder.Rar5Record(7, 1, 2, 3), 4];
        var bytes = RarBuilder.CreateRar5(
            RarBuilder.Rar5Main(),
            RarBuilder.Rar5File("file", "content"u8.ToArray()),
            RarBuilder.Rar5File("STM", "stream"u8.ToArray(), flags: 0x20, extra: extra, type: 3),
            RarBuilder.Rar5File("RR", "recovery"u8.ToArray(), extra: [0xFF, 0xFF, 0xFF], type: 3),
            RarBuilder.Rar5End());
        using var archive = new RarArchive(new MemoryStream(bytes));
        Assert.Equal("file", Assert.Single(archive.Entries).FullName);
    }

    [Theory]
    [InlineData(0x71)]
    [InlineData(0x75)]
    [InlineData(0x78)]
    [InlineData(0xF4)]
    public void Corrupted_HeaderType(byte type)
    {
        // The type of the header of the second file is damaged: the file must not disappear without an error
        var file = RarBuilder.Rar4File("b", [2]);
        file[2] = type;
        var bytes = RarBuilder.CreateRar4(RarBuilder.Rar4Main(), RarBuilder.Rar4File("a", [1]), file, RarBuilder.Rar4End());
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes)));
    }

    [Fact]
    public void OldHeaders_InvalidCrc()
    {
        // The CRC of the old authenticity, signature, Unix owner and Mac OS headers is not valid in the archives of RAR
        var bytes = RarBuilder.CreateRar4(
            RarBuilder.Rar4Main(),
            RarBuilder.Rar4File("a", [1]),
            RarBuilder.Rar4Block(0x76, 0, [1, 2, 3], validCrc: false),
            RarBuilder.Rar4Block(0x77, 0x8000, [3, 0, 0, 0, 0x01, 0x01, 0], data: [1, 2, 3], validCrc: false),
            RarBuilder.Rar4Block(0x77, 0x8000, [3, 0, 0, 0, 0x02, 0x01, 0], data: [1, 2, 3], validCrc: false),
            RarBuilder.Rar4File("b", [2]),
            RarBuilder.Rar4Block(0x79, 0, [1, 2, 3], validCrc: false));
        using var archive = new RarArchive(new MemoryStream(bytes));
        Assert.Equal(["a", "b"], archive.Entries.Select(entry => entry.FullName));

        // A type of old service header that does not exist: the header is more likely the one of a file, whose type is damaged
        bytes = RarBuilder.CreateRar4(RarBuilder.Rar4Main(), RarBuilder.Rar4Block(0x77, 0x8000, [3, 0, 0, 0, 0x06, 0x01, 0], data: [1, 2, 3], validCrc: false));
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(bytes)));
    }

    [Fact]
    public void OldHeaders()
    {
        // The headers of RAR 1.5-2.x that technote.txt of RAR 2.90 describes, and the one of Mac OS, whose CRC is wrong
        var bytes = RarBuilder.CreateRar4(
            RarBuilder.Rar4Main(),
            RarBuilder.Rar4File("first.txt", "first"u8.ToArray()),
            RarBuilder.Rar4Block(0x77, 0x8000, [3, 0, 0, 0, 0x02, 0x01, 0, .. "TEXTttxt"u8], data: [1, 2, 3], validCrc: false),
            RarBuilder.Rar4File("second.txt", "second"u8.ToArray()),

            // OS/2 extended attributes: size of the data, type, reserved, unpacked size, version, method, CRC
            RarBuilder.Rar4Block(0x77, 0x8000, [3, 0, 0, 0, 0x00, 0x01, 0, 3, 0, 0, 0, 20, 0x30, 1, 2, 3, 4], data: [1, 2, 3]),

            // Comment: unpacked size, version, method, CRC of the text, text. The CRC of the header does not cover the text
            RarBuilder.Rar4Block(0x75, 0, [7, 0, 15, 0x30, 1, 2, .. "comment"u8]),

            // Authenticity information, and signature
            RarBuilder.Rar4Block(0x76, 0, [1, 2, 3, 4, 5, 6, 7, 8]),
            RarBuilder.Rar4Block(0x79, 0, [1, 2, 3, 4, 5, 6, 7, 8]),
            RarBuilder.Rar4File("third.txt", "third"u8.ToArray()),
            RarBuilder.Rar4End());
        using var archive = new RarArchive(new MemoryStream(bytes));
        Assert.Equal(["first.txt", "second.txt", "third.txt"], archive.Entries.Select(entry => entry.FullName));
        Assert.Equal(["first", "second", "third"], archive.Entries.Select(entry =>
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        }));

        // The text of the comment is not checked, but its header is
        var comment = RarBuilder.Rar4Block(0x75, 0, [7, 0, 15, 0x30, 1, 2, .. "comment"u8], validCrc: false);
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(RarBuilder.CreateRar4(RarBuilder.Rar4Main(), comment, RarBuilder.Rar4End()))));
    }

    [Fact]
    public void Rar5_EncryptedEntrySplitBetweenVolumes()
    {
        // Only the last part of an entry has the flag that tells that the CRC depends on the key
        const string FileName = "generated-rar5-encrypted-volumes.part01.rar";
        using var archive = RarFile.OpenRead(GetPath(FileName), new ArchiveReaderOptions { Password = Password });
        Assert.Contains(archive.Entries, entry => entry.Data is { PartCount: > 1, UseMac: true, Header.Encryption.UseMac: false });
        Assert.All(archive.Entries, entry => Assert.Null(entry.Crc32));
        Assert.Equal(GetExpected(FileName).Entries.Select(entry => (entry.Name, entry.Sha256)), archive.Entries.Select(entry => (entry.FullName, (string?)ComputeSha256(entry))));
    }

    [Fact]
    public void Rar5_EncryptedEntrySplitBetweenVolumes_InvalidCrc_Throws()
    {
        // Two stored parts: the CRC of the last one is the CRC of the content, converted with the key only when the header has the flag
        const int KdfCount = 1;
        var content = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var salt = RarBuilder.CreateSalt(1, 16);
        var crc = System.IO.Hashing.Crc32.HashToUInt32(content);
        var convertedCrc = RarKeyStore.ConvertCrc(crc, RarKeyStore.DeriveRar5Key(Password, salt, KdfCount).HashKey);

        Assert.Equal(content, Read(useMac: true, convertedCrc));
        Assert.Equal(content, Read(useMac: false, crc));
        Assert.Throws<InvalidDataException>(() => Read(useMac: true, crc));
        Assert.Throws<InvalidDataException>(() => Read(useMac: false, convertedCrc));

        byte[] Read(bool useMac, uint lastCrc)
        {
            byte[][] volumes =
            [
                RarBuilder.CreateRar5(RarBuilder.Rar5Main(volumeNumber: 0), RarBuilder.Rar5EncryptedPart("a", content, 0..32, Password, salt, KdfCount, useMac: false, crc: 0), RarBuilder.Rar5End(hasNext: true)),
                RarBuilder.CreateRar5(RarBuilder.Rar5Main(volumeNumber: 1), RarBuilder.Rar5EncryptedPart("a", content, 32..64, Password, salt, KdfCount, useMac, lastCrc), RarBuilder.Rar5End()),
            ];
            var options = new ArchiveReaderOptions { Password = Password, VolumeResolver = index => index < volumes.Length ? new MemoryStream(volumes[index]) : null };
            using var archive = new RarArchive(new MemoryStream(volumes[0]), options);
            using var stream = Assert.Single(archive.Entries).Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rar29_Solid_FileThatEndsInAPpmdBlock(bool forwardOnly)
    {
        // The first file has a LZ block, then a PPMd block. The next file does not continue the tables of the LZ block: it starts with its tables
        var first = new Rar29CraftedData();
        first.StartLzBlock();
        first.Literals("first file: "u8);
        first.EndLzBlock();
        first.PpmdBlock(4, 1, PpmdRarTests.EncodeBlock(4, 1, [.. "PPMd"u8, 2, 2]));
        var second = new Rar29CraftedData();
        second.StartLzBlock();
        second.Literals("second "u8);
        second.Match(distance: 17, length: 4);
        second.EndFile();
        var bytes = RarCraftedArchive.CreateRar29(
            new RarCraftedEntry("a", first.ToArray(), 16, 1 << 20) { Content = "first file: PPMd"u8.ToArray() },
            new RarCraftedEntry("b", second.ToArray(), 11, 1 << 20) { Content = "second file"u8.ToArray(), IsSolid = true });

        var contents = new List<string>();
        if (forwardOnly)
        {
            using var reader = RarArchive.CreateForwardReader(new MemoryStream(bytes), new ArchiveReaderOptions(), leaveOpen: false);
            while (reader.MoveToNextEntry())
            {
                contents.Add(Read(reader.Entry!));
            }
        }
        else
        {
            using var archive = new RarArchive(new MemoryStream(bytes));
            contents.AddRange(archive.Entries.Select(Read));
        }

        Assert.Equal(["first file: PPMd", "second file"], contents);

        static string Read(ArchiveEntry entry)
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        }
    }

    [Fact]
    public void Corrupted_Content_FailsAgain()
    {
        // Reading again after the error does not end the content normally
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-stored.rar"));
        bytes[^20] ^= 0x55;
        using var archive = new RarArchive(new MemoryStream(bytes));
        using var stream = archive.Entries[0].Open();
        var buffer = new byte[archive.Entries[0].Length + 1];
        for (var i = 0; i < 3; i++)
        {
            Assert.Throws<InvalidDataException>(() =>
            {
                while (stream.Read(buffer) > 0)
                {
                }
            });
        }
    }

    [Fact]
    public void Corrupted_CompressedData()
    {
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-compressed.rar"));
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
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-stored.rar"));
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

    [Theory]
    [InlineData(1L << 18, false)]
    [InlineData(1L << 23, true)]
    [InlineData(2L << 30, true)]
    public void Rar5_LargestFilter(long dictionarySize, bool isValid)
    {
        // The dictionary of 2 GiB is not a single array: its window must have the whole block of the filter
        const int FilterLength = 1 << 22;
        var data = new Rar5CraftedData();
        data.Filter(0, FilterLength, type: 0, channels: 1);
        data.Literal(0xFF);
        for (var remaining = FilterLength - 1; remaining > 0;)
        {
            var length = Math.Min(remaining, 4095);
            data.Match(1, length);
            remaining -= length;
        }

        var expected = new byte[FilterLength];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i + 1);
        }

        using var archive = new RarArchive(new MemoryStream(RarCraftedArchive.CreateRar5(new RarCraftedEntry("data", data.ToArray(), expected.Length, dictionarySize) { Content = expected })));
        if (isValid)
        {
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(expected)), ComputeSha256(archive.Entries[0]));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => ComputeSha256(archive.Entries[0]));
        }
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
    [InlineData("generated-rar4-stored.rar")]
    [InlineData("generated-rar5-times.rar")]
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
        var bytes = File.ReadAllBytes(GetPath("generated-rar4-lz.rar"));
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
        using var archive = RarFile.OpenRead(GetPath("generated-rar5-compressed.rar"), new ArchiveReaderOptions { MaxMemoryUsage = 1024 });
        Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
    }

    [Fact]
    public void ExtractToDirectory()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using (var archive = RarFile.OpenRead(GetPath("generated-rar5-solid.rar")))
            {
                archive.ExtractToDirectory(directory.FullName);
            }

            var expected = GetExpected("generated-rar5-solid.rar");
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
        var data = File.ReadAllBytes(GetPath("generated-rar5-hardlink.rar"));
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

    [Fact]
    public void Volumes_WithoutEndHeader()
    {
        // The volumes of RAR 2.x have no end header, and a file may end at the end of a volume
        var volumes = CreateRar2Volumes();
        var options = new ArchiveReaderOptions { VolumeResolver = index => index < volumes.Length ? new MemoryStream(volumes[index]) : null };
        using var archive = new RarArchive(new MemoryStream(volumes[0]), options);
        Assert.Equal(["a", "b", "c"], archive.Entries.Select(entry => entry.FullName));
        Assert.Equal(3, archive.VolumeCount);
        Assert.True(archive.IsFirstVolume);
        Assert.False(archive.IsNextVolumeMissing);
    }

    [Fact]
    public void Volumes_Missing()
    {
        var volumes = CreateRar5Volumes();

        // No entry is split between the first volume and the second one
        using (var archive = new RarArchive(new MemoryStream(volumes[0])))
        {
            Assert.True(archive.IsFirstVolume);
            Assert.True(archive.IsNextVolumeMissing);
            Assert.Equal(["a"], archive.Entries.Select(entry => entry.FullName));
        }

        // The volume starts with the end of "b"
        using (var archive = new RarArchive(new MemoryStream(volumes[2])))
        {
            Assert.False(archive.IsFirstVolume);
            Assert.False(archive.IsNextVolumeMissing);
            Assert.Equal(["c"], archive.Entries.Select(entry => entry.FullName));
        }

        using (var archive = new RarArchive(new MemoryStream(volumes[0]), new ArchiveReaderOptions { VolumeResolver = index => index < volumes.Length ? new MemoryStream(volumes[index]) : null }))
        {
            Assert.True(archive.IsFirstVolume);
            Assert.False(archive.IsNextVolumeMissing);
            Assert.Equal(["a", "b", "c"], archive.Entries.Select(entry => entry.FullName));
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData([2, 3, 4])), ComputeSha256(archive.Entries[1]));
        }
    }

    [Theory]
    [InlineData("generated-rar4-volumes.part1.rar", true)]
    [InlineData("generated-rar4-volumes.part2.rar", false)]
    [InlineData("generated-rar4-volumes.part4.rar", false)]
    [InlineData("generated-rar5-solid-volumes.part1.rar", true)]
    [InlineData("generated-rar5-solid-volumes.part3.rar", false)]
    [InlineData("generated-rar5-stored.rar", true)]
    [InlineData("generated-rar4-stored.rar", true)]
    public void IsFirstVolume(string fileName, bool expected)
    {
        using var archive = RarFile.OpenRead(GetPath(fileName));
        Assert.Equal(expected, archive.IsFirstVolume);
        Assert.False(archive.IsNextVolumeMissing);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Volumes_NotTheNextOne_Throws(int volume)
    {
        var volumes = CreateRar5Volumes();
        var options = new ArchiveReaderOptions { VolumeResolver = _ => new MemoryStream(volumes[volume]) };
        Assert.Throws<InvalidDataException>(() => new RarArchive(new MemoryStream(volumes[0]), options));
        using var reader = RarArchive.CreateForwardReader(new MemoryStream(volumes[0]), options, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
    }

    /// <summary>Creates 3 volumes of RAR 2.x, which have no end header, with a file in each of them.</summary>
    internal static byte[][] CreateRar2Volumes()
    {
        return
        [
            RarBuilder.CreateRar4(RarBuilder.Rar4Main(0x0001), RarBuilder.Rar4File("a", [1], version: 20)),
            RarBuilder.CreateRar4(RarBuilder.Rar4Main(0x0001), RarBuilder.Rar4File("b", [2], version: 20)),
            RarBuilder.CreateRar4(RarBuilder.Rar4Main(0x0001), RarBuilder.Rar4File("c", [3], version: 20)),
        ];
    }

    /// <summary>Creates 3 volumes of RAR5: the file "a" in the first one, "b" split between the others, and "c" in the last one.</summary>
    internal static byte[][] CreateRar5Volumes()
    {
        return
        [
            RarBuilder.CreateRar5(RarBuilder.Rar5Main(volumeNumber: 0), RarBuilder.Rar5File("a", [1]), RarBuilder.Rar5End(hasNext: true)),
            RarBuilder.CreateRar5(RarBuilder.Rar5Main(volumeNumber: 1), RarBuilder.Rar5File("b", [2, 3], flags: 0x10, unpackedSize: 3), RarBuilder.Rar5End(hasNext: true)),
            RarBuilder.CreateRar5(RarBuilder.Rar5Main(volumeNumber: 2), RarBuilder.Rar5File("b", [4], flags: 0x08, unpackedSize: 3, crc: System.IO.Hashing.Crc32.HashToUInt32([2, 3, 4])), RarBuilder.Rar5File("c", [5]), RarBuilder.Rar5End()),
        ];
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
                    if (entry.Data is { IsCompressed: true, PartCount: 1 } && entry.Data.GetPart(0) is { Length: > 0 } part && entry.Data.Header.UnpackVersion is not 15)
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

    public enum ReadMode
    {
        ToEnd,
        ExactLength,
        FirstByte,
    }

    /// <summary>A seekable stream that counts the bytes that are read.</summary>
    private sealed class CountingStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public long BytesRead { get; private set; }

        public int ReadCount { get; private set; }

        /// <summary>Gets or sets a value indicating whether the synchronous reads fail.</summary>
        public bool IsAsynchronous { get; set; }

        /// <summary>Gets or sets a value indicating whether the asynchronous reads wait until they are canceled.</summary>
        public bool IsPaused { get; set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (IsPaused)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return ReadCore(buffer.Span);
        }

        public override int Read(Span<byte> buffer)
        {
            Assert.False(IsAsynchronous);
            return ReadCore(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        private int ReadCore(Span<byte> buffer)
        {
            var read = (int)Math.Min(buffer.Length, Math.Max(0, Length - Position));
            for (var i = 0; i < read; i++)
            {
                buffer[i] = (byte)ReadByte();
            }

            BytesRead += read;
            ReadCount++;
            return read;
        }
    }

    internal sealed record ExpectedArchive(string? Comment, ExpectedEntry[] Entries);

    internal sealed record ExpectedEntry(string Name, string Type, long Size, string? MTime, string? CTime, string? ATime, string? Attributes, string? Crc32, string? Blake2, string? HostOS, string? Compression, string? Target, string? Sha256);
}
