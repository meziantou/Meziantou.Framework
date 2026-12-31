using static Meziantou.Framework.Compression.Tests.RarArchiveTests;

namespace Meziantou.Framework.Compression.Tests;

public sealed class RarReaderTests
{
    public static TheoryData<string> ArchiveNames => Archives;

    [Theory]
    [MemberData(nameof(ArchiveNames))]
    public void NonSeekable_MatchesRandomAccess(string fileName)
    {
        var expected = GetExpected(fileName);
        using var reader = CreateReader(fileName, Password);
        var index = 0;
        while (reader.MoveToNextEntry())
        {
            var entry = Assert.IsType<RarArchiveEntry>(reader.Entry);
            Assert.Null(entry.Archive);
            var expectedEntry = expected.Entries[index++];
            AssertEntry(IsRar5(fileName) ? RarFormatVersion.Rar5 : RarFormatVersion.Rar4, expectedEntry, entry);
            if (expectedEntry.Sha256 is null || GetPassword(fileName, expectedEntry.Name) is not Password || expectedEntry.Type is "Hard link" or "File reference")
                continue;

            if (IsUnsupported(expectedEntry))
            {
                Assert.Throws<NotSupportedException>(() => ComputeSha256(entry));
                continue;
            }

            Assert.Equal(expectedEntry.Sha256, ComputeSha256(entry), $"Content of {expectedEntry.Name}");
        }

        Assert.Equal(expected.Entries.Length, index);
        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [MemberData(nameof(ArchiveNames))]
    public void NonSeekable_SkipEntries(string fileName)
    {
        // The entries that are not read are skipped; in a solid archive, they are decoded
        var expected = GetExpected(fileName);
        using var reader = CreateReader(fileName, Password);
        var index = 0;
        while (reader.MoveToNextEntry())
        {
            var expectedEntry = expected.Entries[index++];
            if (index % 2 is 1 || expectedEntry.Sha256 is null || IsUnsupported(expectedEntry) || GetPassword(fileName, expectedEntry.Name) is not Password || expectedEntry.Type is "Hard link" or "File reference")
                continue;

            Assert.Equal(expectedEntry.Sha256, ComputeSha256(reader.Entry!), $"Content of {expectedEntry.Name}");
        }

        Assert.Equal(expected.Entries.Length, index);
    }

    [Theory]
    [MemberData(nameof(ArchiveNames))]
    public async Task NonSeekable_Async(string fileName)
    {
        // The stream refuses the synchronous reads
        var expected = GetExpected(fileName);
        await using var reader = CreateAsyncReader(fileName, Password);
        var names = new List<string>();
        while (await reader.MoveToNextEntryAsync(XunitCancellationToken))
        {
            var entry = Assert.IsType<RarArchiveEntry>(reader.Entry);
            var expectedEntry = expected.Entries[names.Count];
            names.Add(entry.FullName);
            if (expectedEntry.Type is "Unix symbolic link")
            {
                Assert.Equal(expectedEntry.Target, entry.LinkTarget);
            }

            if (expectedEntry.Sha256 is null || IsUnsupported(expectedEntry) || GetPassword(fileName, expectedEntry.Name) is not Password || expectedEntry.Type is "Hard link" or "File reference")
                continue;

            Assert.Equal(expectedEntry.Sha256, await ComputeSha256Async(entry), $"Content of {expectedEntry.Name}");
        }

        Assert.Equal(expected.Entries.Select(entry => entry.Name), names);
    }

    [Theory]
    [MemberData(nameof(ArchiveNames))]
    public async Task NonSeekable_Async_SkipEntries(string fileName)
    {
        var expected = GetExpected(fileName);
        await using var reader = CreateAsyncReader(fileName, Password);
        var names = new List<string>();
        while (await reader.MoveToNextEntryAsync(XunitCancellationToken))
        {
            names.Add(reader.Entry!.FullName);
        }

        Assert.Equal(expected.Entries.Select(entry => entry.Name), names);
    }

    [Fact]
    public void LargeHeader_SmallReads()
    {
        // The stream returns one byte per read: the buffer of the header is not copied for each of them
        var name = new string('a', 60_000);
        var bytes = RarBuilder.CreateRar5(RarBuilder.Rar5Main(), RarBuilder.Rar5File(name, [1]), RarBuilder.Rar5End());
        using var reader = RarArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(bytes, 1), options: null, leaveOpen: false);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(reader.MoveToNextEntry());
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(name, reader.Entry!.FullName);
        Assert.True(allocated < 4 * 1024 * 1024, $"{allocated} bytes allocated");
    }

    [Fact]
    public async Task Async_Cancellation()
    {
        // The token is honored while a read of the stream is pending
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-stored.rar"));
        var stream = new PendingStream(bytes[..^10]);
        await using var reader = RarArchive.CreateForwardReader(stream, options: null, leaveOpen: false);
        Assert.True(await reader.MoveToNextEntryAsync(cancellation.Token));
        await using (var content = await reader.Entry!.OpenAsync(cancellation.Token))
        {
            var buffer = new byte[1000];
            Assert.True(await content.ReadAsync(buffer, cancellation.Token) > 0);
            var read = content.ReadAsync(buffer, cancellation.Token);
            Assert.False(read.IsCompleted);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await read);
        }

        using var moveCancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        var move = reader.MoveToNextEntryAsync(moveCancellation.Token);
        Assert.False(move.IsCompleted);
        await moveCancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await move);

        // The position in the archive is unknown
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.MoveToNextEntryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Async_MoveDuringARead_Throws()
    {
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-subdirs.rar"));
        var archive = RarBuilder.CreateRar5(RarBuilder.Rar5Main(), RarBuilder.Rar5CompressedFile("a", bytes, solid: false), RarBuilder.Rar5End());
        await using var reader = RarArchive.CreateForwardReader(new PendingStream(archive[..100]), options: null, leaveOpen: false);
        Assert.True(await reader.MoveToNextEntryAsync(XunitCancellationToken));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        var content = await reader.Entry!.OpenAsync(XunitCancellationToken);
        var read = content.CopyToAsync(Stream.Null, cancellation.Token);
        Assert.False(read.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.MoveToNextEntryAsync(XunitCancellationToken));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => read);
    }

    [Fact]
    public async Task Async_DoesNotWaitForMoreThanTheHeader()
    {
        // The stream has the header of the first entry, and stays open
        var bytes = RarBuilder.CreateRar5(RarBuilder.Rar5Main(), RarBuilder.Rar5File("a", [1, 2, 3]));
        await using var reader = RarArchive.CreateForwardReader(new PendingStream(bytes[..^1]), options: null, leaveOpen: false);
        Assert.True(await reader.MoveToNextEntryAsync(XunitCancellationToken));
        await using var content = await reader.Entry!.OpenAsync(XunitCancellationToken);
        var buffer = new byte[100];
        Assert.Equal(2, await content.ReadAsync(buffer, XunitCancellationToken));

        var rar4 = RarBuilder.CreateRar4(RarBuilder.Rar4Main(), RarBuilder.Rar4File("a", [1]), RarBuilder.Rar4End());
        await using var rar4Reader = RarArchive.CreateForwardReader(new PendingStream(rar4), options: null, leaveOpen: false);
        Assert.True(await rar4Reader.MoveToNextEntryAsync(XunitCancellationToken));
        Assert.False(await rar4Reader.MoveToNextEntryAsync(XunitCancellationToken));
    }

    [Fact]
    public void Entry_AfterMove_Throws()
    {
        using var reader = CreateReader("generated-rar5-solid.rar", password: null);
        Assert.True(reader.MoveToNextEntry());
        var first = reader.Entry!;
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidOperationException>(() => first.Open());
    }

    [Fact]
    public void Entry_OpenTwice_Throws()
    {
        using var reader = CreateReader("generated-rar5-solid.rar", password: null);
        Assert.True(reader.MoveToNextEntry());
        using var stream = reader.OpenEntryStream();
        Assert.Throws<InvalidOperationException>(() => reader.OpenEntryStream());
    }

    [Fact]
    public void Rar5_EncryptedEntrySplitBetweenVolumes()
    {
        // The header of the last part, which tells how to check the content, is read after the entry is opened
        const string FileName = "generated-rar5-encrypted-volumes.part01.rar";
        using var reader = CreateReader(FileName, Password);
        var files = new List<(string Name, string? Sha256)>();
        while (reader.MoveToNextEntry())
        {
            files.Add((reader.Entry!.FullName, ComputeSha256(reader.Entry)));
        }

        Assert.Equal(GetExpected(FileName).Entries.Select(entry => (entry.Name, entry.Sha256)), files);
    }

    [Fact]
    public void MissingVolume_Throws()
    {
        var bytes = File.ReadAllBytes(GetPath("generated-rar5-solid-volumes.part1.rar"));
        using var reader = RarArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(bytes, 1000), options: null, leaveOpen: false);
        Assert.Throws<InvalidDataException>(() =>
        {
            while (reader.MoveToNextEntry())
            {
                ComputeSha256(reader.Entry!);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingVolume_NotSplit_Throws(bool async)
    {
        // The end header of the volume tells that another one follows
        await using var reader = RarArchive.CreateForwardReader(new MemoryStream(CreateRar5Volumes()[0]), options: null, leaveOpen: false);
        Assert.True(async ? await reader.MoveToNextEntryAsync(XunitCancellationToken) : reader.MoveToNextEntry());
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await reader.MoveToNextEntryAsync(XunitCancellationToken) : reader.MoveToNextEntry());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Volumes(bool async)
    {
        Assert.Equal(["a", "b", "c"], await ReadNames(CreateRar2Volumes()));
        Assert.Equal(["a", "b", "c"], await ReadNames(CreateRar5Volumes()));

        async Task<List<string>> ReadNames(byte[][] volumes)
        {
            var options = new ArchiveReaderOptions { VolumeResolver = index => index < volumes.Length ? new MemoryStream(volumes[index]) : null };
            await using var reader = RarArchive.CreateForwardReader(new MemoryStream(volumes[0]), options, leaveOpen: false);
            var names = new List<string>();
            while (async ? await reader.MoveToNextEntryAsync(XunitCancellationToken) : reader.MoveToNextEntry())
            {
                names.Add(reader.Entry!.FullName);
            }

            return names;
        }
    }

    [Fact]
    public void MaxEntryCount()
    {
        var bytes = RarBuilder.CreateRar5(RarBuilder.Rar5Main(), RarBuilder.Rar5File("a", [1]), RarBuilder.Rar5File("b", [2]), RarBuilder.Rar5End());
        using var reader = RarArchive.CreateForwardReader(new MemoryStream(bytes), new ArchiveReaderOptions { MaxEntryCount = 1 }, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());

        using var allowed = RarArchive.CreateForwardReader(new MemoryStream(bytes), new ArchiveReaderOptions { MaxEntryCount = 2 }, leaveOpen: false);
        Assert.True(allowed.MoveToNextEntry());
        Assert.True(allowed.MoveToNextEntry());
        Assert.False(allowed.MoveToNextEntry());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Solid_CorruptedEntry(bool skip)
    {
        // The error of an entry fails the next entries of its solid stream only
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
        using var reader = RarArchive.CreateForwardReader(new MemoryStream(bytes), options: null, leaveOpen: false);
        var names = new List<string>();
        while (reader.MoveToNextEntry())
        {
            var name = reader.Entry!.FullName;
            names.Add(name);
            if (name is "b" or "c")
            {
                if (!skip)
                {
                    Assert.Throws<InvalidDataException>(() => ComputeSha256(reader.Entry));
                }
            }
            else if (!skip || name is "e")
            {
                Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([(byte)(name[0] - 'a' + 1)])), ComputeSha256(reader.Entry));
            }
        }

        Assert.Equal(["a", "b", "c", "d", "e"], names);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Solid_EntryThatCannotBeOpened(bool skip)
    {
        // "b" depends on "a", whose password is missing
        var bytes = RarBuilder.CreateRar5(
            RarBuilder.Rar5Main(solid: true),
            RarBuilder.Rar5File("a", RarBuilder.Rar5Compress([1], withTables: true), extra: RarBuilder.Rar5Record(1, [0, 0, 4, .. new byte[32]]), method: 3),
            RarBuilder.Rar5CompressedFile("b", [2], solid: true),
            RarBuilder.Rar5CompressedFile("c", [3], solid: true),
            RarBuilder.Rar5CompressedFile("d", [4], solid: false),
            RarBuilder.Rar5End());
        using var reader = RarArchive.CreateForwardReader(new MemoryStream(bytes), options: null, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        if (!skip)
        {
            Assert.Throws<ArchivePasswordException>(() => reader.Entry!.Open());
        }

        foreach (var name in (string[])["b", "c"])
        {
            Assert.True(reader.MoveToNextEntry());
            var exception = Assert.Throws<ArchivePasswordException>(() => reader.Entry!.Open());
            Assert.Contains($"'{name}' cannot be decoded: a previous entry", exception.Message, StringComparison.Ordinal);
            Assert.Contains("'a'", exception.Message, StringComparison.Ordinal);
        }

        Assert.True(reader.MoveToNextEntry());
        using var content = reader.Entry!.Open();
        Assert.Equal(4, content.ReadByte());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WrongPassword_Solid_Throws(bool skip)
    {
        for (var i = 0; i < 4; i++)
        {
            using var reader = CreateReader("generated-rar4-encrypted-solid.rar", "wrong" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var index = 0;
            while (reader.MoveToNextEntry())
            {
                if (!skip || index++ % 2 is 1)
                {
                    Assert.Throws<ArchivePasswordException>(() => ComputeSha256(reader.Entry!));
                }
            }
        }
    }

    [Fact]
    public void WrongPassword_Throws()
    {
        using var reader = CreateReader("generated-rar4-encrypted-solid.rar", "wrong");
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<ArchivePasswordException>(() => ComputeSha256(reader.Entry!));
    }

    [Fact]
    public void EncryptedHeaders_WrongPassword_Throws()
    {
        using var reader = CreateReader("generated-rar5-encrypted-headers.rar", "wrong");
        Assert.Throws<ArchivePasswordException>(() => reader.MoveToNextEntry());
    }

    [Fact]
    public void ExtractToDirectory()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using (var reader = CreateReader("generated-rar5-subdirs.rar", password: null))
            {
                reader.ExtractToDirectory(directory.FullName);
            }

            foreach (var entry in GetExpected("generated-rar5-subdirs.rar").Entries)
            {
                var path = Path.Combine(directory.FullName, entry.Name);
                if (entry.Type is "Directory")
                {
                    Assert.True(Directory.Exists(path));
                }
                else
                {
                    Assert.Equal(entry.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))));
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExtractToDirectoryAsync()
    {
        // The target of the symbolic link is the content of its entry
        var bytes = RarBuilder.CreateRar4(RarBuilder.Rar4Main(), RarBuilder.Rar4File("file", [1, 2]), RarBuilder.Rar4File("link", "file"u8.ToArray(), attributes: 0xA1FF), RarBuilder.Rar4End());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using (var reader = RarArchive.CreateForwardReader(CreateAsyncStream(bytes), options: null, leaveOpen: false))
            {
                await reader.ExtractToDirectoryAsync(directory.FullName, cancellationToken: XunitCancellationToken);
            }

            Assert.Equal([1, 2], await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "file"), XunitCancellationToken));
            Assert.Equal("file", new FileInfo(Path.Combine(directory.FullName, "link")).LinkTarget);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static bool IsRar5(string fileName)
    {
        using var stream = File.OpenRead(GetPath(fileName));
        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        return signature[6] is 1;
    }

    internal static ArchiveReader CreateReader(string fileName, string? password)
    {
        var volumes = GetVolumePaths(fileName);
        var options = new ArchiveReaderOptions
        {
            Password = password,
            VolumeResolver = index => index < volumes.Count ? ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(volumes[index]), 1000) : null,
        };

        return RarArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(volumes[0]), 1000), options, leaveOpen: false);
    }

    /// <summary>Creates a reader of streams that refuse the synchronous calls.</summary>
    private static ArchiveReader CreateAsyncReader(string fileName, string? password)
    {
        var volumes = GetVolumePaths(fileName);
        var options = new ArchiveReaderOptions
        {
            Password = password,
            VolumeResolver = index => index < volumes.Count ? CreateAsyncStream(File.ReadAllBytes(volumes[index])) : null,
        };

        return RarArchive.CreateForwardReader(CreateAsyncStream(File.ReadAllBytes(volumes[0])), options, leaveOpen: false);
    }

    private static RestrictedStream CreateAsyncStream(byte[] data) => new(new MemoryStream(data), new RestrictedStreamOptions
    {
        AllowReading = true,
        AllowAsynchronousCalls = true,
        MaxReadLength = 1000,
    });

    private static async Task<string> ComputeSha256Async(ArchiveEntry entry)
    {
        await using var stream = await entry.OpenAsync(XunitCancellationToken);
        return Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream, XunitCancellationToken));
    }

    internal static List<string> GetVolumePaths(string fileName)
    {
        var result = new List<string>();
        var path = GetPath(fileName);
        while (File.Exists(path))
        {
            result.Add(path);
            path = RarFile.GetVolumePath(GetPath(fileName), result.Count, newVolumeNaming: true);
            if (!fileName.Contains(".part", StringComparison.Ordinal))
                break;
        }

        return result;
    }

    /// <summary>A connection that stays open: the reads after the last byte wait until they are cancelled.</summary>
    private sealed class PendingStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = Read(buffer.Span);
            if (read is 0)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return read;
        }
    }
}
